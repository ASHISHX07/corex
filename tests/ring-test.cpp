#include "spsc-ring-buffer.hpp"

#include <chrono>
#include <cstdint>
#include <cstring>
#include <iostream>
#include <iterator>
#include <stdexcept>
#include <string>
#include <thread>

int main(int argc, char** argv)
{
    using namespace corex::transport;
    using namespace std::chrono_literals;

    using Clock = std::chrono::steady_clock;

    try
    {
        if (argc != 2)
            throw std::runtime_error(
                "Expected a test directory name.");

        // Open the control directory.

        SharedMemory::configure_lock_budget(directory_capacity);

        SharedMemory directory {
            argv[1],
            directory_capacity
        };

        const auto configs = read_directory(directory);

        if (configs.size() != 1 ||
            configs[0].slot_count != 4 ||
            configs[0].max_payload_bytes != 65536)
        {
            throw std::runtime_error(
                "Unexpected test configuration.");
        }

        const auto& config = configs.front();

        // Open the data region.

        SharedMemory::configure_lock_budget(
            directory_capacity + config.capacity);

        SharedMemory shared {
            config.name,
            config.capacity
        };

        SpscRingBuffer ring { shared, config };

        constexpr std::size_t lengths[] {
            47045, 39488, 65536, 4, 513
        };

        std::uint64_t total = 0;
        std::uint32_t id = 0;

        // Verify every message directly from shared memory.

        auto verify = [&](std::span<const std::byte> payload)
        {
            if (payload.size() != lengths[id % std::size(lengths)])
            {
                throw std::runtime_error(
                    "Length mismatch at " + std::to_string(id));
            }

            std::uint32_t received;

            std::memcpy(
                &received,
                payload.data(),
                sizeof(received));

            if (received != id)
            {
                throw std::runtime_error(
                    "Order mismatch at " + std::to_string(id));
            }

            for (std::size_t i = 4; i < payload.size(); ++i)
            {
                if (payload[i] !=
                    static_cast<std::byte>((id + i) & 255))
                {
                    throw std::runtime_error(
                        "Corrupt message " + std::to_string(id) +
                        " at byte " + std::to_string(i));
                }
            }

            total += payload.size();
        };

        // Consume all messages.

        for (; id < 1000; ++id)
        {
            const auto deadline = Clock::now() + 10s;

            while (!ring.try_consume(verify))
            {
                if (Clock::now() >= deadline)
                {
                    throw std::runtime_error(
                        "Timeout at " + std::to_string(id));
                }

                std::this_thread::yield();
            }
        }

        if (total != 30517200)
            throw std::runtime_error("Total byte count mismatch.");

        std::cout
            << "[C++] PASS: "
            << id
            << " messages, "
            << total
            << " bytes verified.\n";

        return 0;
    }
    catch (const std::exception& e)
    {
        std::cerr << "[C++] FAIL: " << e.what() << '\n';
        return 1;
    }
}