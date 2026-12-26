#pragma once

#include "corex/upstox-market-data.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace corex::upstox
{
    // Index in this session's region descriptors; no shared-memory name exposed.
    using FeedId = std::size_t;

    enum class MarketDataEventKind : std::uint8_t
    {
        Snapshot,
        LiveUpdate,
        MarketInfo,
        FeedStateChanged
    };

    struct MarketDataEvent final
    {
        FeedId feed;
        MarketDataEventKind kind;
        const UpstoxMarketData& market;
        std::span<const InstrumentId> changed;
    };

    class IMarketDataConsumer
    {
    public:
        virtual ~IMarketDataConsumer() = default;

        // Called synchronously on the engine's feed thread, before the ring slot is released.
        // Treat the event and its borrowed data as valid only during this call.
        // Do not retain the event, changed span, or references obtained from market.
        // Keep this callback short; slow work delays consumption of the feed.
        virtual void on_market_data(const MarketDataEvent& event) = 0;
    };
}