#pragma once

#include <cstdint>
#include <memory>
#include <string>

namespace corex
{
    struct EngineImpl;
}

namespace corex::orders
{
    using ClientOrderId = std::uint64_t;
    using RequestId = std::uint64_t;

    enum class Side : std::uint8_t { Buy = 1, Sell = 2 };
    enum class OrderType : std::uint8_t { Market = 1, Limit = 2, StopLossLimit = 3, StopLossMarket = 4 };
    enum class Product : std::uint8_t { Delivery = 1, Intraday = 2 };
    enum class Validity : std::uint8_t { Day = 1, ImmediateOrCancel = 2 };

    enum class ModifyField : std::uint32_t
    {
        Price = 1,
        Quantity = 2,
        Trigger = 4,
    };

    enum class OrderEventKind : std::uint16_t
    {
        Accepted = 1,
        Rejected = 2,
        PartiallyFilled = 3,
        Filled = 4,
        Cancelled = 5,
        CancelRejected = 6,
        Modified = 7,
        ModifyRejected = 8,
        Expired = 9,
    };

    enum class OrderState : std::uint8_t
    {
        Pending = 1,          // local only: place() queued the command, no gateway event yet
        Open = 2,
        PartiallyFilled = 3,
        Filled = 4,
        Cancelled = 5,
        Rejected = 6,
        Expired = 7,
    };

    // One place() request is one leg. A multi-leg strategy submits one request
    // per leg and ties them together with group_id + leg_index.
    struct OrderRequest
    {
        std::string strategy_id;
        std::string group_id;         // optional, may be empty
        std::uint32_t leg_index {};
        std::string instrument_key;   // symbol, e.g. "NSE_FO|..."
        Side side {};
        OrderType type {};
        std::int32_t lots {};
        std::int32_t lot_size {};
        std::int64_t limit_price {};   // paise; required by Limit and StopLossLimit
        std::int64_t trigger_price {}; // paise; required by StopLossLimit and StopLossMarket
        Product product { Product::Intraday };
        Validity validity { Validity::Day };
    };

    struct ModifyRequest
    {
        std::uint32_t fields {};       // ModifyField bitmask; 0 is invalid
        std::int64_t limit_price {};
        std::int64_t trigger_price {};
        std::int32_t lots {};          // new total lots
    };

    // Full snapshot delivered to listeners. The gateway is the only writer of
    // order state; strategies treat this as read-only.
    struct OrderUpdate
    {
        ClientOrderId client_order_id {};
        RequestId request_id {};       // command that caused it; 0 = broker-initiated
        std::uint64_t sequence {};     // gateway event sequence, monotonic per session
        std::string strategy_id;
        std::string group_id;
        std::uint32_t leg_index {};
        OrderEventKind kind {};
        OrderState state {};
        std::string broker_order_id;
        std::int32_t filled_lots {};   // cumulative
        std::int32_t lots {};
        std::int32_t lot_size {};
        std::int64_t avg_fill_price {};  // paise
        std::int32_t last_fill_lots {};
        std::int64_t last_fill_price {}; // paise
        std::int64_t broker_timestamp {}; // ns since Unix epoch; 0 if unknown
        std::string reason;
    };

    enum class SubmitError : std::uint8_t
    {
        None = 0,
        InvalidRequest = 1,
        QueueFull = 2,
        UnknownOrder = 3,     // modify/cancel: not an order this session has open
    };

    struct SubmitResult
    {
        SubmitError error { SubmitError::None };
        ClientOrderId client_order_id {};

        [[nodiscard]] explicit operator bool() const noexcept
        {
            return error == SubmitError::None;
        }
    };

    class IOrderListener
    {
    public:
        virtual ~IOrderListener() = default;

        // Called synchronously on the engine thread, on every order event.
        // Do not keep references to the update; keep the callback short.
        virtual void on_order_update(const OrderUpdate& update) = 0;
    };

    // Strategy-facing order entry point. Copies plain values into a fixed
    // record and enqueues it; all broker/state work happens in the gateway.
    class OrderClient final
    {
    public:
        OrderClient(OrderClient&&) noexcept;
        OrderClient& operator=(OrderClient&&) noexcept;
        OrderClient(const OrderClient&) = delete;
        OrderClient& operator=(const OrderClient&) = delete;
        ~OrderClient();

        // Returns once the command is in the ring. A successful return only
        // means "queued": the broker result arrives later through
        // IOrderListener. On failure the returned client_order_id is 0.
        [[nodiscard]] SubmitResult place(const OrderRequest& request);

        // Targets an order placed earlier in this session. On success the
        // SubmitResult carries the targeted client_order_id.
        [[nodiscard]] SubmitResult modify(ClientOrderId client_order_id, const ModifyRequest& request);
        [[nodiscard]] SubmitResult cancel(ClientOrderId client_order_id);

    private:
        friend struct corex::EngineImpl;

        struct State;

        explicit OrderClient(std::unique_ptr<State> state) noexcept;

        void on_event(const OrderUpdate& update);

        std::unique_ptr<State> _state;
    };
}