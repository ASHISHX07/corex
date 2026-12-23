#include "corex/upstox-feed.hpp"

#include <limits>

namespace corex::upstox
{
    namespace 
    {
        google::protobuf::ArenaOptions make_options(std::byte* block, std::size_t size)
        {
            google::protobuf::ArenaOptions options;
            options.initial_block = reinterpret_cast<char*>(block);
            options.initial_block_size = size;
            return options;
        }
    }

    FeedParser::FeedParser(std::size_t arena_bytes)
        : _block_size { arena_bytes },
          _block { std::make_unique<std::byte[]>(arena_bytes) },  // value-initialised: pages are touched now, not on the hot path
          _arena { make_options(_block.get(), arena_bytes) }
    {
    }

    const pb::FeedResponse* FeedParser::parse(std::span<const std::byte> payload)
    {
        _arena.Reset();   // frees nothing when the previous frame fit the initial block

        // An empty payload parses "successfully" as a default message, and the
        // default Type is initial_feed, so reject it explicitly.
        if (payload.empty() ||
            payload.size() > static_cast<std::size_t>(std::numeric_limits<int>::max()))
        {
            ++_invalid;
            return nullptr;
        }

        auto* response = google::protobuf::Arena::Create<pb::FeedResponse>(&_arena);

        if (!response->ParseFromArray(payload.data(), static_cast<int>(payload.size())))
        {
            ++_invalid;
            return nullptr;
        }

        if (_arena.SpaceAllocated() > _block_size)
            ++_arena_growth_frames;

        ++_decoded;
        return response;
    }
}
