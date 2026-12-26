#include "corex/engine.hpp"
#include "corex/latency-histogram.hpp"
#include "corex/orders.hpp"
#include "corex/upstox-feed.hpp"
#include "corex/upstox-market-data.hpp"
#include "memory-directory.hpp"
#include "order-client-internal.hpp"
#include "order-wire.hpp"
#include "spsc-ring-buffer.hpp"

#include <algorithm>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <deque>
#include <immintrin.h>
#include <iostream>
#include <memory>
#include <span>
#include <stdexcept>
#include <string>
#include <vector>

namespace corex
{
    using namespace transport;

    namespace
    {
        // Messages taken from one region per pass, so a busy region cannot starve the others.
        constexpr std::size_t kBatchPerChannel = 64;

        // Upper bound of order events handled per loop pass. Order events are
        // drained on every pass, so this only bounds one pass' work.
        constexpr std::size_t kOrderEventBatch = 64;

        std::uint64_t monotonic_ns() noexcept
        {
            using namespace std::chrono;
            return static_cast<std::uint64_t>(
                duration_cast<nanoseconds>(steady_clock::now().time_since_epoch()).count());
        }

        // Everything one Upstox market-data region needs: decode, state and diagnostics.
        // The strategy-facing part is market(); the rest is plumbing.
        class UpstoxFeed final
        {
        public:
            explicit UpstoxFeed(const RegionConfig& region, upstox::FeedId feed_id, std::span<upstox::IMarketDataConsumer* const> consumers)
                : _feed_id { feed_id },
                  _consumers { consumers },
                  _parser { arena_bytes(region) },
                  _market { std::max<std::size_t>(region.max_instruments, 32) * 2 }   // x2: the window moves during the day
            {
            }

            void consume(std::span<const std::byte> payload, const SlotView& slot)
            {
                ++_messages;
                _bytes += payload.size();

                if (slot.epoch() != _epoch)
                {
                    _epoch = slot.epoch();
                    ++_epoch_changes;
                    _market.reset();        // new connection: nothing held is trustworthy
                    notify(upstox::MarketDataEventKind::FeedStateChanged, {});
                }

                // Diagnostics only: the gateway writes 0 unless Transport:MarketData:StampReceiveTime
                // is on, and then we skip the clock read entirely.
                if (const auto received = slot.receive_ns(); received != 0)
                {
                    const auto delta = static_cast<std::int64_t>(monotonic_ns() - received);

                    if (delta >= 0)
                        _transit.record(static_cast<std::uint64_t>(delta));
                    else
                        ++_clock_skew;      // the two processes disagree about the clock
                }

                const auto* response = _parser.parse(payload);

                if (!response)
                {
                    const auto previous_phase = _market.phase();
                    _market.mark_desynced();

                    if (previous_phase != upstox::FeedPhase::Desynced)
                        notify(upstox::MarketDataEventKind::FeedStateChanged, {});

                    return;
                }

                _market.apply(*response);

                switch (response->type())
                {
                case upstox::pb::initial_feed:
                    notify(
                        upstox::MarketDataEventKind::Snapshot,
                        _market.last_changed());
                    break;

                case upstox::pb::live_feed:
                    if (!_market.last_changed().empty())
                        notify(
                            upstox::MarketDataEventKind::LiveUpdate,
                            _market.last_changed());
                    break;

                case upstox::pb::market_info:
                    notify(
                        upstox::MarketDataEventKind::MarketInfo,
                        _market.last_changed());
                    break;

                default:
                    break;
                }
            }

            void report(const std::string& name) const
            {
                std::cout
                    << "[CORE] - " << name << ":\n\t" << _messages << " messages, "
                    << "epochs seen " << _epoch_changes << "\n\t"
                    << "[CORE] - " << name << ": decoded " << _parser.decoded() << ", invalid " << _parser.invalid() << '\n';

                if (_transit.count() != 0 || _clock_skew != 0)
                    std::cout
                        << "[CORE] - " << name << ": receive -> consume p50<=" << _transit.percentile(.5)
                        << "ns p99<=" << _transit.percentile(.99) << "ns max " << _transit.max()
                        << "ns, clock-skewed frames " << _clock_skew << '\n';
            }

        private:
            void notify(upstox::MarketDataEventKind kind, std::span<const upstox::InstrumentId> changed)
            {
                if (_consumers.empty())
                    return;

                const upstox::MarketDataEvent event {_feed_id, kind, _market, changed};

                for (auto* consumer : _consumers)
                    if (consumer)
                        consumer->on_market_data(event);
            }
            
            // Measured: a decoded frame takes ~2.9x its wire size in the arena.
            static std::size_t arena_bytes(const RegionConfig& region)
            {
                // The first snapshot needed 8,128 B beyond the four-times payload estimate.
                constexpr std::size_t arena_headroom = 16u << 10;
                return std::max<std::size_t>(
                    1u << 20,
                    std::size_t { region.max_payload_bytes } * 4) + arena_headroom;
            }

            upstox::FeedId _feed_id;
            std::span<upstox::IMarketDataConsumer* const> _consumers;
            upstox::FeedParser _parser;
            upstox::UpstoxMarketData _market;

            std::uint64_t _messages {};
            std::uint64_t _bytes {};
            std::uint32_t _epoch {};
            std::uint64_t _epoch_changes {};
            std::uint64_t _clock_skew {};
            LatencyHistogram _transit;      // gateway receive -> core consume
        };

        // One shared-memory region: its ring and whatever consumes its messages.
        // Not movable (it owns the mapping), so channels live in a std::deque.
        struct Channel
        {
            explicit Channel(const RegionConfig& region, upstox::FeedId feed_id, std::span<upstox::IMarketDataConsumer* const> consumers)
                : config { region },
                shared { region.name, region.capacity },
                ring { shared, config, RingRole::Consumer },
                feed { config, feed_id, consumers }
            {
                if (config.kind != layout::RegionKind::UpstoxMarketDataV3)
                    throw std::runtime_error("Region \"" + config.name + "\" has unsupported kind " + std::to_string(config.kind) + ".");
            }

            // Consumes up to `budget` messages. Returns true if it consumed any.
            bool poll(std::size_t budget)
            {
                std::size_t taken = 0;

                auto handle = [this](std::span<const std::byte> payload, const SlotView& slot)
                {
                    feed.consume(payload, slot);
                };

                while (taken < budget && ring.try_consume(handle))
                    ++taken;

                return taken != 0;
            }

            RegionConfig config;
            SharedMemory shared;
            SpscRingBuffer ring;
            UpstoxFeed feed;
        };
    }

    struct EngineImpl final
    {
        explicit EngineImpl(const std::string& directory_name)
            : _directory { directory_name }
        {
            for (std::size_t i = 0; i < _directory.regions.size(); ++i)
            {
                const auto& region = _directory.regions[i];

                switch (region.kind)
                {
                case layout::RegionKind::UpstoxMarketDataV3:
                    _market_regions.push_back(i);
                    break;

                case layout::RegionKind::OrderCommands:
                    if (_commands)
                        throw std::runtime_error("[CORE] - Duplicate order-command region.");

                    _commands = std::make_unique<OrderChannel>(region, RingRole::Producer);
                    break;

                case layout::RegionKind::OrderEvents:
                    if (_events)
                        throw std::runtime_error("[CORE] - Duplicate order-event region.");

                    _events = std::make_unique<OrderChannel>(region, RingRole::Consumer);
                    break;

                default:
                    throw std::runtime_error("[CORE] - Region \"" + region.name + "\" has unsupported kind " + std::to_string(region.kind) + ".");
                }
            }

            if (!_commands || !_events)
                throw std::runtime_error("[CORE] - The session has no order regions.");

            // `new` (not make_unique) so the private OrderClient constructor is
            // called from this friend context.
            _orders.reset(new orders::OrderClient(
                std::make_unique<orders::OrderClient::State>(_commands->ring)));
        }

        void run(std::span<upstox::IMarketDataConsumer* const> consumers,
                 std::span<orders::IOrderListener* const> listeners)
        {
            std::deque<Channel> channels;

            for (const auto index : _market_regions)
            {
                const auto& region = _directory.regions[index];
                channels.emplace_back(region, index, consumers);
            }

            _directory.mark_ready();

            for (const auto& channel : channels)
                std::cout << "[CORE] Attached to " << channel.config.name
                          << " (kind " << channel.config.kind
                          << ", up to " << channel.config.max_instruments << " instruments)" << std::endl;

            for (;;)
            {
                bool progressed = false;

                for (auto& channel : channels)
                    progressed |= channel.poll(kBatchPerChannel);

                // Order events are drained on every pass, even while market
                // data keeps the loop busy, so they are never starved.
                for (std::size_t i = 0; i < kOrderEventBatch && poll_order_event(listeners); ++i)
                    progressed = true;

                if (progressed)
                    continue;

                if (!_directory.gateway_ready())
                    break;

                _mm_pause();
            }

            // The gateway has stopped; take whatever it published last.
            for (auto& channel : channels)
                while (channel.poll(kBatchPerChannel)) {}

            while (poll_order_event(listeners)) {}

            for (const auto& channel : channels)
                channel.feed.report(channel.config.name);
        }

        orders::OrderClient& orders() noexcept
        {
            return *_orders;
        }

    private:
        // Mapping + ring for one order region. Not movable, so held via unique_ptr.
        struct OrderChannel final
        {
            explicit OrderChannel(const RegionConfig& region, RingRole role)
                : config { region },
                  shared { region.name, region.capacity },
                  ring { shared, config, role }
            {
            }

            RegionConfig config;
            SharedMemory shared;
            SpscRingBuffer ring;
        };

        bool poll_order_event(std::span<orders::IOrderListener* const> listeners)
        {
            return _events->ring.try_consume(
                [this, listeners](std::span<const std::byte> payload, const SlotView&)
                {
                    if (payload.size() != sizeof(OrderEventWire))
                        throw std::runtime_error("[CORE] - Order event payload size does not match the contract.");

                    OrderEventWire wire {};
                    std::memcpy(&wire, payload.data(), sizeof(wire));

                    if (wire.version != static_cast<std::uint16_t>(layout::OrderContract::EventVersion))
                        throw std::runtime_error("[CORE] - Unsupported order event version.");

                    const auto update = orders::decode_order_event(wire);

                    _orders->on_event(update);

                    for (auto* listener : listeners)
                        if (listener)
                            listener->on_order_update(update);
                });
        }

        MemoryDirectory _directory;
        std::vector<std::size_t> _market_regions;
        std::unique_ptr<OrderChannel> _commands;
        std::unique_ptr<OrderChannel> _events;
        std::unique_ptr<orders::OrderClient> _orders;
    };

    Engine::Engine(const std::string& directory_name)
        : _impl { std::make_unique<EngineImpl>(directory_name) }
    {
    }

    Engine::~Engine() = default;

    orders::OrderClient& Engine::orders() noexcept
    {
        return _impl->orders();
    }

    void Engine::run(std::span<upstox::IMarketDataConsumer* const> consumers,
                     std::span<orders::IOrderListener* const> order_listeners)
    {
        _impl->run(consumers, order_listeners);
    }
}