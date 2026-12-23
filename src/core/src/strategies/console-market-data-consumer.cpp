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
            throw std::invalid_argument("Console print interval and sample limit must be positive.");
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

        std::size_t printed = 0;
        for (const InstrumentId id : event.changed)
        {
            if (printed >= _sample_limit)
                break;

            const auto& state = event.market.get(id);
            if (!state.is_index || !state.has(field::ltpc))
                continue;

            print_instrument(event.market.key(id), state);
            ++printed;
        }
    }

    void ConsoleMarketDataConsumer::print_instrument(
        std::string_view key,
        const InstrumentState& state)
    {
        std::cout << "[CORE]   " << key << std::fixed << std::setprecision(2);

        if (state.has(field::ltpc))
            std::cout << " ltp " << state.ltpc.ltp;

        std::cout << '\n';
    }
}
