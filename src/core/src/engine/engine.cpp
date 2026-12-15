#include "corex/engine.hpp"
#include "spsc-ring-buffer.hpp"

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
        void consume_market_data(SpscRingBuffer& buffer, const MemoryDirectory& directory)
        {
            std::uint64_t messages = 0;
            std::uint64_t bytes = 0;

            auto handle = [&](std::span<const std::byte> payload)
            {
                ++messages;
                bytes += payload.size();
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

            std::cout << "[CORE] - " << messages << " messages, " << bytes << " bytes\n";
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