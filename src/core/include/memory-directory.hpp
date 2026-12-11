#pragma once

#include "shared-memory.hpp"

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
#include <vector>

namespace corex::transport
{
    struct RegionConfig
    {
        static constexpr std::size_t header_size { 256 };
        static constexpr std::size_t slot_header_size { 64 };
        static constexpr std::size_t allocation_alignment { 4096 };

        std::string name;
        std::uint32_t slot_count;
        std::uint32_t max_payload_bytes;
        std::uint32_t capacity;
    };

    inline constexpr std::size_t directory_capacity { 4096 };

    [[nodiscard]]
    inline std::vector<RegionConfig> read_directory(SharedMemory& directory)
    {
        constexpr std::uint32_t magic { 0x45524F43 };
        constexpr std::uint32_t version { 1 };

        constexpr std::size_t header_size { 64 };
        constexpr std::size_t entry_size { 80 };
        constexpr std::size_t name_size { 64 };

        constexpr auto max_regions = (directory_capacity - header_size) / entry_size;

        using State = std::int32_t;
        using AtomicState = std::atomic_ref<State>;

        static_assert(AtomicState::is_always_lock_free);
        static_assert(std::endian::native == std::endian::little);

        auto bytes = directory.bytes();

        if (bytes.size() != directory_capacity || 
            reinterpret_cast<std::uintptr_t>(bytes.data()) % AtomicState::required_alignment != 0)
            throw std::runtime_error("[CORE] - Invalid memory directory.");

        auto* state_ptr = std::start_lifetime_as<State>(bytes.data());

        AtomicState state { *state_ptr };

        if (state.load(std::memory_order_acquire) != 1)
            throw std::runtime_error("[CORE] - Memory Directory is not ready.");

        const auto read_u32 = [](const std::byte* address)
        {
            std::uint32_t value{};
            std::memcpy(&value, address, sizeof(value));
            return value;
        };

        if (read_u32(bytes.data() + 4) != magic || read_u32(bytes.data() + 8) != version)
            throw std::runtime_error("[CORE] - Incomplete memory directory.");

        const auto count = read_u32(bytes.data() + 12);

        if (count == 0 || count > max_regions)
            throw std::runtime_error("[CORE] - Invalid region count.");

        std::vector<RegionConfig> regions;
        regions.reserve(count);

        for (std::uint32_t i = 0; i < count; ++i)
        {
            const auto entry = bytes.subspan(header_size + i * entry_size, entry_size);
            const auto name_bytes = entry.first(name_size);
            const auto end = std::find(name_bytes.begin(), name_bytes.end(), std::byte { 0 });

            if (end == name_bytes.begin() || end == name_bytes.end())
                throw std::runtime_error("[CORE] - Invalid memory region name.");

            std::string name (static_cast<std::size_t>(end - name_bytes.begin()), '\0');

            std::memcpy(name.data(), name_bytes.data(), name.size());

            if (name.find_first_not_of(
                    "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
                    "abcdefghijklmnopqrstuvwxyz"
                    "0123456789-_") != std::string::npos)
                throw std::runtime_error("[CORE] - Invalid memory region name.");

            RegionConfig config {
                name,
                read_u32(entry.data() + 64),
                read_u32(entry.data() + 68),
                read_u32(entry.data() + 72),
            };

            if (!std::has_single_bit(config.slot_count) ||
                config.max_payload_bytes == 0 ||
                config.max_payload_bytes % 64 != 0)
                throw std::runtime_error("[CORE] - Invalid memory region configuration.");

            const std::uint64_t size =
                RegionConfig::header_size +
                static_cast<std::uint64_t>(config.slot_count) *
                (RegionConfig::slot_header_size + static_cast<std::uint64_t>(config.max_payload_bytes));

            constexpr auto alignment = RegionConfig::allocation_alignment;
            const auto expected = (size + alignment - 1) / alignment * alignment;

            if (expected != config.capacity || expected > std::numeric_limits<int>::max())
                throw std::runtime_error("[CORE] - Invalid memory region capacity.");

            if (std::any_of(
                regions.begin(), regions.end(),
                [&](const RegionConfig& existing)
                {
                    return existing.name == config.name;
                }
            ))
            {
                throw std::runtime_error("[CORE] - Duplicate memory region name.");
            }

            regions.push_back(config);
        }

        return regions;
    }
}