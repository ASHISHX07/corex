#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

namespace com::upstox::marketdatafeederv3udapi::rpc::proto
{
    class FeedResponse;
    class MarketInfo;
}

namespace corex::upstox
{
    // ---------- strategy-facing types (no protobuf in here) ----------
    using InstrumentId = std::uint32_t;
    inline constexpr InstrumentId invalid_instrument = static_cast<InstrumentId>(-1);
    inline constexpr std::size_t max_depth = 30;     // full_d30

    enum class FeedPhase : std::uint8_t
    {
        AwaitingSnapshot,   // nothing trustworthy yet
        Live,               // snapshot applied, live updates flowing
        Desynced            // a frame was lost/invalid; wait for next snapshot
    };

    enum class SegmentStatus : std::uint8_t
    {
        PreOpenStart, PreOpenEnd, NormalOpen, NormalClose, ClosingStart, ClosingEnd, Unknown
    };

    struct StatusInfo
    {
        std::string status;
        std::int64_t updated_time {};
    };

    struct Quote
    {
        std::int64_t bid_qty {};
        double bid_price {};
        std::int64_t ask_qty {};
        double ask_price {};
    };

    struct Ltpc
    {
        double ltp {};
        std::int64_t ltt {};
        std::int64_t ltq {};
        double cp {};                 // "cp" in the feed (previous close; verify in Upstox docs)
        std::optional<double> iep;    // indicative equilibrium price, only in pre-open
        std::optional<double> cts_vwap;   // "ctsVwap" in the feed; absent unless Upstox sends it
    };

    struct Greeks { double delta {}, theta {}, gamma {}, vega {}, rho {}; };

    enum class OhlcInterval : std::uint8_t { Day, Min1, Min30, Count };

    struct Ohlc
    {
        double open {}, high {}, low {}, close {};
        std::int64_t volume {};
        std::int64_t ts {};           // ts == 0 means "never received"
    };

    struct Extended
    {
        double atp {};
        std::int64_t vtt {};
        double oi {};
        double iv {};
        double tbq {};
        double tsq {};
        double iep {};
        double rp {};
        std::int64_t ieq {};
        std::int64_t iiq_total {};
        std::int64_t iiq_m {};
        bool cas_eligible {};
    };

    namespace field   // bits for InstrumentState::fields
    {
        inline constexpr std::uint8_t ltpc     = 1 << 0;
        inline constexpr std::uint8_t depth    = 1 << 1;
        inline constexpr std::uint8_t greeks   = 1 << 2;
        inline constexpr std::uint8_t ohlc     = 1 << 3;
        inline constexpr std::uint8_t extended = 1 << 4;
    }

    struct InstrumentState
    {
        std::uint8_t fields {};               // which groups below hold real data
        std::uint8_t depth_levels {};         // valid entries in depth[]
        bool is_index {};
        std::uint64_t update_seq {};          // frame number of the last update
        std::int64_t feed_ts {};              // FeedResponse.currentTs of the last update

        Ltpc ltpc;
        Greeks greeks;
        Extended ext;
        std::array<Quote, max_depth> depth {};
        std::array<Ohlc, static_cast<std::size_t>(OhlcInterval::Count)> ohlc {};

        [[nodiscard]] bool has(std::uint8_t f) const noexcept { return (fields & f) == f; }
        [[nodiscard]] const Ohlc& candle(OhlcInterval i) const noexcept
        {
            return ohlc[static_cast<std::size_t>(i)];
        }
    };

    // ---------- the processor + state store ----------
    [[nodiscard]] const char* to_string(SegmentStatus status) noexcept;
    [[nodiscard]] const char* to_string(FeedPhase phase) noexcept;
    
    class UpstoxMarketData final
    {
    public:
        explicit UpstoxMarketData(std::size_t expected_instruments = 2048);

        // Feed side: the engine calls these. Everything is read inside the call;
        // nothing keeps a reference to `response`.
        void apply(const ::com::upstox::marketdatafeederv3udapi::rpc::proto::FeedResponse& response);
        void mark_desynced() noexcept;

        // A new connection began: everything held belongs to a dead one. Ids stay valid;
        // data returns with the next snapshot.
        void reset() noexcept;

        // Strategy side: all const.
        [[nodiscard]] FeedPhase phase() const noexcept { return _phase; }
        [[nodiscard]] bool ready() const noexcept { return _phase == FeedPhase::Live; }
        [[nodiscard]] std::uint64_t sequence() const noexcept { return _sequence; }

        [[nodiscard]] InstrumentId find(std::string_view key) const noexcept;
        [[nodiscard]] const InstrumentState& get(InstrumentId id) const { return _states[id]; }
        [[nodiscard]] const InstrumentState* try_get(std::string_view key) const noexcept;
        [[nodiscard]] std::string_view key(InstrumentId id) const { return _keys[id]; }
        [[nodiscard]] std::size_t size() const noexcept { return _states.size(); }

        // Instruments touched by the most recent apply().
        [[nodiscard]] std::span<const InstrumentId> last_changed() const noexcept { return _changed; }

        [[nodiscard]] SegmentStatus segment_status(std::string_view segment) const noexcept;
        template<typename F>
        void for_each_segment(F&& visit) const
        {
            for (const auto& [segment, status] : _segments)
                visit(segment, status);
        }

        [[nodiscard]] const StatusInfo* cas_status(std::string_view segment) const noexcept;
        [[nodiscard]] const StatusInfo* pre_open_status(std::string_view segment) const noexcept;
        [[nodiscard]] const StatusInfo* expiring_index_status(std::string_view key) const noexcept;

        // Counters worth printing at shutdown.
        struct Stats
        {
            std::uint64_t snapshots {};
            std::uint64_t live_updates {};
            std::uint64_t market_infos {};
            std::uint64_t live_dropped_not_ready {};
            std::uint64_t instruments_created_by_live {};
            std::uint64_t empty_feeds {};
            std::uint64_t unknown_frame_types {};
        };
        [[nodiscard]] const Stats& stats() const noexcept { return _stats; }

    private:
        struct KeyHash
        {
            using is_transparent = void;
            std::size_t operator()(std::string_view s) const noexcept
            {
                return std::hash<std::string_view> {}(s);
            }
        };

        template<class T>
        using KeyMap = std::unordered_map<std::string, T, KeyHash, std::equal_to<>>;

        void apply_market_info(const ::com::upstox::marketdatafeederv3udapi::rpc::proto::MarketInfo& info);
        void apply_feeds(const ::com::upstox::marketdatafeederv3udapi::rpc::proto::FeedResponse& response, bool snapshot);
        InstrumentId intern(const std::string& key, bool from_live);

        FeedPhase _phase { FeedPhase::AwaitingSnapshot };
        std::uint64_t _sequence {};

        std::vector<InstrumentState> _states;
        std::vector<std::string> _keys;
        KeyMap<InstrumentId> _index;
        std::vector<InstrumentId> _changed;

        KeyMap<SegmentStatus> _segments;
        KeyMap<StatusInfo> _cas;
        KeyMap<StatusInfo> _pre_open;
        KeyMap<StatusInfo> _expiring_index;

        Stats _stats;
    };
}