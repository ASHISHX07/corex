#pragma once

#include "UpstoxMarketDataFeed.pb.h"

#include "google/protobuf/arena.h"

#include <cstdint>
#include <cstddef>
#include <memory>
#include <span>

namespace corex::upstox
{
    namespace pb = com::upstox::marketdatafeederv3udapi::rpc::proto;

    // Decodes one WebSocket message into a FeedResponse that lives in a pre-allocated arena.
    // The arena block is allocated and touched once in the constructor;
    // each parse() resets it, so steady-state decoding performs no heap allocation.
    class FeedParser final
    {
    public:
        explicit FeedParser(std::size_t arena_bytes = 4u << 20);

        FeedParser(const FeedParser&) = delete;
        FeedParser& operator=(const FeedParser&) = delete;

        // Returns nullptr if the payload is not a valid FeedResponse.
        // The result (and everything inside it) is invalidated by the next parse().
        [[nodiscard]] const pb::FeedResponse* parse(std::span<const std::byte> payload);
        
        [[nodiscard]] std::uint64_t decoded() const noexcept { return _decoded; }
        [[nodiscard]] std::uint64_t invalid() const noexcept { return _invalid; }

        // Frames that did not fit the arena block (each one cost real heap allocations).
        // If this is non-zero, construct the parser with a bigger arena.
        [[nodiscard]] std::uint64_t oversized() const noexcept { return _oversized; }

    private:
        std::size_t _block_size;
        std::unique_ptr<std::byte[]> _block;
        google::protobuf::Arena _arena;

        std::uint64_t _decoded {};
        std::uint64_t _invalid {};
        std::uint64_t _oversized {};
    };
}