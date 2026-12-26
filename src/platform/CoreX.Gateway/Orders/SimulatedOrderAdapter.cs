using System.Threading.Channels;

namespace CoreX.Gateway.Orders;

/// <summary>
/// No-network placeholder broker adapter for exercising the order path.
/// Place is accepted immediately; a short time later it reports the order
/// Filled at its limit price (or 100 paise for a market order). Modify and
/// Cancel just acknowledge. Replace with a real IBrokerOrderAdapter later.
/// </summary>
internal sealed class SimulatedOrderAdapter : IBrokerOrderAdapter
{
    private readonly Channel<BrokerOrderUpdate> _updates = Channel.CreateUnbounded<BrokerOrderUpdate>();
    private readonly Dictionary<string, SimulatedOrder> _orders = new();
    private readonly object _lock = new();
    private long _nextBrokerOrderId;

    public Task<BrokerOrderAck> PlaceAsync(ulong clientOrderId, OrderRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string brokerOrderId = $"SIM-{Interlocked.Increment(ref _nextBrokerOrderId)}";

        lock (_lock)
        {
            _orders[brokerOrderId] = new SimulatedOrder { Lots = request.Lots, Price = request.LimitPrice };
        }

        _ = FillLaterAsync(brokerOrderId);

        return Task.FromResult(BrokerOrderAck.Ok(brokerOrderId));
    }

    public Task<BrokerOrderAck> ModifyAsync(string brokerOrderId, ModifyRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (_orders.TryGetValue(brokerOrderId, out var order))
            {
                if (request.Fields.HasFlag(ModifyFields.Quantity))
                    order.Lots = request.Lots;

                if (request.Fields.HasFlag(ModifyFields.Price))
                    order.Price = request.LimitPrice;
            }
        }

        return Task.FromResult(BrokerOrderAck.Ok(brokerOrderId));
    }

    public Task<BrokerOrderAck> CancelAsync(string brokerOrderId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (_orders.TryGetValue(brokerOrderId, out var order))
                order.Cancelled = true;
        }

        return Task.FromResult(BrokerOrderAck.Ok(brokerOrderId));
    }

    public async IAsyncEnumerable<BrokerOrderUpdate> StreamOrderUpdatesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var update in _updates.Reader.ReadAllAsync(cancellationToken))
            yield return update;
    }

    private async Task FillLaterAsync(string brokerOrderId)
    {
        await Task.Delay(300);

        lock (_lock)
        {
            if (!_orders.TryGetValue(brokerOrderId, out var order) || order.Cancelled)
                return;

            long price = order.Price > 0 ? order.Price : 100;

            _updates.Writer.TryWrite(new BrokerOrderUpdate
            {
                BrokerOrderId = brokerOrderId,
                Kind = OrderEventKind.Filled,
                FilledLots = order.Lots,
                LastFillLots = order.Lots,
                AvgFillPrice = price,
                LastFillPrice = price,
                BrokerTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000,
            });
        }
    }

    private sealed class SimulatedOrder
    {
        public int Lots { get; set; }
        public long Price { get; set; }
        public bool Cancelled { get; set; }
    }
}