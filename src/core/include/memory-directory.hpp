#pragma once

#include "shared-memory.hpp"
#include "transport-layout.hpp"

#include <algorithm>
#include <atomic>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace corex::transport
{
    inline constexpr std::size_t directory_capacity { layout::Control::Capacity };

    struct RegionConfig
    {
        static constexpr std::size_t header_size { layout::Region::HeaderSize };
        static constexpr std::size_t slot_header_size { layout::Region::SlotHeaderSize};

        std::string name;
        std::uint32_t slot_count;
        std::uint32_t max_payload_bytes;
        std::uint32_t capacity;
        std::uint32_t kind {};              // what the region carries (layout::RegionKind)
        std::uint32_t max_instruments {};   // most instruments the gateway will subscribe at once
    };

    class MemoryDirectory final
    {
    private:
        using State = std::atomic_ref<std::int32_t>;

        SharedMemory _memory;
        State _gateway;
        State _core;

        bool _ready = false;

        static SharedMemory open_directory(const std::string& name)
        {
            SharedMemory::configure_lock_budget(directory_capacity);
            return SharedMemory{name, directory_capacity};
        }

        State bind_state(std::size_t offset)
        {
            static_assert(State::is_always_lock_free);

            if (offset > _memory.bytes().size() || _memory.bytes().size() - offset < sizeof(std::int32_t))
            {
                throw std::runtime_error("Invalid state offset.");
            }
            auto* address = _memory.bytes().data() + offset;

            if (reinterpret_cast<std::uintptr_t>(address) % State::required_alignment != 0)
            {
                throw std::runtime_error("Misaligned process state.");
            }

            return State{ *std::start_lifetime_as<std::int32_t>(address) };
        }

        std::vector<RegionConfig> read_regions() const;

    public:
        const std::vector<RegionConfig> regions;

        explicit MemoryDirectory(const std::string& name)
            : _memory(open_directory(name)),
            _gateway{bind_state(layout::ControlHeaderOffsets::GatewayState)},
            _core{bind_state(layout::ControlHeaderOffsets::CoreState)},
            regions{read_regions()}
        {
            constexpr std::size_t max_locked_bytes = layout::Limits::MaxLockedBytes;

            static_assert(directory_capacity <= max_locked_bytes);

            std::size_t total = directory_capacity;

            for (const auto& region : regions)
            {
                if (region.capacity > max_locked_bytes - total)
                    throw std::runtime_error("Memory budget exceeded.");

                total += region.capacity;
            }

            SharedMemory::configure_lock_budget(total);
        }

        [[nodiscard]]
        bool gateway_ready() const noexcept
        {
            return _gateway.load(std::memory_order_acquire) == layout::ProcessState::Ready;
        }

        void mark_ready()
        {
            std::int32_t expected = layout::ProcessState::Initializing;

            if (!_core.compare_exchange_strong(expected, layout::ProcessState::Ready, std::memory_order_acq_rel))
            {
                throw std::runtime_error("[CORE] - session already in use or stopped.");
            }
            _ready = true;
        }

        ~MemoryDirectory() noexcept
        {
            if (_ready)
            {
                _core.store(layout::ProcessState::Stopped, std::memory_order_release);
            }
        }
    };

    inline std::vector<RegionConfig> MemoryDirectory::read_regions() const
    {
        namespace H = layout::ControlHeaderOffsets;
        namespace E = layout::EntryOffsets;
        namespace C = layout::Control;

        static_assert(std::endian::native == std::endian::little);

        if (!gateway_ready())
            throw std::runtime_error("[CORE] - Gateway is not ready.");

        const auto bytes = _memory.bytes();

        if (bytes.size() != directory_capacity)
            throw std::runtime_error("[CORE] - Invalid directory size.");

        const auto read = [](const std::byte* p)
        {
            std::uint32_t value;
            std::memcpy(&value, p, sizeof(value));
            return value;
        };

        if (read(bytes.data() + H::Magic) != layout::Protocol::Magic || read(bytes.data() + H::Version) != layout::Protocol::Version)
            throw std::runtime_error("[CORE] - Incompatible directory.");

        constexpr auto limit = (directory_capacity - C::HeaderSize) / C::EntrySize;

        const auto count = read(bytes.data() + H::RegionCount);

        if (count == 0 || count > limit)
            throw std::runtime_error("[CORE] - Invalid region count.");

        std::vector<RegionConfig> regions;
        regions.reserve(count);

        for (std::size_t i = 0; i < count; ++i)
        {
            const auto* entry = bytes.data() + C::HeaderSize + i * C::EntrySize;
            const auto* name = reinterpret_cast<const char*>(entry + E::Name);
            const auto* end = std::find(name, name + C::NameSize, '\0');

            if (end == name || end == name + C::NameSize)
                throw std::runtime_error("[CORE] - Empty or unterminated region name.");

            RegionConfig region {
                std::string(name, end),
                read(entry + E::SlotCount),
                read(entry + E::MaxPayloadBytes),
                read(entry + E::Capacity),
                read(entry + E::Kind),
                read(entry + E::MaxInstruments)
            };

            if (region.name.find_first_not_of(
                    "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
                    "abcdefghijklmnopqrstuvwxyz"
                    "0123456789-_") != std::string::npos)
                throw std::runtime_error("[CORE] - Invalid region name.");

            if (std::ranges::find(regions, region.name, &RegionConfig::name) != regions.end())
                throw std::runtime_error("[CORE] - Duplicate region name.");

            if (!std::has_single_bit(region.slot_count) ||
                region.max_payload_bytes == 0 ||
                region.max_payload_bytes % layout::Protocol::CacheLineSize != 0)
                throw std::runtime_error("[CORE] - Invalid slot configuration.");

            constexpr std::uint64_t alignment = layout::Region::AllocationAlignment;
            const std::uint64_t stride = std::uint64_t{region.max_payload_bytes} + RegionConfig::slot_header_size;
            const auto size = RegionConfig::header_size + stride * region.slot_count;
            const auto expected = (size + alignment - 1) / alignment * alignment;

            if (expected != region.capacity || expected > std::numeric_limits<int>::max())
                throw std::runtime_error("[CORE] - Invalid region capacity.");

            regions.push_back(std::move(region));
        }
        return regions;
    }
}