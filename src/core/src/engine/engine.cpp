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
#include <immintrin.h>
#include <iostream>
#include <span>
#include <stdexcept>
#include <string>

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
            explicit UpstoxFeed(const RegionConfig& region, upstox::FeedId feed_id, std::span<upstox::IMarketDataConsumer* const> consumers)
                : _feed_id { feed_id },
                  _consumers { consumers },
                  _parser { arena_bytes(region) },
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
                    notify(upstox::MarketDataEventKind::FeedStateChanged, {});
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
                    const auto previous_phase = _market.phase();
                    _market.mark_desynced();

                    if (previous_phase != upstox::FeedPhase::Desynced)
                        notify(upstox::MarketDataEventKind::FeedStateChanged, {});

                    return;
                }

                _market.apply(*response);

                switch (response->type())
                {
                case upstox::pb::initial_feed:
                    notify(
                        upstox::MarketDataEventKind::Snapshot,
                        _market.last_changed());
                    break;

                case upstox::pb::live_feed:
                    if (!_market.last_changed().empty())
                        notify(
                            upstox::MarketDataEventKind::LiveUpdate,
                            _market.last_changed());
                    break;

                case upstox::pb::market_info:
                    notify(
                        upstox::MarketDataEventKind::MarketInfo,
                        _market.last_changed());
                    break;

                default:
                    break;
                }
            }

            void report(const std::string& name) const
            {
                std::cout
                    << "[CORE] - " << name << ": " << _messages << " messages, " << _bytes << " bytes, "
                    << "epochs seen " << _epoch_changes << '\n'
                    << "[CORE] - " << name << ": decoded " << _parser.decoded() << ", invalid " << _parser.invalid()
                    << ", arena growth frames " << _parser.arena_growth_frames() << '\n';

                if (_transit.count() != 0 || _clock_skew != 0)
                    std::cout
                        << "[CORE] - " << name << ": receive->consume p50<=" << _transit.percentile(.5)
                        << "ns p99<=" << _transit.percentile(.99) << "ns max " << _transit.max()
                        << "ns, clock-skewed frames " << _clock_skew << '\n';
            }

        private:
            void notify(upstox::MarketDataEventKind kind, std::span<const upstox::InstrumentId> changed)
            {
                if (_consumers.empty())
                    return;

                const upstox::MarketDataEvent event {_feed_id, kind, _market, changed};

                for (auto* consumer : _consumers)
                    if (consumer)
                        consumer->on_market_data(event);
            }
            
            // Measured: a decoded frame takes ~2.9x its wire size in the arena.
            static std::size_t arena_bytes(const RegionConfig& region)
            {
                // The first snapshot needed 8,128 B beyond the four-times payload estimate.
                constexpr std::size_t arena_headroom = 16u << 10;
                return std::max<std::size_t>(
                    1u << 20,
                    std::size_t { region.max_payload_bytes } * 4) + arena_headroom;
            }

            upstox::FeedId _feed_id;
            std::span<upstox::IMarketDataConsumer* const> _consumers;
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
            explicit Channel(const RegionConfig& region, upstox::FeedId feed_id, std::span<upstox::IMarketDataConsumer* const> consumers)
                : config { region },
                shared { region.name, region.capacity },
                ring { shared, config },
                feed { config, feed_id, consumers }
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

    void run_engine(const std::string& directory_name, std::span<upstox::IMarketDataConsumer* const> consumers)
    {
        MemoryDirectory directory { directory_name };

        std::deque<Channel> channels;

        for (std::size_t i = 0; i < directory.regions.size(); i++)
            channels.emplace_back(directory.regions[i], i, consumers);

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