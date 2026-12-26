#include "spsc-ring-buffer.hpp"

#include <chrono>
#include <cstdint>
#include <cstring>
#include <iostream>
#include <span>
#include <stdexcept>
#include <thread>

int main(int argc, char** argv)
{
    using namespace corex::transport;
    using namespace std::chrono_literals;

    using Clock = std::chrono::steady_clock;

    try
    {
        if (argc != 2)
            throw std::runtime_error("Expected a test directory name.");

        // Open the control directory published by the C# test.
        MemoryDirectory directory{ argv[1] };

        const auto& configs = directory.regions;

        if (configs.size() != 1 ||
            configs[0].slot_count != 4 ||
            configs[0].max_payload_bytes != 65536)
        {
            throw std::runtime_error("Unexpected test configuration.");
        }

        const auto& config = configs.front();

        // Open the data region and attach as its single writer.
        SharedMemory shared { config.name, config.capacity };

        SpscRingBuffer writer { shared, config, RingRole::Producer };

        directory.mark_ready();

        constexpr std::size_t lengths[] { 513, 4, 65536, 39488, 47045 };

        for (std::uint32_t id = 0; id < 1000; ++id)
        {
            const std::size_t length = lengths[id % std::size(lengths)];

            std::span<std::byte> payload;

            const auto deadline = Clock::now() + 30s;

            while (!writer.try_reserve(payload))
            {
                if (Clock::now() >= deadline)
                    throw std::runtime_error("Timeout at " + std::to_string(id));

                std::this_thread::yield();
            }

            if (!writer.has_reservation())
                throw std::runtime_error("Reservation flag mismatch at " + std::to_string(id));

            std::memcpy(payload.data(), &id, sizeof(id));

            for (std::size_t i = 4; i < length; ++i)
                payload[i] = static_cast<std::byte>((id + i) & 255);

            // Epoch 1, no receive stamp: the C# side verifies both.
            writer.publish(static_cast<std::uint32_t>(length), 1, 0);

            if (writer.has_reservation())
                throw std::runtime_error("Reservation not cleared at " + std::to_string(id));
        }

        std::cout << "[C++] PASS: published 1000 messages.\n";
        return 0;
    }
    catch (const std::exception& e)
    {
        std::cerr << "[C++] FAIL: " << e.what() << '\n';
        return 1;
    }
}