using L = CoreX.Gateway.Transport.OrderLayout;

namespace CoreX.Gateway.Orders;

/// <summary>
/// Connects the C# order world to the shared-memory rings: reads OrderCommands,
/// hands them to OrderService and writes the resulting OrderEvents back.
/// One pump thread; the rings' single-reader / single-writer rule is preserved.
/// </summary>
internal sealed class OrderTransportService : BackgroundService
{
    private readonly SpscRingBuffer _commands;
    private readonly SpscRingBuffer _events;
    private readonly OrderService _service;

    public OrderTransportService(SpscRingBuffer commands, SpscRingBuffer events, IBrokerOrderAdapter adapter)
    {
        _commands = commands;
        _events = events;
        _service = new OrderService(adapter, PublishEvent);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _events.NewEpoch();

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

                await Task.Delay(1, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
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