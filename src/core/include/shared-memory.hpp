#pragma once

#include <cstddef>
#include <span>
#include <string>

namespace corex::transport
{
    void configure_memory_lock_budget(std::size_t locked_bytes);

    class SharedMemory final
    {
    public:
        SharedMemory(const std::string& name, std::size_t size);
        ~SharedMemory() noexcept;

        SharedMemory(const SharedMemory&) = delete;
        SharedMemory& operator=(const SharedMemory&) = delete;

        SharedMemory(SharedMemory&&) = delete;
        SharedMemory& operator=(SharedMemory&&) = delete;

        [[nodiscard]]
        std::span<std::byte> bytes() noexcept
        {
            return {
                static_cast<std::byte*>(_data),
                _size
            };
        }

        [[nodiscard]]
        std::span<const std::byte> bytes() const noexcept
        {
            return {
                static_cast<const std::byte*>(_data),
                _size
            };
        }

        private:
            void* _data = nullptr;
            std::size_t _size;
    };  

}