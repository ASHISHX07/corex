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
            std::cout << "[CORE] feed " << event.feed
                      << ": " << to_string(event.market.phase()) << '\n';
            return;

        case MarketDataEventKind::MarketInfo:
            std::cout << "[CORE] feed " << event.feed
                      << ": market info, sequence " << event.market.sequence() << '\n';

            event.market.for_each_segment(
                [](const std::string& segment, SegmentStatus status)
                {
                    std::cout << "[CORE]   " << segment
                              << " = " << to_string(status) << '\n';
                });
            return;

        case MarketDataEventKind::Snapshot:
        case MarketDataEventKind::LiveUpdate:
            break;
        }

        const auto now = Clock::now();

        if (_last_data_print != Clock::time_point{} &&
            now - _last_data_print < _interval)
            return;

        _last_data_print = now;

        const char* kind =
            event.kind == MarketDataEventKind::Snapshot ? "snapshot" : "live";

        std::cout << "[CORE] feed " << event.feed << ": " << kind
                  << ", sequence " << event.market.sequence()
                  << ", " << event.changed.size() << " instrument(s) changed\n";

        std::size_t printed = 0;

        for (const InstrumentId id : event.changed)
        {
            if (printed >= _sample_limit)
                break;

            const auto& state = event.market.get(id);

            if (state.fields == 0)
                continue;

            print_instrument(event.market.key(id), state);
            ++printed;
        }

        if (event.changed.size() > printed)
            std::cout << "[CORE]   sample shown: " << printed
                      << " of " << event.changed.size() << '\n';
    }

    void ConsoleMarketDataConsumer::print_instrument(
        std::string_view key,
        const InstrumentState& state)
    {
        std::cout << "[CORE]   " << key << std::fixed << std::setprecision(2);

        if (state.has(field::ltpc))
            std::cout << " ltp " << state.ltpc.ltp
                      << " cp " << state.ltpc.cp;

        if (state.depth_levels != 0)
            std::cout << " bid " << state.depth[0].bid_price
                      << " x" << state.depth[0].bid_qty
                      << " ask " << state.depth[0].ask_price
                      << " x" << state.depth[0].ask_qty;

        if (state.has(field::greeks))
            std::cout << " delta " << state.greeks.delta
                      << " theta " << state.greeks.theta;

        if (state.has(field::extended) && !state.is_index)
            std::cout << " iv " << state.ext.iv
                      << " oi " << state.ext.oi
                      << " vol " << state.ext.vtt;

        const auto& day = state.candle(OhlcInterval::Day);

        if (day.ts != 0)
            std::cout << " day O/H/L/C "
                      << day.open << '/' << day.high << '/'
                      << day.low << '/' << day.close;

        std::cout << '\n';
    }
}