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
    class SpscRingBuffer final
    {
    private:
        using Sequence = std::uint64_t;
        using AtomicSequence = std::atomic_ref<Sequence>;

        static_assert(AtomicSequence::is_always_lock_free);
        static_assert(std::endian::native == std::endian::little);
        static_assert(sizeof(std::size_t) == 8);

        std::span<const std::byte> _bytes;

        std::size_t _slot_count;
        std::size_t _stride;
        std::size_t _max_payload_bytes;

        Sequence* _published {};
        Sequence* _consumed {};

        Sequence _read_sequence {};

    public:
        SpscRingBuffer(SharedMemory& shared, const RegionConfig& config)
            : _bytes { shared.bytes() },
              _slot_count { config.slot_count },
              _stride { RegionConfig::slot_header_size + config.max_payload_bytes },
              _max_payload_bytes { config.max_payload_bytes }
        {
            namespace H = layout::RingHeaderOffsets;

            constexpr auto header = RegionConfig::header_size;
            constexpr auto alignment = layout::Protocol::CacheLineSize;

            static_assert(alignment % AtomicSequence::required_alignment == 0);
            static_assert(H::WriteSequence % alignment == 0);
            static_assert(H::ReadSequence % alignment == 0);
            static_assert(H::WriteSequence != H::ReadSequence);
            static_assert(H::WriteSequence + sizeof(Sequence) <= header);
            static_assert(H::ReadSequence + sizeof(Sequence) <= header);
            static_assert(layout::SlotHeaderOffsets::PayloadLength + sizeof(std::uint32_t) <= RegionConfig::slot_header_size);

            auto* base = shared.bytes().data();

            if (!base ||
                reinterpret_cast<std::uintptr_t>(base) % alignment != 0 ||
                !std::has_single_bit(_slot_count) ||
                _max_payload_bytes == 0 ||
                _max_payload_bytes % alignment != 0)
            {
                throw std::invalid_argument("[CORE] - Invalid ring configuration");
            }

            if (_bytes.size() != config.capacity ||
                _bytes.size() < header ||
                _slot_count > (_bytes.size() - header) / _stride)
            {
                throw std::invalid_argument("[CORE] - Invalid ring capacity.");
            }

            _published = std::start_lifetime_as<Sequence>(base + H::WriteSequence);

            _consumed = std::start_lifetime_as<Sequence>(base + H::ReadSequence);

            // Attach without resetting either shared counter.
            _read_sequence = AtomicSequence { *_consumed }.load(std::memory_order_acquire);
        }



        SpscRingBuffer(const SpscRingBuffer&) = delete;
        SpscRingBuffer& operator=(const SpscRingBuffer&) = delete;

        template<class Handler>
        [[nodiscard]]
        bool try_consume(Handler&& handler)
        {
            const auto published = AtomicSequence { *_published }.load(std::memory_order_acquire);
            const auto available = published - _read_sequence;

            if (available == 0)
                return false;

            if (available > _slot_count)
                throw std::runtime_error("[CORE] - Invalid ring sequence distance.");

            const auto index = _read_sequence & (_slot_count - 1);
            const auto offset = RegionConfig::header_size + index * _stride;

            std::uint32_t length {};

            std::memcpy(&length, _bytes.data() + offset + layout::SlotHeaderOffsets::PayloadLength, sizeof(length));

            if (length > _max_payload_bytes)
                throw std::runtime_error("[CORE] - Invalid payload length.");

            // The payload is borrowed only for this call.
            handler(_bytes.subspan(offset + RegionConfig::slot_header_size, length));
            ++_read_sequence;

            AtomicSequence {*_consumed }.store(_read_sequence, std::memory_order_release);
            return true;
        }
    };
}