#pragma once

#include "memory-directory.hpp"

#include <atomic>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <memory>
#include <span>
#include <stdexcept>

namespace corex::transport
{
    class SpscRingConsumer final
    {
    private:
        using Sequence = std::uint64_t;
        using AtomicSequence = std::atomic_ref<Sequence>;

        static constexpr std::size_t write_offset { 0 };
        static constexpr std::size_t read_offset { 64 };

        static_assert(AtomicSequence::is_always_lock_free);
        static_assert(std::endian::native == std::endian::little);
        static_assert(64 % AtomicSequence::required_alignment == 0);

        std::span<std::byte> _bytes;

        std::size_t _slot_count;
        std::size_t _slot_stride;
        std::size_t _max_payload_bytes;

        Sequence* _published {};
        Sequence* _consumed {};

        Sequence _read_sequence {};

        [[nodiscard]]
        std::size_t slot_offset() const noexcept
        {
            const auto index =
                _read_sequence & (_slot_count - 1);

            return RegionConfig::header_size +
                index * _slot_stride;
        }

    public:
        explicit SpscRingConsumer(SharedMemory& shared, const RegionConfig& config)
            : _bytes { shared.bytes() },
              _slot_count { config.slot_count },
              _slot_stride {
                  RegionConfig::slot_header_size +
                  static_cast<std::size_t>(config.max_payload_bytes)
              },
              _max_payload_bytes { config.max_payload_bytes }
        {
            if (_bytes.size() != config.capacity ||
                !std::has_single_bit(_slot_count) ||
                _max_payload_bytes == 0 ||
                _max_payload_bytes % 64 != 0 ||
                reinterpret_cast<std::uintptr_t>(_bytes.data()) % 64 != 0)
            {
                throw std::invalid_argument("Invalid ring configuration.");
            }

            const auto required =
                RegionConfig::header_size +
                static_cast<std::uint64_t>(_slot_count) * _slot_stride;

            if (required > _bytes.size())
                throw std::invalid_argument("Invalid ring capacity.");

            _published = std::start_lifetime_as<Sequence>(_bytes.data() + write_offset);

            _consumed = std::start_lifetime_as<Sequence>(_bytes.data() + read_offset);

            if (AtomicSequence{*_consumed}.load(std::memory_order_acquire) != 0)
            {
                throw std::runtime_error(
                    "Cannot attach to a previously consumed ring.");
            }
        }

        SpscRingConsumer(const SpscRingConsumer&) = delete;
        SpscRingConsumer& operator=(const SpscRingConsumer&) = delete;

        template<class Handler>
        [[nodiscard]]
        bool try_consume(Handler&& handler)
        {
            AtomicSequence published { *_published };

            const auto available = published.load(std::memory_order_acquire) - _read_sequence;

            if (available == 0)
                return false;

            if (available > _slot_count)
                throw std::runtime_error("Invalid ring state.");

            const auto offset = slot_offset();

            std::uint32_t length {};

            std::memcpy(&length, _bytes.data() + offset, sizeof(length));

            if (length > _max_payload_bytes)
                throw std::runtime_error("Invalid message length.");

            std::span<const std::byte> payload = _bytes.subspan(offset + RegionConfig::slot_header_size, length);

            handler(payload);

            ++_read_sequence;

            AtomicSequence{*_consumed}.store(_read_sequence, std::memory_order_release);

            return true;
        }
    };
}