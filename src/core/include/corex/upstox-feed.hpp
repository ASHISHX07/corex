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

    // Decodes one WebSocket message into a FeedResponse.
    // Each parse() resets the arena; Protobuf may allocate extra blocks.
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

        // Frames where total arena allocation exceeded the initial block.
        [[nodiscard]] std::uint64_t arena_growth_frames() const noexcept
        {
            return _arena_growth_frames;
        }

    private:
        std::size_t _block_size;
        std::unique_ptr<std::byte[]> _block;
        google::protobuf::Arena _arena;

        std::uint64_t _decoded {};
        std::uint64_t _invalid {};
        std::uint64_t _arena_growth_frames {};
    };
}