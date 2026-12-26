using L = CoreX.Gateway.Transport.OrderLayout;

namespace CoreX.Gateway.Orders;

/// <summary>
/// Connects the C# order world to the shared-memory rings: reads OrderCommands,
/// hands them to OrderService, collects adapter-driven broker updates and writes
/// the resulting OrderEvents. Everything that touches OrderService (and therefore
/// the event ring writer) runs on this one pump loop.
/// </summary>
internal sealed class OrderTransportService : BackgroundService
{
    private readonly SpscRingBuffer _commands;
    private readonly SpscRingBuffer _events;
    private readonly IBrokerOrderAdapter _adapter;
    private readonly OrderService _service;
    private readonly Channel<BrokerOrderUpdate> _brokerUpdates = Channel.CreateUnbounded<BrokerOrderUpdate>();

    public OrderTransportService(SpscRingBuffer commands, SpscRingBuffer events, IBrokerOrderAdapter adapter)
    {
        _commands = commands;
        _events = events;
        _adapter = adapter;
        _service = new OrderService(adapter, PublishEvent);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _events.NewEpoch();

        Task updatePump = PumpBrokerUpdatesAsync(stoppingToken);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                OrderCommand? command = null;

                bool consumed = _commands.TryConsume((payload, _) =>
                {
                    command = OrderWire.DecodeCommand(payload);
                });

                if (consumed)
                {
                    await _service.ProcessAsync(command!, stoppingToken);
                    continue;
                }

                if (_brokerUpdates.Reader.TryRead(out BrokerOrderUpdate? update) && update is not null)
                {
                    _service.ApplyBrokerUpdate(update);
                    continue;
                }

                await Task.Delay(1, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            _brokerUpdates.Writer.TryComplete();

            try
            {
                await updatePump;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
    }

    private async Task PumpBrokerUpdatesAsync(CancellationToken stoppingToken)
    {
        await foreach (BrokerOrderUpdate update in _adapter.StreamOrderUpdatesAsync(stoppingToken))
            await _brokerUpdates.Writer.WriteAsync(update, stoppingToken);
    }

    private void PublishEvent(OrderUpdate update)
    {
        // Execution reports are never dropped: wait for a free slot.
        Memory<byte> payload;

        while (!_events.TryReserve(out payload))
            Thread.SpinWait(64);

        OrderWire.EncodeEvent(update, payload.Span);
        _events.Publish(L.OrderEventOffsets.RecordSize);
    }
}