#include "corex/engine.hpp"
#include "corex/latency-histogram.hpp"
#include "memory-directory.hpp"
#include "spsc-ring-buffer.hpp"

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

        // What a region's messages are handed to. Today it only counts; the Upstox decoder
        // and market state take its place, with the same consume() shape.
        class FeedMonitor final
        {
        public:
            void consume(std::span<const std::byte> payload, const SlotView& slot) noexcept
            {
                ++_messages;
                _bytes += payload.size();

                if (slot.epoch() != _epoch)
                {
                    _epoch = slot.epoch();
                    ++_epoch_changes;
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
            }

            void report(const std::string& name) const
            {
                std::cout
                    << "[CORE] - " << name << ": " << _messages << " messages, " << _bytes << " bytes, "
                    << "epochs seen " << _epoch_changes << '\n';

                if (_transit.count() != 0 || _clock_skew != 0)
                    std::cout
                        << "[CORE] - " << name << ": receive->consume p50<=" << _transit.percentile(.5)
                        << "ns p99<=" << _transit.percentile(.99) << "ns max " << _transit.max()
                        << "ns, clock-skewed frames " << _clock_skew << '\n';
            }

        private:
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
                : config(region), shared(region.name, region.capacity), ring(shared, config)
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
            FeedMonitor feed;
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