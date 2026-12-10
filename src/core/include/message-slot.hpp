#pragma once

#include <atomic>
#include <bit>
#include <cstdint>
#include <cstddef>
#include <memory>
#include <span>
#include <stdexcept>
#include <cstring>

namespace corex::transport
{
    class MessageSlotReader final
    {
    private:
        using State = std::int32_t;
        using AtomicState = std::atomic_ref<State>;

        static constexpr State empty { 0 };
        static constexpr State ready { 1 };

        static constexpr std::size_t length_offset { 4 };
        static constexpr std::size_t payload_offset { 64 };

        std::span<std::byte> _bytes;
        State* _state;

        static_assert(AtomicState::is_always_lock_free);
        static_assert(std::endian::native == std::endian::little);

    public:
        explicit MessageSlotReader(std::span<std::byte> bytes) : _bytes { bytes }
        {
            if (bytes.size() < payload_offset ||
                reinterpret_cast<std::uintptr_t>(bytes.data()) % AtomicState::required_alignment != 0)
            {
                throw std::invalid_argument("[CORE] - Invalid message slot.");
            }
            _state = std::start_lifetime_as<State>(bytes.data());
        }

        MessageSlotReader(const MessageSlotReader&) = delete;
        MessageSlotReader& operator=(const MessageSlotReader&) = delete;

        template<class Handler>
        [[nodiscard]]
        bool try_consume(Handler&& handler)
        {
            AtomicState state { *_state };

            const auto current = state.load(std::memory_order_acquire);

            if (current == empty)
                return false;

            if (current != ready)
                throw std::runtime_error("[CORE] - Invalid slot state.");

            std::int32_t length {};
            std::memcpy(&length, _bytes.data() + length_offset, sizeof(length));

            if (length < 0 || static_cast<std::size_t>(length) > _bytes.size() - payload_offset)
                throw std::runtime_error("[CORE] - Invalid message length");

            handler(std::span<const std::byte>{_bytes.subspan(payload_offset, static_cast<std::size_t>(length))});

            state.store(empty, std::memory_order_release);

            return true;
        }
    };
}