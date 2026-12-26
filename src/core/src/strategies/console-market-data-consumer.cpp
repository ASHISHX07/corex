#include "corex/console-market-data-consumer.hpp"

#include <iomanip>
#include <iostream>
#include <stdexcept>

namespace corex::upstox
{
    ConsoleMarketDataConsumer::ConsoleMarketDataConsumer(
        std::chrono::milliseconds interval,
        std::size_t sample_limit)
        : _interval { interval },
          _sample_limit { sample_limit }
    {
        if (_interval.count() <= 0 || _sample_limit == 0)
            throw std::invalid_argument("[CORE] - Console print interval and sample limit must be positive.");
    }

    void ConsoleMarketDataConsumer::on_market_data(const MarketDataEvent& event)
    {
        using Clock = std::chrono::steady_clock;

        switch (event.kind)
        {
        case MarketDataEventKind::FeedStateChanged:
        case MarketDataEventKind::MarketInfo:
            return;

        case MarketDataEventKind::Snapshot:
        case MarketDataEventKind::LiveUpdate:
            break;
        }

        const auto now = Clock::now();
        if (_last_data_print != Clock::time_point{} && now - _last_data_print < _interval)
            return;

        _last_data_print = now;

        bool first_instrument = true;
        std::size_t printed = 0;

        for (std::size_t i = 0;
             i < event.market.size() && printed < _sample_limit;
             ++i)
        {
            const auto id = static_cast<InstrumentId>(i);
            const auto& state = event.market.get(id);

            if (!state.is_index || !state.has(field::ltpc))
                continue;

            if (first_instrument)
                std::cout << "[CORE] - ";
            else
                std::cout << " | ";

            std::cout << event.market.key(id)
                      << " LTP " << std::fixed << std::setprecision(2)
                      << state.ltpc.ltp;

            first_instrument = false;
            ++printed;
        }

        if (!first_instrument)
            std::cout << '\n';
    }
}
