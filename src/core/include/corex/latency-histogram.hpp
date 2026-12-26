#pragma once

#include <array>
#include <bit>
#include <cstdint>

namespace corex
{
    // Allocation-free latency histogram with power-of-two buckets (resolution within 2x).
    // Good enough to see p50/p99/p99.9 and catch regressions without touching the heap.
    class LatencyHistogram final
    {
    public:
        void record(std::uint64_t ns) noexcept
        {
            ++_buckets[std::bit_width(ns)];
            ++_count;
            if (ns > _max) _max = ns;
        }

        // Upper bound (in ns) of the bucket containing the requested percentile.
        [[nodiscard]] std::uint64_t percentile(double p) const noexcept
        {
            if (_count == 0) return 0;
            const auto target = static_cast<std::uint64_t>(p * static_cast<double>(_count - 1)) + 1;
            std::uint64_t seen = 0;
            for (std::size_t i = 0; i < _buckets.size(); ++i)
            {
                seen += _buckets[i];
                if (seen >= target) return i == 0 ? 0 : (std::uint64_t { 1 } << i) - 1;
            }
            return _max;
        }

        [[nodiscard]] std::uint64_t max() const noexcept { return _max; }
        [[nodiscard]] std::uint64_t count() const noexcept { return _count; }

    private:
        std::array<std::uint64_t, 65> _buckets {};
        std::uint64_t _count {};
        std::uint64_t _max {};
    };
}