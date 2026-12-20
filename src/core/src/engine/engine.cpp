#include "corex/engine.hpp"
#include "corex/latency-histogram.hpp"
#include "spsc-ring-buffer.hpp"

#include <chrono>
#include <cstddef>
#include <cstdint>
#include <immintrin.h>
#include <iostream>
#include <span>
#include <stdexcept>

namespace corex
{
    using namespace transport;

    namespace
    {
        std::uint64_t monotonic_ns() noexcept
        {
            using namespace std::chrono;
            return static_cast<std::uint64_t>(
                duration_cast<nanoseconds>(steady_clock::now().time_since_epoch()).count());
        }

        void consume_market_data(SpscRingBuffer& buffer, const MemoryDirectory& directory)
        {
            std::uint64_t messages = 0;
            std::uint64_t bytes = 0;

            std::uint32_t epoch = 0;
            std::uint64_t epoch_changes = 0;
            std::uint64_t clock_skew = 0;
            LatencyHistogram transit;      // gateway receive -> core consume

            auto handle = [&](std::span<const std::byte> payload, const SlotView& slot)
            {
                ++messages;
                bytes += payload.size();

                if (slot.epoch() != epoch)
                {
                    epoch = slot.epoch();
                    ++epoch_changes;
                }

                // Diagnostics only: the gateway writes 0 unless Transport:MarketData:StampReceiveTime
                // is on, and then we skip the clock read entirely.
                if (const auto received = slot.receive_ns(); received != 0)
                {
                    const auto delta = static_cast<std::int64_t>(monotonic_ns() - received);

                    if (delta >= 0)
                        transit.record(static_cast<std::uint64_t>(delta));
                    else
                        ++clock_skew;       // the two processes disagree about the clock
                }
            };

            for (;;)
            {
                if (buffer.try_consume(handle))
                    continue;

                if (!directory.gateway_ready())
                    break;

                _mm_pause();
            }

            // Drain remaining published messages.
            while (buffer.try_consume(handle)) {}

            std::cout
                << "[CORE] - " << messages << " messages, " << bytes << " bytes\n"
                << "[CORE] - epochs seen " << epoch_changes << '\n';

            if (transit.count() != 0 || clock_skew != 0)
                std::cout
                    << "[CORE] - receive->consume p50<=" << transit.percentile(.5) << "ns p99<=" << transit.percentile(.99)
                    << "ns max " << transit.max() << "ns, clock-skewed frames " << clock_skew << '\n';
        }
    }

    void run_engine(const std::string& directory_name)
    {
        MemoryDirectory directory{ directory_name };

        if (directory.regions.size() != 1)
            throw std::runtime_error("Expected one market data ring.");

        const auto& config = directory.regions.front();

        SharedMemory shared{ config.name, config.capacity };
        SpscRingBuffer ring{ shared, config };

        directory.mark_ready();

        std::cout
            << "[CORE] Attached to "
            << config.name << std::endl;

        consume_market_data(ring, directory);
    }
}