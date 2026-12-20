#include "corex/engine.hpp"
#include "corex/latency-histogram.hpp"
#include "corex/upstox-feed.hpp"
#include "corex/upstox-market-data.hpp"
#include "memory-directory.hpp"
#include "spsc-ring-buffer.hpp"

#include <algorithm>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <iomanip>
#include <immintrin.h>
#include <iostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>

namespace corex
{
    using namespace transport;

    namespace
    {
        // Messages taken from one region per pass, so a busy region cannot starve the others.
        constexpr std::size_t kBatchPerChannel = 64;

        std::uint64_t monotonic_ns() noexcept
        {
            using namespace std::chrono;
            return static_cast<std::uint64_t>(
                duration_cast<nanoseconds>(steady_clock::now().time_since_epoch()).count());
        }

        // Everything one Upstox market-data region needs: decode, state and diagnostics.
        // The strategy-facing part is market(); the rest is plumbing.
        class UpstoxFeed final
        {
        public:
            explicit UpstoxFeed(const RegionConfig& region)
                : _parser { arena_bytes(region) },
                  _market { std::max<std::size_t>(region.max_instruments, 32) * 2 }   // x2: the window moves during the day
            {
            }

            void consume(std::span<const std::byte> payload, const SlotView& slot)
            {
                ++_messages;
                _bytes += payload.size();

                if (slot.epoch() != _epoch)
                {
                    _epoch = slot.epoch();
                    ++_epoch_changes;
                    _market.reset();        // new connection: nothing held is trustworthy
                }

                // Diagnostics only: the gateway writes 0 unless Transport:MarketData:StampReceiveTime
                // is on, and then we skip the clock read entirely.
                if (const auto received = slot.receive_ns(); received != 0)
                {
                    const auto delta = static_cast<std::int64_t>(monotonic_ns() - received);

                    if (delta >= 0)
                        _transit.record(static_cast<std::uint64_t>(delta));
                    else
                        ++_clock_skew;      // the two processes disagree about the clock
                }

                const auto* response = _parser.parse(payload);

                if (!response)
                {
                    _market.mark_desynced();
                    return;
                }

                _market.apply(*response);
            }

            [[nodiscard]] const upstox::UpstoxMarketData& market() const noexcept { return _market; }

            void report(const std::string& name) const
            {
                std::cout
                    << "[CORE] - " << name << ": " << _messages << " messages, " << _bytes << " bytes, "
                    << "epochs seen " << _epoch_changes << '\n'
                    << "[CORE] - " << name << ": decoded " << _parser.decoded() << ", invalid " << _parser.invalid()
                    << ", oversized " << _parser.oversized() << '\n';

                if (_transit.count() != 0 || _clock_skew != 0)
                    std::cout
                        << "[CORE] - " << name << ": receive->consume p50<=" << _transit.percentile(.5)
                        << "ns p99<=" << _transit.percentile(.99) << "ns max " << _transit.max()
                        << "ns, clock-skewed frames " << _clock_skew << '\n';

                print_market(name);
            }

        private:
            // Measured: a decoded frame takes ~2.9x its wire size in the arena.
            static std::size_t arena_bytes(const RegionConfig& region)
            {
                return std::max<std::size_t>(1u << 20, std::size_t { region.max_payload_bytes } * 4);
            }

            static void print_instrument(std::string_view key, const upstox::InstrumentState& s)
            {
                using namespace upstox;

                std::cout << "[CORE] -   " << std::left << std::setw(24) << key << std::right << std::fixed << std::setprecision(2);

                if (s.has(field::ltpc))
                    std::cout << " ltp " << std::setw(10) << s.ltpc.ltp << "  cp " << std::setw(10) << s.ltpc.cp;

                if (s.depth_levels != 0)
                    std::cout << "  bid " << s.depth[0].bid_price << " x" << s.depth[0].bid_qty
                              << "  ask " << s.depth[0].ask_price << " x" << s.depth[0].ask_qty;

                if (s.has(field::greeks))
                    std::cout << "  delta " << s.greeks.delta << "  theta " << s.greeks.theta;

                if (s.has(field::extended) && !s.is_index)
                    std::cout << "  iv " << s.ext.iv << "  oi " << s.ext.oi << "  vol " << s.ext.vtt;

                if (const auto& day = s.candle(OhlcInterval::Day); day.ts != 0)
                    std::cout << "  day O/H/L/C " << day.open << '/' << day.high << '/' << day.low << '/' << day.close;

                std::cout << '\n';
            }

            void print_market(const std::string& name) const
            {
                using namespace upstox;

                const auto& st = _market.stats();

                std::size_t with_data = 0;

                for (InstrumentId id = 0; id < _market.size(); ++id)
                    with_data += _market.get(id).fields != 0;

                std::cout << "[CORE] - " << name << ": state " << to_string(_market.phase()) << ", "
                          << with_data << " of " << _market.size() << " instruments hold data, snapshots " << st.snapshots
                          << ", live updates " << st.live_updates << ", live dropped " << st.live_dropped_not_ready << '\n';

                _market.for_each_segment([&](const std::string& segment, SegmentStatus status)
                {
                    std::cout << "[CORE] -   segment " << std::left << std::setw(12) << segment << std::right << to_string(status) << '\n';
                });

                // A sample: every index, then the first few options.
                constexpr std::size_t sample = 6;
                std::size_t options = 0;

                for (InstrumentId id = 0; id < _market.size(); ++id)
                    if (const auto& s = _market.get(id); s.fields != 0 && s.is_index)
                        print_instrument(_market.key(id), s);

                for (InstrumentId id = 0; id < _market.size() && options < sample; ++id)
                    if (const auto& s = _market.get(id); s.fields != 0 && !s.is_index)
                    {
                        print_instrument(_market.key(id), s);
                        ++options;
                    }
            }

            upstox::FeedParser _parser;
            upstox::UpstoxMarketData _market;

            std::uint64_t _messages {};
            std::uint64_t _bytes {};
            std::uint32_t _epoch {};
            std::uint64_t _epoch_changes {};
            std::uint64_t _clock_skew {};
            LatencyHistogram _transit;      // gateway receive -> core consume
        };

        // One shared-memory region: its ring and whatever consumes its messages.
        // Not movable (it owns the mapping), so channels live in a std::deque.
        struct Channel
        {
            explicit Channel(const RegionConfig& region)
                : config(region), shared(region.name, region.capacity), ring(shared, config), feed(config)
            {
                if (config.kind != layout::RegionKind::UpstoxMarketDataV3)
                    throw std::runtime_error("Region \"" + config.name + "\" has unsupported kind " + std::to_string(config.kind) + ".");
            }

            // Consumes up to `budget` messages. Returns true if it consumed any.
            bool poll(std::size_t budget)
            {
                std::size_t taken = 0;

                auto handle = [this](std::span<const std::byte> payload, const SlotView& slot)
                {
                    feed.consume(payload, slot);
                };

                while (taken < budget && ring.try_consume(handle))
                    ++taken;

                return taken != 0;
            }

            RegionConfig config;
            SharedMemory shared;
            SpscRingBuffer ring;
            UpstoxFeed feed;
        };
    }

    void run_engine(const std::string& directory_name)
    {
        MemoryDirectory directory { directory_name };

        std::deque<Channel> channels;

        for (const auto& region : directory.regions)
            channels.emplace_back(region);

        directory.mark_ready();

        for (const auto& channel : channels)
            std::cout << "[CORE] Attached to " << channel.config.name
                      << " (kind " << channel.config.kind
                      << ", up to " << channel.config.max_instruments << " instruments)" << std::endl;

        for (;;)
        {
            bool progressed = false;

            for (auto& channel : channels)
                progressed |= channel.poll(kBatchPerChannel);

            if (progressed)
                continue;

            if (!directory.gateway_ready())
                break;

            _mm_pause();
        }

        // The gateway has stopped; take whatever it published last.
        for (auto& channel : channels)
            while (channel.poll(kBatchPerChannel)) {}

        for (const auto& channel : channels)
            channel.feed.report(channel.config.name);
    }
}