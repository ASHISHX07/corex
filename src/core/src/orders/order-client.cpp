#include "corex/orders.hpp"
#include "order-client-internal.hpp"

#include <algorithm>
#include <cstdint>
#include <cstring>
#include <span>
#include <stdexcept>
#include <string>
#include <utility>

namespace corex::orders
{
    using transport::OrderCommandWire;
    using transport::OrderEventWire;

    static_assert(static_cast<int>(Side::Buy) == transport::layout::OrderSide::Buy);
    static_assert(static_cast<int>(Side::Sell) == transport::layout::OrderSide::Sell);

    static_assert(static_cast<int>(OrderType::Market) == transport::layout::OrderType::Market);
    static_assert(static_cast<int>(OrderType::Limit) == transport::layout::OrderType::Limit);
    static_assert(static_cast<int>(OrderType::StopLossLimit) == transport::layout::OrderType::StopLossLimit);
    static_assert(static_cast<int>(OrderType::StopLossMarket) == transport::layout::OrderType::StopLossMarket);

    static_assert(static_cast<int>(Product::Delivery) == transport::layout::OrderProduct::Delivery);
    static_assert(static_cast<int>(Product::Intraday) == transport::layout::OrderProduct::Intraday);

    static_assert(static_cast<int>(Validity::Day) == transport::layout::OrderValidity::Day);
    static_assert(static_cast<int>(Validity::ImmediateOrCancel) == transport::layout::OrderValidity::ImmediateOrCancel);

    static_assert(static_cast<int>(ModifyField::Price) == transport::layout::ModifyField::Price);
    static_assert(static_cast<int>(ModifyField::Quantity) == transport::layout::ModifyField::Quantity);
    static_assert(static_cast<int>(ModifyField::Trigger) == transport::layout::ModifyField::Trigger);

    static_assert(static_cast<int>(OrderEventKind::Accepted) == transport::layout::OrderEventKind::Accepted);
    static_assert(static_cast<int>(OrderEventKind::Rejected) == transport::layout::OrderEventKind::Rejected);
    static_assert(static_cast<int>(OrderEventKind::PartiallyFilled) == transport::layout::OrderEventKind::PartiallyFilled);
    static_assert(static_cast<int>(OrderEventKind::Filled) == transport::layout::OrderEventKind::Filled);
    static_assert(static_cast<int>(OrderEventKind::Cancelled) == transport::layout::OrderEventKind::Cancelled);
    static_assert(static_cast<int>(OrderEventKind::CancelRejected) == transport::layout::OrderEventKind::CancelRejected);
    static_assert(static_cast<int>(OrderEventKind::Modified) == transport::layout::OrderEventKind::Modified);
    static_assert(static_cast<int>(OrderEventKind::ModifyRejected) == transport::layout::OrderEventKind::ModifyRejected);
    static_assert(static_cast<int>(OrderEventKind::Expired) == transport::layout::OrderEventKind::Expired);

    static_assert(static_cast<int>(OrderState::Pending) == transport::layout::OrderState::Pending);
    static_assert(static_cast<int>(OrderState::Open) == transport::layout::OrderState::Open);
    static_assert(static_cast<int>(OrderState::PartiallyFilled) == transport::layout::OrderState::PartiallyFilled);
    static_assert(static_cast<int>(OrderState::Filled) == transport::layout::OrderState::Filled);
    static_assert(static_cast<int>(OrderState::Cancelled) == transport::layout::OrderState::Cancelled);
    static_assert(static_cast<int>(OrderState::Rejected) == transport::layout::OrderState::Rejected);
    static_assert(static_cast<int>(OrderState::Expired) == transport::layout::OrderState::Expired);

    namespace
    {
        constexpr std::uint32_t command_epoch = 1;

        template<std::size_t N>
        [[nodiscard]] bool text_fits(const std::string& value) noexcept
        {
            return value.size() < N;
        }

        template<std::size_t N>
        void write_text(char (&destination)[N], const std::string& value) noexcept
        {
            std::memcpy(destination, value.data(), value.size());
            destination[value.size()] = '\0';
        }

        template<std::size_t N>
        [[nodiscard]] std::string read_text(const char (&source)[N])
        {
            const auto* end = std::find(source, source + N, '\0');
            return std::string { source, end };
        }

        [[nodiscard]] bool valid_side(Side side) noexcept
        {
            return side == Side::Buy || side == Side::Sell;
        }

        [[nodiscard]] bool valid_order_type(OrderType type) noexcept
        {
            switch (type)
            {
            case OrderType::Market:
            case OrderType::Limit:
            case OrderType::StopLossLimit:
            case OrderType::StopLossMarket:
                return true;

            default:
                return false;
            }
        }

        [[nodiscard]] bool valid_product(Product product) noexcept
        {
            return product == Product::Delivery || product == Product::Intraday;
        }

        [[nodiscard]] bool valid_validity(Validity validity) noexcept
        {
            return validity == Validity::Day || validity == Validity::ImmediateOrCancel;
        }

        [[nodiscard]] SubmitError submit_command(transport::SpscRingBuffer& commands, const OrderCommandWire& wire)
        {
            std::span<std::byte> payload;

            if (!commands.try_reserve(payload))
                return SubmitError::QueueFull;

            if (payload.size() != sizeof(OrderCommandWire))
            {
                commands.cancel_reservation();
                throw std::logic_error("[CORE] - Order command slot size does not match the contract.");
            }

            std::memcpy(payload.data(), &wire, sizeof(wire));

            commands.publish(static_cast<std::uint32_t>(sizeof(wire)), command_epoch, 0);
            return SubmitError::None;
        }
    }

    OrderClient::OrderClient(std::unique_ptr<State> state) noexcept
        : _state { std::move(state) }
    {
    }

    OrderClient::OrderClient(OrderClient&&) noexcept = default;
    OrderClient& OrderClient::operator=(OrderClient&&) noexcept = default;
    OrderClient::~OrderClient() = default;

    SubmitResult OrderClient::place(const OrderRequest& request)
    {
        if (!_state || !_state->commands)
            return { SubmitError::InvalidRequest, 0 };

        if (!valid_side(request.side) || !valid_order_type(request.type) ||
            !valid_product(request.product) || !valid_validity(request.validity))
            return { SubmitError::InvalidRequest, 0 };

        if (request.strategy_id.empty() || !text_fits<transport::order_strategy_capacity>(request.strategy_id) ||
            !text_fits<transport::order_group_capacity>(request.group_id) ||
            request.instrument_key.empty() || !text_fits<transport::order_instrument_capacity>(request.instrument_key))
            return { SubmitError::InvalidRequest, 0 };

        if (request.lots <= 0 || request.lot_size <= 0)
            return { SubmitError::InvalidRequest, 0 };

        const bool has_limit = request.type == OrderType::Limit || request.type == OrderType::StopLossLimit;
        const bool has_trigger = request.type == OrderType::StopLossLimit || request.type == OrderType::StopLossMarket;

        if (has_limit && request.limit_price <= 0)
            return { SubmitError::InvalidRequest, 0 };

        if (has_trigger && request.trigger_price <= 0)
            return { SubmitError::InvalidRequest, 0 };

        // Zero the whole record first so padding and unused payload bytes are
        // zero, as the contract requires.
        OrderCommandWire wire;
        std::memset(&wire, 0, sizeof(wire));

        const auto client_order_id = _state->next_order_id;
        const auto request_id = _state->next_request_id;

        wire.version = static_cast<std::uint16_t>(transport::layout::OrderContract::CommandVersion);
        wire.kind = static_cast<std::uint16_t>(transport::layout::OrderCommandKind::Place);
        wire.client_order_id = client_order_id;
        wire.request_id = request_id;
        write_text(wire.strategy_id, request.strategy_id);
        write_text(wire.group_id, request.group_id);
        wire.leg_index = request.leg_index;

        auto& place = wire.payload.place;
        place.limit_price = has_limit ? request.limit_price : 0;
        place.trigger_price = has_trigger ? request.trigger_price : 0;
        place.lots = request.lots;
        place.lot_size = request.lot_size;
        place.side = static_cast<std::uint8_t>(request.side);
        place.order_type = static_cast<std::uint8_t>(request.type);
        place.product = static_cast<std::uint8_t>(request.product);
        place.validity = static_cast<std::uint8_t>(request.validity);
        write_text(place.instrument_key, request.instrument_key);

        const auto error = submit_command(*_state->commands, wire);

        if (error != SubmitError::None)
            return { error, 0 };

        ++_state->next_order_id;
        ++_state->next_request_id;

        _state->live_orders.emplace(client_order_id, State::Meta {
            request.strategy_id, request.group_id, request.leg_index
        });

        return { SubmitError::None, client_order_id };
    }

    SubmitResult OrderClient::modify(ClientOrderId client_order_id, const ModifyRequest& request)
    {
        if (!_state || !_state->commands)
            return { SubmitError::InvalidRequest, client_order_id };

        const auto it = _state->live_orders.find(client_order_id);

        if (it == _state->live_orders.end())
            return { SubmitError::UnknownOrder, client_order_id };

        constexpr std::uint32_t price_field = static_cast<std::uint32_t>(transport::layout::ModifyField::Price);
        constexpr std::uint32_t quantity_field = static_cast<std::uint32_t>(transport::layout::ModifyField::Quantity);
        constexpr std::uint32_t trigger_field = static_cast<std::uint32_t>(transport::layout::ModifyField::Trigger);
        constexpr std::uint32_t allowed = price_field | quantity_field | trigger_field;

        if (request.fields == 0 || (request.fields & ~allowed) != 0)
            return { SubmitError::InvalidRequest, client_order_id };

        if ((request.fields & price_field) != 0 && request.limit_price <= 0)
            return { SubmitError::InvalidRequest, client_order_id };

        if ((request.fields & quantity_field) != 0 && request.lots <= 0)
            return { SubmitError::InvalidRequest, client_order_id };

        if ((request.fields & trigger_field) != 0 && request.trigger_price <= 0)
            return { SubmitError::InvalidRequest, client_order_id };

        OrderCommandWire wire;
        std::memset(&wire, 0, sizeof(wire));

        wire.version = static_cast<std::uint16_t>(transport::layout::OrderContract::CommandVersion);
        wire.kind = static_cast<std::uint16_t>(transport::layout::OrderCommandKind::Modify);
        wire.client_order_id = client_order_id;
        wire.request_id = _state->next_request_id;
        write_text(wire.strategy_id, it->second.strategy_id);
        write_text(wire.group_id, it->second.group_id);
        wire.leg_index = it->second.leg_index;

        auto& modify = wire.payload.modify;
        modify.valid_fields = request.fields;
        modify.limit_price = (request.fields & price_field) != 0 ? request.limit_price : 0;
        modify.trigger_price = (request.fields & trigger_field) != 0 ? request.trigger_price : 0;
        modify.lots = (request.fields & quantity_field) != 0 ? request.lots : 0;

        const auto error = submit_command(*_state->commands, wire);

        if (error != SubmitError::None)
            return { error, client_order_id };

        ++_state->next_request_id;
        return { SubmitError::None, client_order_id };
    }

    SubmitResult OrderClient::cancel(ClientOrderId client_order_id)
    {
        if (!_state || !_state->commands)
            return { SubmitError::InvalidRequest, client_order_id };

        const auto it = _state->live_orders.find(client_order_id);

        if (it == _state->live_orders.end())
            return { SubmitError::UnknownOrder, client_order_id };

        // Cancel has no payload; the whole record is zero apart from the header
        // fields and the target ClientOrderId/RequestId.
        OrderCommandWire wire;
        std::memset(&wire, 0, sizeof(wire));

        wire.version = static_cast<std::uint16_t>(transport::layout::OrderContract::CommandVersion);
        wire.kind = static_cast<std::uint16_t>(transport::layout::OrderCommandKind::Cancel);
        wire.client_order_id = client_order_id;
        wire.request_id = _state->next_request_id;
        write_text(wire.strategy_id, it->second.strategy_id);
        write_text(wire.group_id, it->second.group_id);
        wire.leg_index = it->second.leg_index;

        const auto error = submit_command(*_state->commands, wire);

        if (error != SubmitError::None)
            return { error, client_order_id };

        ++_state->next_request_id;
        return { SubmitError::None, client_order_id };
    }

    void OrderClient::on_event(const OrderUpdate& update)
    {
        if (!_state)
            return;

        switch (update.kind)
        {
        case OrderEventKind::Filled:
        case OrderEventKind::Cancelled:
        case OrderEventKind::Rejected:
        case OrderEventKind::Expired:
            _state->live_orders.erase(update.client_order_id);
            break;

        default:
            break;
        }
    }

    OrderUpdate decode_order_event(const OrderEventWire& wire)
    {
        OrderUpdate update;

        update.client_order_id = wire.client_order_id;
        update.request_id = wire.request_id;
        update.sequence = wire.sequence;
        update.strategy_id = read_text(wire.strategy_id);
        update.group_id = read_text(wire.group_id);
        update.leg_index = wire.leg_index;
        update.kind = static_cast<OrderEventKind>(wire.kind);
        update.state = static_cast<OrderState>(wire.state);
        update.broker_order_id = read_text(wire.broker_order_id);
        update.filled_lots = wire.filled_lots;
        update.lots = wire.lots;
        update.lot_size = wire.lot_size;
        update.avg_fill_price = wire.avg_fill_price;
        update.last_fill_lots = wire.last_fill_lots;
        update.last_fill_price = wire.last_fill_price;
        update.broker_timestamp = wire.broker_timestamp;
        update.reason = read_text(wire.reason);

        return update;
    }
}