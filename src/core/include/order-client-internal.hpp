#pragma once

#include "corex/orders.hpp"
#include "order-wire.hpp"
#include "spsc-ring-buffer.hpp"

#include <cstdint>
#include <string>
#include <unordered_map>

// Engine <-> OrderClient plumbing. Not part of the strategy-facing API.
namespace corex::orders
{
    struct OrderClient::State
    {
        explicit State(transport::SpscRingBuffer& command_ring) noexcept
        : commands { &command_ring }
        {            
        }

        transport::SpscRingBuffer* commands {};

        ClientOrderId next_order_id { 1 };
        RequestId next_request_id { 1 };

        // What a modify/cancel needs from the original place: the strategy and
        // leg identity that the gateway echoes back. Erased once terminal.
        struct Meta
        {
            std::string strategy_id;
            std::string group_id;
            std::uint32_t leg_index {};
        };

        std::unordered_map<ClientOrderId, Meta> live_orders;
    };

    // Gateway OrderEventWire -> strategy-facing OrderUpdate.
    [[nodiscard]] OrderUpdate decode_order_event(const transport::OrderEventWire& wire);
}