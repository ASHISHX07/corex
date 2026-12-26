#pragma once

#include "memory-directory.hpp"

#include <atomic>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <concepts>
#include <cstring>
#include <memory>
#include <span>
#include <stdexcept>

namespace corex::transport
{   
    // Read-only view of one slot header. A field is loaded only when it is asked for,
    // so a handler that ignores the metadata pays nothing for it.
    class SlotView final
    {
    public:
        explicit SlotView(const std::byte* slot) noexcept : _slot(slot) {}

        // Increments on every (re)connect of the feed.
        [[nodiscard]] std::uint32_t epoch() const noexcept
        {
            return load<std::uint32_t>(layout::SlotHeaderOffsets::Epoch);
        }

        // Gateway's monotonic clock (ns) when the message was complete; 0 if the gateway is not stamping.
        [[nodiscard]] std::uint64_t receive_ns() const noexcept
        {
            return load<std::uint64_t>(layout::SlotHeaderOffsets::ReceiveTimestamp);
        }

    private:
        template<typename T>
        [[nodiscard]] T load(std::size_t offset) const noexcept
        {
            T value;
            std::memcpy(&value, _slot + offset, sizeof(value));
            return value;
        }

        const std::byte* _slot;
    };

    enum class RingRole : std::uint8_t
    {
        Producer,
        Consumer,
    };

    // One end of an SPSC ring. The producer and the consumer operations live
    // here over one validated geometry:
    //   producer: try_reserve() -> fill payload -> publish()
    //   consumer: try_consume()
    // Each region is used in exactly one direction: one process only reserves
    // and publishes, the peer only consumes. A single instance is not
    // thread-safe and belongs to one thread.
    class SpscRingBuffer final
    {
    private:
        using Sequence = std::uint64_t;
        using AtomicSequence = std::atomic_ref<Sequence>;

        static_assert(AtomicSequence::is_always_lock_free);
        static_assert(std::endian::native == std::endian::little);
        static_assert(sizeof(std::size_t) == 8);

        RingRole _role;

        std::span<std::byte> _bytes;

        std::size_t _slot_count;
        std::size_t _stride;
        std::size_t _max_payload_bytes;

        Sequence* _published {};
        Sequence* _consumed {};

        Sequence _read_sequence {};
        Sequence _write_sequence {};

        std::size_t _reserved_offset {};
        bool _slot_reserved {};

        // Writes a trivially copyable value into the reserved slot header.
        template<class T>
        void store_header(std::size_t offset, T value) noexcept
        {
            std::memcpy(_bytes.data() + _reserved_offset + offset, &value, sizeof(value));
        }

    public:
        SpscRingBuffer(SharedMemory& shared, const RegionConfig& config, RingRole role)
            : _role { role },
              _bytes { shared.bytes() },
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
            static_assert(layout::SlotHeaderOffsets::Epoch + sizeof(std::uint32_t) <= RegionConfig::slot_header_size);
            static_assert(layout::SlotHeaderOffsets::ReceiveTimestamp + sizeof(std::uint64_t) <= RegionConfig::slot_header_size);

            auto* base = _bytes.data();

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
            _write_sequence = AtomicSequence { *_published }.load(std::memory_order_acquire);
        }

        SpscRingBuffer(const SpscRingBuffer&) = delete;
        SpscRingBuffer& operator=(const SpscRingBuffer&) = delete;

        // ---------- producer side ----------
        [[nodiscard]]
        bool has_reservation() const noexcept
        {
            return _slot_reserved;
        }

        // Reserves the next free slot and returns its payload view, which stays
        // valid until publish() or cancel_reservation(). Only one reservation
        // may be outstanding. Returns false when every slot is still unread.
        [[nodiscard]]
        bool try_reserve(std::span<std::byte>& payload)
        {
            if (_role != RingRole::Producer)
                throw std::logic_error("[CORE] - Ring is not opened as a producer.");

            if (_slot_reserved)
                throw std::logic_error("[CORE] - A slot is already reserved.");

            const auto consumed = AtomicSequence { *_consumed }.load(std::memory_order_acquire);
            const auto occupied = _write_sequence - consumed;

            if (occupied > _slot_count)
                throw std::runtime_error("[CORE] - Invalid ring sequence distance.");

            if (occupied == _slot_count)
            {
                payload = {};
                return false;
            }

            const auto index = _write_sequence & (_slot_count - 1);

            _reserved_offset = RegionConfig::header_size + index * _stride;
            _slot_reserved = true;

            payload = _bytes.subspan(_reserved_offset + RegionConfig::slot_header_size, _max_payload_bytes);
            return true;
        }

        // Makes the reserved slot visible to the consumer. The payload must be
        // complete before this call. Epoch and receive timestamp go into the
        // slot header, mirroring the gateway writer.
        void publish(std::uint32_t length, std::uint32_t epoch, std::uint64_t receive_ns)
        {
            if (_role != RingRole::Producer)
                throw std::logic_error("[CORE] - Ring is not opened as a producer.");

            if (!_slot_reserved)
                throw std::logic_error("[CORE] - No slot is reserved.");

            if (length > _max_payload_bytes)
                throw std::invalid_argument("[CORE] - Invalid payload length.");

            store_header(layout::SlotHeaderOffsets::PayloadLength, length);
            store_header(layout::SlotHeaderOffsets::Epoch, epoch);
            store_header(layout::SlotHeaderOffsets::ReceiveTimestamp, receive_ns);

            // Publish only after the payload and the header field stores above
            // are complete.
            ++_write_sequence;

            AtomicSequence { *_published }.store(_write_sequence, std::memory_order_release);

            _slot_reserved = false;
            _reserved_offset = 0;
        }

        // Releases the reservation without publishing anything.
        void cancel_reservation() noexcept
        {
            _slot_reserved = false;
            _reserved_offset = 0;
        }

        // ---------- consumer side ----------
        template<class Handler>
        [[nodiscard]]
        bool try_consume(Handler&& handler)
        {
            if (_role != RingRole::Consumer)
                throw std::logic_error("[CORE] - Ring is not opened as a consumer.");

            const auto published = AtomicSequence { *_published }.load(std::memory_order_acquire);
            const auto available = published - _read_sequence;

            if (available == 0)
                return false;

            if (available > _slot_count)
                throw std::runtime_error("[CORE] - Invalid ring sequence distance.");

            const auto index = _read_sequence & (_slot_count - 1);
            const auto offset = RegionConfig::header_size + index * _stride;

            const auto* slot = _bytes.data() + offset;
            std::uint32_t length {};

            std::memcpy(&length, slot + layout::SlotHeaderOffsets::PayloadLength, sizeof(length));
            if (length > _max_payload_bytes)
                throw std::runtime_error("[CORE] - Invalid payload length.");

            // The payload is borrowed only for this call.
            const std::span<const std::byte> payload = std::span<const std::byte> { _bytes }.subspan(offset + RegionConfig::slot_header_size, length);

            if constexpr (std::invocable<Handler&, std::span<const std::byte>, const SlotView&>)
                handler(payload, SlotView { slot });
            else
                handler(payload);

            ++_read_sequence;

            AtomicSequence {*_consumed }.store(_read_sequence, std::memory_order_release);
            return true;
        }
    };
}