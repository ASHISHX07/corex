#pragma once

#include "order-layout.hpp"
#include "transport-layout.hpp"

#include <cstddef>
#include <cstdint>
#include <type_traits>

// Fixed-size records written straight into ring slots. Their layout is the
// shared contract in shared/contracts/order.layout; every offset is asserted
// against the generated constants at compile time, so the two languages can
// never silently disagree about a field position.
namespace corex::transport
{
    inline constexpr std::size_t order_strategy_capacity = layout::OrderText::StrategyIdBytes;
    inline constexpr std::size_t order_group_capacity = layout::OrderText::GroupIdBytes;
    inline constexpr std::size_t order_instrument_capacity = layout::OrderText::InstrumentKeyBytes;
    inline constexpr std::size_t order_broker_id_capacity = layout::OrderText::BrokerOrderIdBytes;
    inline constexpr std::size_t order_reason_capacity = layout::OrderText::ReasonBytes;

    struct PlaceOrderWire final
    {
        std::int64_t limit_price;
        std::int64_t trigger_price;
        std::int32_t lots;
        std::int32_t lot_size;
        std::uint8_t side;
        std::uint8_t order_type;
        std::uint8_t product;
        std::uint8_t validity;
        std::uint32_t reserved;
        char instrument_key[order_instrument_capacity];
    };

    struct ModifyOrderWire final
    {
        std::int64_t limit_price;
        std::int64_t trigger_price;
        std::int32_t lots;
        std::uint32_t valid_fields;
        std::uint32_t reserved;
    };

    struct OrderCommandWire final
    {
        std::uint16_t version;
        std::uint16_t kind;
        std::uint32_t reserved;
        std::uint64_t client_order_id;
        std::uint64_t request_id;
        char strategy_id[order_strategy_capacity];
        char group_id[order_group_capacity];
        std::uint32_t leg_index;

        union Payload
        {
            PlaceOrderWire place;
            ModifyOrderWire modify;
            std::byte raw[layout::OrderCommandOffsets::RecordSize - layout::OrderCommandOffsets::Payload];
        } payload;
    };

    struct OrderEventWire final
    {
        std::uint16_t version;
        std::uint16_t kind;
        std::uint32_t reserved;
        std::uint64_t sequence;
        std::uint64_t client_order_id;
        std::uint64_t request_id;
        char strategy_id[order_strategy_capacity];
        char group_id[order_group_capacity];
        std::uint32_t leg_index;
        std::uint8_t state;
        // compiler padding: bytes 101..103
        std::int32_t filled_lots;
        std::int32_t lots;
        std::int32_t lot_size;
        // compiler padding: bytes 116..119
        std::int64_t avg_fill_price;
        std::int32_t last_fill_lots;
        // compiler padding: bytes 132..135
        std::int64_t last_fill_price;
        char broker_order_id[order_broker_id_capacity];
        char reason[order_reason_capacity];
        std::int64_t broker_timestamp;
    };

    static_assert(std::is_trivially_copyable_v<OrderCommandWire>);
    static_assert(std::is_trivially_copyable_v<OrderEventWire>);
    static_assert(std::is_standard_layout_v<OrderCommandWire>);
    static_assert(std::is_standard_layout_v<OrderEventWire>);

    static_assert(sizeof(OrderCommandWire) == layout::OrderCommandOffsets::RecordSize);
    static_assert(alignof(OrderCommandWire) == 8);
    static_assert(offsetof(OrderCommandWire, version) == layout::OrderCommandOffsets::Version);
    static_assert(offsetof(OrderCommandWire, kind) == layout::OrderCommandOffsets::Kind);
    static_assert(offsetof(OrderCommandWire, reserved) == layout::OrderCommandOffsets::Reserved);
    static_assert(offsetof(OrderCommandWire, client_order_id) == layout::OrderCommandOffsets::ClientOrderId);
    static_assert(offsetof(OrderCommandWire, request_id) == layout::OrderCommandOffsets::RequestId);
    static_assert(offsetof(OrderCommandWire, strategy_id) == layout::OrderCommandOffsets::StrategyId);
    static_assert(offsetof(OrderCommandWire, group_id) == layout::OrderCommandOffsets::GroupId);
    static_assert(offsetof(OrderCommandWire, leg_index) == layout::OrderCommandOffsets::LegIndex);
    static_assert(offsetof(OrderCommandWire, payload) == layout::OrderCommandOffsets::Payload);

    static_assert(sizeof(PlaceOrderWire) == layout::PlaceOrderOffsets::RecordSize);
    static_assert(offsetof(PlaceOrderWire, limit_price) == layout::PlaceOrderOffsets::LimitPrice);
    static_assert(offsetof(PlaceOrderWire, trigger_price) == layout::PlaceOrderOffsets::TriggerPrice);
    static_assert(offsetof(PlaceOrderWire, lots) == layout::PlaceOrderOffsets::Lots);
    static_assert(offsetof(PlaceOrderWire, lot_size) == layout::PlaceOrderOffsets::LotSize);
    static_assert(offsetof(PlaceOrderWire, side) == layout::PlaceOrderOffsets::Side);
    static_assert(offsetof(PlaceOrderWire, order_type) == layout::PlaceOrderOffsets::OrderType);
    static_assert(offsetof(PlaceOrderWire, product) == layout::PlaceOrderOffsets::Product);
    static_assert(offsetof(PlaceOrderWire, validity) == layout::PlaceOrderOffsets::Validity);
    static_assert(offsetof(PlaceOrderWire, reserved) == layout::PlaceOrderOffsets::Reserved);
    static_assert(offsetof(PlaceOrderWire, instrument_key) == layout::PlaceOrderOffsets::InstrumentKey);

    static_assert(sizeof(ModifyOrderWire) == layout::ModifyOrderOffsets::RecordSize);
    static_assert(offsetof(ModifyOrderWire, limit_price) == layout::ModifyOrderOffsets::LimitPrice);
    static_assert(offsetof(ModifyOrderWire, trigger_price) == layout::ModifyOrderOffsets::TriggerPrice);
    static_assert(offsetof(ModifyOrderWire, lots) == layout::ModifyOrderOffsets::Lots);
    static_assert(offsetof(ModifyOrderWire, valid_fields) == layout::ModifyOrderOffsets::ValidFields);
    static_assert(offsetof(ModifyOrderWire, reserved) == layout::ModifyOrderOffsets::Reserved);

    static_assert(sizeof(OrderEventWire) == layout::OrderEventOffsets::RecordSize);
    static_assert(alignof(OrderEventWire) == 8);
    static_assert(offsetof(OrderEventWire, version) == layout::OrderEventOffsets::Version);
    static_assert(offsetof(OrderEventWire, kind) == layout::OrderEventOffsets::Kind);
    static_assert(offsetof(OrderEventWire, reserved) == layout::OrderEventOffsets::Reserved);
    static_assert(offsetof(OrderEventWire, sequence) == layout::OrderEventOffsets::Sequence);
    static_assert(offsetof(OrderEventWire, client_order_id) == layout::OrderEventOffsets::ClientOrderId);
    static_assert(offsetof(OrderEventWire, request_id) == layout::OrderEventOffsets::RequestId);
    static_assert(offsetof(OrderEventWire, strategy_id) == layout::OrderEventOffsets::StrategyId);
    static_assert(offsetof(OrderEventWire, group_id) == layout::OrderEventOffsets::GroupId);
    static_assert(offsetof(OrderEventWire, leg_index) == layout::OrderEventOffsets::LegIndex);
    static_assert(offsetof(OrderEventWire, state) == layout::OrderEventOffsets::State);
    static_assert(offsetof(OrderEventWire, filled_lots) == layout::OrderEventOffsets::FilledLots);
    static_assert(offsetof(OrderEventWire, lots) == layout::OrderEventOffsets::Lots);
    static_assert(offsetof(OrderEventWire, lot_size) == layout::OrderEventOffsets::LotSize);
    static_assert(offsetof(OrderEventWire, avg_fill_price) == layout::OrderEventOffsets::AvgFillPrice);
    static_assert(offsetof(OrderEventWire, last_fill_lots) == layout::OrderEventOffsets::LastFillLots);
    static_assert(offsetof(OrderEventWire, last_fill_price) == layout::OrderEventOffsets::LastFillPrice);
    static_assert(offsetof(OrderEventWire, broker_order_id) == layout::OrderEventOffsets::BrokerOrderId);
    static_assert(offsetof(OrderEventWire, reason) == layout::OrderEventOffsets::Reason);
    static_assert(offsetof(OrderEventWire, broker_timestamp) == layout::OrderEventOffsets::BrokerTimestamp);

    static_assert(sizeof(OrderCommandWire) <= layout::OrderCommandOffsets::SlotSize);
    static_assert(sizeof(OrderEventWire) <= layout::OrderEventOffsets::SlotSize);
    static_assert(layout::OrderCommandOffsets::SlotSize % layout::Protocol::CacheLineSize == 0);
    static_assert(layout::OrderEventOffsets::SlotSize % layout::Protocol::CacheLineSize == 0);
}