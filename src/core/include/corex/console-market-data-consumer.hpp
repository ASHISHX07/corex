#pragma once

#include "corex/market-data-consumer.hpp"

#include <chrono>
#include <cstddef>

namespace corex::upstox
{
    class ConsoleMarketDataConsumer final : public IMarketDataConsumer
    {
    public:
        ConsoleMarketDataConsumer(
            std::chrono::milliseconds interval,
            std::size_t sample_limit);

        void on_market_data(const MarketDataEvent& event) override;

    private:

        std::chrono::milliseconds _interval;
        std::size_t _sample_limit;
        std::chrono::steady_clock::time_point _last_data_print {};
    };
}