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
    };

    [[nodiscard]]
    inline std::vector<RegionConfig> read_directory(SharedMemory& directory)
    {
        namespace H = layout::ControlHeaderOffsets;
        namespace E = layout::EntryOffsets;
        namespace C = layout::Control;
        using State = std::atomic_ref<std::int32_t>;

        static_assert(State::is_always_lock_free);
        static_assert(std::endian::native == std::endian::little);

        auto bytes = directory.bytes();

        if (bytes.size() != directory_capacity)
            throw std::runtime_error("[CORE] - Invalid directory size.");

        auto* address = bytes.data() + H::GatewayState;

        if (reinterpret_cast<std::uintptr_t>(address) % State::required_alignment != 0)
            throw std::runtime_error("[CORE] - Misaligned gateway state.");

        State gateway { *std::start_lifetime_as<std::int32_t>(address) };

        if (gateway.load(std::memory_order_acquire) != layout::ProcessState::Ready)
            throw std::runtime_error("[CORE] - Gateway is not ready.");

        const auto read = [](const std::byte* p)
        {
            std::uint32_t value;
            std::memcpy(&value, p, sizeof(value));
            return value;
        };

        if (read(bytes.data() + H::Magic) != layout::Protocol::Magic ||
            read(bytes.data() + H::Version) != layout::Protocol::Version)
            throw std::runtime_error("[CORE] - Incompatible directory.");

        constexpr auto limit = (directory_capacity - C::HeaderSize) / C::EntrySize;

        const auto count = read(bytes.data() + H::RegionCount);

        if (count == 0 || count > limit)
            throw std::runtime_error("[CORE] - Invalid region count.");

        std::vector<RegionConfig> regions;
        regions.reserve(count);

        for (std::size_t i = 0; i < count; ++i)
        {
            const auto* entry =
                bytes.data() + C::HeaderSize + i * C::EntrySize;

            const auto* name =
                reinterpret_cast<const char*>(entry + E::Name);

            const auto* end =
                std::find(name, name + C::NameSize, '\0');

            if (end == name || end == name + C::NameSize)
                throw std::runtime_error("[CORE] - Empty or unterminated region name.");

            RegionConfig region {
                std::string(name, end),
                read(entry + E::SlotCount),
                read(entry + E::MaxPayloadBytes),
                read(entry + E::Capacity)
            };

            if (region.name.find_first_not_of(
                    "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
                    "abcdefghijklmnopqrstuvwxyz"
                    "0123456789-_") != std::string::npos)
                throw std::runtime_error("[CORE] - Invalid region name.");

            if (std::ranges::find(
                    regions, region.name, &RegionConfig::name) != regions.end())
                throw std::runtime_error("[CORE] - Duplicate region name.");

            if (!std::has_single_bit(region.slot_count) ||
                region.max_payload_bytes == 0 ||
                region.max_payload_bytes % layout::Protocol::CacheLineSize != 0)
                throw std::runtime_error("[CORE] - Invalid slot configuration.");

            constexpr std::uint64_t alignment =
                layout::Region::AllocationAlignment;

            const std::uint64_t stride =
                std::uint64_t{region.max_payload_bytes} +
                RegionConfig::slot_header_size;

            const auto size =
                RegionConfig::header_size + stride * region.slot_count;

            const auto expected =
                (size + alignment - 1) / alignment * alignment;

            if (expected != region.capacity ||
                expected > std::numeric_limits<int>::max())
                throw std::runtime_error("[CORE] - Invalid region capacity.");

            regions.push_back(std::move(region));
        }
        return regions;
    }
}