#pragma once

#include "corex/market-data-consumer.hpp"
#include "corex/orders.hpp"

#include <memory>
#include <span>
#include <string>

namespace corex
{
    struct EngineImpl;

    // Owns the core-side transport. Constructing it attaches to the shared
    // regions published by the gateway; run() marks the core ready and pumps
    // market data and order events on the calling thread.
    class Engine final
    {
    public:
        explicit Engine(const std::string& directory_name);
        ~Engine();

        Engine(const Engine&) = delete;
        Engine& operator=(const Engine&) = delete;

        // Strategy-facing order entry point. The reference is valid for the
        // lifetime of the Engine. Strategies need it to construct themselves:
        //     corex::Engine engine { argv[1] };
        //     MyStrategy strategy { engine.orders() };
        [[nodiscard]] orders::OrderClient& orders() noexcept;

        // Runs until the gateway stops. Consumers and order listeners are
        // called synchronously on this thread; order events are drained on
        // every pass, even while market data is flowing.
        void run(std::span<upstox::IMarketDataConsumer* const> consumers = {},
                 std::span<orders::IOrderListener* const> order_listeners = {});

    private:
        std::unique_ptr<EngineImpl> _impl;
    };
}