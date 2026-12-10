#include "shared-memory.hpp"
#include "message-slot.hpp"

#include <iostream>
#include <thread>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <span>
#include <stdexcept>
#include <exception>

int main(int argc, char* argv[])
{
    if (argc != 2)
        return 1;

    try
    {
        constexpr std::size_t capacity = 4096;
        constexpr int message_count = 100;

        corex::transport::configure_memory_lock_budget(capacity);

        corex::transport::SharedMemory shared{argv[1], capacity};

        corex::transport::MessageSlotReader reader{shared.bytes()};

        for (int expected = 1; expected <= message_count; ++expected)
        {
            const auto start = std::chrono::steady_clock::now();

            while (!reader.try_consume(
                [expected](std::span<const std::byte> payload)
                {
                    if (payload.size() != sizeof(std::int32_t))
                        throw std::runtime_error("Invalid payload.");

                    std::int32_t value{};

                    std::memcpy(
                        &value, payload.data(), sizeof(value));

                    if (value != expected)
                        throw std::runtime_error("Sequence mismatch.");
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