#include "corex/upstox-market-data.hpp"
#include "corex/upstox-feed.hpp"

#include <algorithm>

namespace corex::upstox
{
    namespace
    {
        SegmentStatus to_status(pb::MarketStatus s) noexcept
        {
            switch (s)
            {
            case pb::PRE_OPEN_START: return SegmentStatus::PreOpenStart;
            case pb::PRE_OPEN_END:   return SegmentStatus::PreOpenEnd;
            case pb::NORMAL_OPEN:    return SegmentStatus::NormalOpen;
            case pb::NORMAL_CLOSE:   return SegmentStatus::NormalClose;
            case pb::CLOSING_START:  return SegmentStatus::ClosingStart;
            case pb::CLOSING_END:    return SegmentStatus::ClosingEnd;
            default:                 return SegmentStatus::Unknown;
            }
        }

        // Interval strings per the Upstox V3 docs ("1d", "I1", "I30"); verify against a real frame.
        std::optional<OhlcInterval> to_interval(const std::string& s) noexcept
        {
            if (s == "1d")  return OhlcInterval::Day;
            if (s == "I1")  return OhlcInterval::Min1;
            if (s == "I30") return OhlcInterval::Min30;
            return std::nullopt;
        }

        // ---- field-group writers: each overwrites exactly one group ----

        void write(InstrumentState& s, const pb::LTPC& p)
        {
            s.ltpc.ltp = p.ltp();
            s.ltpc.ltt = p.ltt();
            s.ltpc.ltq = p.ltq();
            s.ltpc.cp  = p.cp();
            s.ltpc.iep = p.has_iep() ? std::optional<double> { p.iep().value() } : std::nullopt;
            s.ltpc.cts_vwap = p.has_ctsvwap() ? std::optional<double> { p.ctsvwap().value() } : std::nullopt;
            s.fields |= field::ltpc;
        }

        void write(InstrumentState& s, const pb::OptionGreeks& g)
        {
            s.greeks = { g.delta(), g.theta(), g.gamma(), g.vega(), g.rho() };
            s.fields |= field::greeks;
        }

        void write(InstrumentState& s, const pb::MarketLevel& m)
        {
            const auto n = std::min<std::size_t>(m.bidaskquote_size(), s.depth.size());
            for (std::size_t i = 0; i < n; ++i)
            {
                const auto& q = m.bidaskquote(static_cast<int>(i));
                s.depth[i] = { q.bidq(), q.bidp(), q.askq(), q.askp() };
            }
            s.depth_levels = static_cast<std::uint8_t>(n);
            s.fields |= field::depth;
        }

        void write(InstrumentState& s, const pb::MarketOHLC& m)
        {
            bool any = false;
            for (const auto& o : m.ohlc())
            {
                const auto interval = to_interval(o.interval());
                if (!interval)
                    continue;

                s.ohlc[static_cast<std::size_t>(*interval)] =
                    { o.open(), o.high(), o.low(), o.close(), o.vol(), o.ts() };
                any = true;
            }
            if (any)
                s.fields |= field::ohlc;
        }

        void write(InstrumentState& s, const pb::MarketFullFeed& m)
        {
            s.is_index = false;

            if (m.has_ltpc())         write(s, m.ltpc());
            if (m.has_marketlevel())  write(s, m.marketlevel());
            if (m.has_optiongreeks()) write(s, m.optiongreeks());
            if (m.has_marketohlc())   write(s, m.marketohlc());

            s.ext = { m.atp(), m.vtt(), m.oi(), m.iv(), m.tbq(), m.tsq(),
                      m.iep(), m.rp(), m.ieq(), m.iiqtotal(), m.iiqm(), m.caseligible() };
            s.fields |= field::extended;
        }

        void write(InstrumentState& s, const pb::IndexFullFeed& m)
        {
            s.is_index = true;

            if (m.has_ltpc())       write(s, m.ltpc());
            if (m.has_marketohlc()) write(s, m.marketohlc());
        }

        void write(InstrumentState& s, const pb::FullFeed& f)
        {
            if (f.has_marketff())      write(s, f.marketff());
            else if (f.has_indexff())  write(s, f.indexff());
        }

        void write(InstrumentState& s, const pb::FirstLevelWithGreeks& f)
        {
            if (f.has_ltpc())         write(s, f.ltpc());
            if (f.has_optiongreeks()) write(s, f.optiongreeks());

            if (f.has_firstdepth())
            {
                const auto& q = f.firstdepth();
                s.depth[0] = { q.bidq(), q.bidp(), q.askq(), q.askp() };
                s.depth_levels = 1;
                s.fields |= field::depth;
            }

            // This variant only carries vtt/oi/iv; leave the other extended fields alone.
            s.ext.vtt = f.vtt();
            s.ext.oi  = f.oi();
            s.ext.iv  = f.iv();
            s.fields |= field::extended;
        }
    }

    UpstoxMarketData::UpstoxMarketData(std::size_t expected_instruments)
    {
        // Reserve up front: growing _states would invalidate references held mid-callback.
        _states.reserve(expected_instruments);
        _keys.reserve(expected_instruments);
        _index.reserve(expected_instruments);
        _changed.reserve(expected_instruments);
    }

    void UpstoxMarketData::apply(const pb::FeedResponse& response)
    {
        ++_sequence;
        _changed.clear();

        switch (response.type())
        {
        case pb::initial_feed:
            apply_feeds(response, true);
            _phase = FeedPhase::Live;
            ++_stats.snapshots;
            break;

        case pb::live_feed:
            if (_phase != FeedPhase::Live)
            {
                ++_stats.live_dropped_not_ready;   // no trustworthy baseline to merge into
                break;
            }
            apply_feeds(response, false);
            ++_stats.live_updates;
            break;

        case pb::market_info:
            apply_market_info(response.marketinfo());
            ++_stats.market_infos;
            break;

        default:
            ++_stats.unknown_frame_types;
            break;
        }
    }

    void UpstoxMarketData::mark_desynced() noexcept
    {
        _phase = FeedPhase::Desynced;
    }

    void UpstoxMarketData::reset() noexcept
    {
        _phase = FeedPhase::AwaitingSnapshot;
        _changed.clear();

        for (auto& state : _states)
        {
            state.fields = 0;
            state.depth_levels = 0;
        }
    }

    const char* to_string(SegmentStatus status) noexcept
    {
        switch (status)
        {
        case SegmentStatus::PreOpenStart: return "PRE_OPEN_START";
        case SegmentStatus::PreOpenEnd:   return "PRE_OPEN_END";
        case SegmentStatus::NormalOpen:   return "NORMAL_OPEN";
        case SegmentStatus::NormalClose:  return "NORMAL_CLOSE";
        case SegmentStatus::ClosingStart: return "CLOSING_START";
        case SegmentStatus::ClosingEnd:   return "CLOSING_END";
        default:                          return "UNKNOWN";
        }
    }

    const char* to_string(FeedPhase phase) noexcept
    {
        switch (phase)
        {
        case FeedPhase::AwaitingSnapshot: return "awaiting snapshot";
        case FeedPhase::Live:             return "live";
        case FeedPhase::Desynced:         return "desynced";
        }
        return "?";
    }

    void UpstoxMarketData::apply_market_info(const pb::MarketInfo& info)
    {
        // Merge, don't replace: a later frame may carry only the segments that changed.
        for (const auto& [segment, status] : info.segmentstatus())
            _segments.insert_or_assign(segment, to_status(static_cast<pb::MarketStatus>(status)));

        for (const auto& [segment, v] : info.casmarketstatus())
            _cas.insert_or_assign(segment, StatusInfo { v.status(), v.updatedtime() });

        for (const auto& [segment, v] : info.preopensessionstatus())
            _pre_open.insert_or_assign(segment, StatusInfo { v.status(), v.updatedtime() });

        for (const auto& [key, v] : info.expiringindexstatus())
            _expiring_index.insert_or_assign(key, StatusInfo { v.status(), v.updatedtime() });
    }

    void UpstoxMarketData::apply_feeds(const pb::FeedResponse& response, bool snapshot)
    {
        for (const auto& [key, feed] : response.feeds())
        {
            const auto id = intern(key, !snapshot);
            auto& state = _states[id];

            if (snapshot)
            {
                // A snapshot is authoritative for this instrument: drop everything stale.
                state.fields = 0;
                state.depth_levels = 0;
            }

            if (feed.has_ltpc())                      write(state, feed.ltpc());
            else if (feed.has_fullfeed())             write(state, feed.fullfeed());
            else if (feed.has_firstlevelwithgreeks()) write(state, feed.firstlevelwithgreeks());
            else
            {
                ++_stats.empty_feeds;
                continue;
            }

            state.update_seq = _sequence;
            state.feed_ts = response.currentts();
            _changed.push_back(id);
        }
    }

    InstrumentId UpstoxMarketData::intern(const std::string& key, bool from_live)
    {
        if (const auto it = _index.find(key); it != _index.end())
            return it->second;

        const auto id = static_cast<InstrumentId>(_states.size());
        _states.emplace_back();
        _keys.push_back(key);
        _index.emplace(key, id);

        if (from_live)
            ++_stats.instruments_created_by_live;

        return id;
    }

    InstrumentId UpstoxMarketData::find(std::string_view key) const noexcept
    {
        const auto it = _index.find(key);
        return it == _index.end() ? invalid_instrument : it->second;
    }

    const InstrumentState* UpstoxMarketData::try_get(std::string_view key) const noexcept
    {
        const auto id = find(key);
        return id == invalid_instrument ? nullptr : &_states[id];
    }

    const StatusInfo* UpstoxMarketData::expiring_index_status(std::string_view key) const noexcept
    {
        const auto it = _expiring_index.find(key);
        return it == _expiring_index.end() ? nullptr : &it->second;
    }

    SegmentStatus UpstoxMarketData::segment_status(std::string_view segment) const noexcept
    {
        const auto it = _segments.find(segment);
        return it == _segments.end() ? SegmentStatus::Unknown : it->second;
    }

    const StatusInfo* UpstoxMarketData::cas_status(std::string_view segment) const noexcept
    {
        const auto it = _cas.find(segment);
        return it == _cas.end() ? nullptr : &it->second;
    }

    const StatusInfo* UpstoxMarketData::pre_open_status(std::string_view segment) const noexcept
    {
        const auto it = _pre_open.find(segment);
        return it == _pre_open.end() ? nullptr : &it->second;
    }
}