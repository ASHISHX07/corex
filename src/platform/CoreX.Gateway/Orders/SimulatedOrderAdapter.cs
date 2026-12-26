namespace CoreX.Gateway.Orders;

/// <summary>
/// No-network placeholder broker adapter: accepts every place/modify/cancel
/// immediately and invents a broker order id. Replace with the real broker
/// adapter later; OrderService and the transport do not need to change.
/// </summary>
internal sealed class SimulatedOrderAdapter : IBrokerOrderAdapter
{
    private long _nextBrokerOrderId;

    public Task<BrokerOrderAck> PlaceAsync(ulong clientOrderId, OrderRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string brokerOrderId = $"SIM-{Interlocked.Increment(ref _nextBrokerOrderId)}";
        return Task.FromResult(BrokerOrderAck.Ok(brokerOrderId));
    }

    public Task<BrokerOrderAck> ModifyAsync(string brokerOrderId, ModifyRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BrokerOrderAck.Ok(brokerOrderId));
    }

    public Task<BrokerOrderAck> CancelAsync(string brokerOrderId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BrokerOrderAck.Ok(brokerOrderId));
    }
}