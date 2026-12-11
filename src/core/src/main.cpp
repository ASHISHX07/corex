#include "shared-memory.hpp"
#include "memory-directory.hpp"
#include "spsc-ring-consumer.hpp"

#include <iostream>
#include <chrono>
#include <thread>
#include <cstddef>
#include <cstring>
#include <cstdint>
#include <span>
#include <exception>
#include <stdexcept>

int main()
{
    using namespace corex::transport;

    try
    {
        constexpr int message_count { 1000 };

        configure_memory_lock_budget(directory_capacity);

        SharedMemory directory {
            "CoreX-RingTest-Directory",
            directory_capacity
        };

        const auto configs = read_directory(directory);

        if (configs.size() != 1)
            throw std::runtime_error("Unexpected region count.");

        const auto& config = configs.front();

        constexpr std::size_t max_budget {
            256ULL * 1024 * 1024
        };

        if (config.capacity > max_budget - directory_capacity)
            throw std::runtime_error("Memory budget exceeded.");

        configure_memory_lock_budget(
            directory_capacity + config.capacity);

        SharedMemory shared {
            config.name,
            config.capacity
        };

        SpscRingConsumer consumer { shared, config };

        for (int expected = 1; expected <= message_count; ++expected)
        {
            const auto start = std::chrono::steady_clock::now();

            while (!consumer.try_consume(
                [expected](std::span<const std::byte> payload)
                {
                    const std::size_t length =
                        expected % 3 == 0 ? 8 : 4;

                    if (payload.size() != length)
                        throw std::runtime_error("Length mismatch.");

                    std::int32_t value {};

                    std::memcpy(
                        &value,
                        payload.data(),
                        sizeof(value));

                    if (value != expected)
                        throw std::runtime_error("Sequence mismatch.");

                    if (length == 8)
                    {
                        std::int32_t marker {};

                        std::memcpy(
                            &marker,
                            payload.data() + 4,
                            sizeof(marker));

                        if (marker != ~expected)
                            throw std::runtime_error("Payload mismatch.");
                    }
                }))
            {
                if (std::chrono::steady_clock::now() - start >=
                    std::chrono::seconds(60))
                {
                    throw std::runtime_error("Producer timeout.");
                }

                std::this_thread::sleep_for(
                    std::chrono::milliseconds(1));
            }
        }

        std::cout << message_count
                  << " messages successfully consumed.\n";
    }
    catch (const std::exception& e)
    {
        std::cerr << e.what() << '\n';
        return 1;
    }
}