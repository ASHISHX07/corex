#pragma once

#include <cstddef>
#include <span>
#include <string>

namespace corex::transport
{
    class SharedMemory final
    {
    public:
        static void configure_lock_budget(std::size_t bytes);

        SharedMemory(const std::string& name, std::size_t size);
        ~SharedMemory() noexcept;

        SharedMemory(const SharedMemory&) = delete;
        SharedMemory& operator=(const SharedMemory&) = delete;

        SharedMemory(SharedMemory&&) = delete;
        SharedMemory& operator=(SharedMemory&&) = delete;

        [[nodiscard]]
        std::span<std::byte> bytes() noexcept
        {
            return _bytes;
        }

        [[nodiscard]]
        std::span<const std::byte> bytes() const noexcept
        {
            return _bytes;
        }

        private:
            std::span<std::byte> _bytes;
    };  

}