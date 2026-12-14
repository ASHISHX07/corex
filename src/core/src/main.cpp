#include "shared-memory.hpp"
#include "memory-directory.hpp"
#include "spsc-ring-buffer.hpp"

#include <iostream>
#include <chrono>
#include <thread>
#include <cstddef>
#include <cstring>
#include <cstdint>
#include <span>
#include <exception>
#include <stdexcept>
#include <atomic>
#include <memory>

int main()
{
    using namespace corex::transport;

    try
    {
        SharedMemory::configure_lock_budget(directory_capacity);

        SharedMemory directory {
            "CoreX-Directory",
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

        SharedMemory::configure_lock_budget(directory_capacity + config.capacity);

        SharedMemory shared {
            config.name,
            config.capacity
        };

        SpscRingBuffer consumer { shared, config };

        auto* address =
            directory.bytes().data() +
            layout::ControlHeaderOffsets::CoreState;

        auto* state =
            std::start_lifetime_as<std::int32_t>(address);

        std::atomic_ref<std::int32_t> { *state }.store(
            layout::ProcessState::Ready,
            std::memory_order_release);

        std::cout << "[CORE] - Attached to "
            << config.name << std::endl;

        std::uint64_t messages {};
        std::uint64_t total_bytes {};

        const auto process_message =
            [&](std::span<const std::byte> payload)
            {
                ++messages;
                total_bytes += payload.size();
            };

        while (true)
        {
            if (!consumer.try_consume(process_message))
            {
                std::this_thread::sleep_for(
                    std::chrono::microseconds(100));

                continue;
            }

            if (messages == 1 || messages % 100 == 0)
            {
                std::cout << "[CORE] - Messages: " << messages
                        << " | Total bytes: " << total_bytes
                        << std::endl;
            }
        }
    }
    catch (const std::exception& e)
    {
        std::cerr << e.what() << '\n';
        return 1;
    }
}