using L = CoreX.Gateway.Transport.OrderLayout;

namespace CoreX.Gateway.Orders;

/// <summary>
/// Transport-free order state machine. Accepts decoded commands, talks to a
/// broker adapter and publishes full OrderUpdate snapshots through a callback.
/// Not thread-safe: the order transport pump owns it.
/// </summary>
internal sealed class OrderService
{
    private readonly IBrokerOrderAdapter _adapter;
    private readonly Action<OrderUpdate> _publish;
    private readonly Dictionary<ulong, TrackedOrder> _orders = new();
    private readonly Dictionary<string, TrackedOrder> _brokerOrders = new();
    private ulong _sequence;

    public OrderService(IBrokerOrderAdapter adapter, Action<OrderUpdate> publish)
    {
        _adapter = adapter;
        _publish = publish;
    }

    public async ValueTask ProcessAsync(OrderCommand command, CancellationToken cancellationToken = default)
    {
        switch (command.Kind)
        {
            case OrderCommandKind.Place:
                await PlaceAsync(command, cancellationToken);
                break;

            case OrderCommandKind.Modify:
                await ModifyAsync(command, cancellationToken);
                break;

            case OrderCommandKind.Cancel:
                await CancelAsync(command, cancellationToken);
                break;

            default:
                throw new InvalidDataException($"[PLATFORM] - Unknown order command kind {command.Kind}.");
        }
    }

    private async ValueTask PlaceAsync(OrderCommand command, CancellationToken cancellationToken)
    {
        var request = command.Place
            ?? throw new InvalidDataException("[PLATFORM] - Place command has no request payload.");

        string? error = Validate(request);

        if (error is null && command.ClientOrderId == 0)
            error = "ClientOrderId must be non-zero.";

        if (error is null && _orders.ContainsKey(command.ClientOrderId))
            error = "Duplicate ClientOrderId.";

        if (error is not null)
        {
            RejectPlace(command, request, error);
            return;
        }

        BrokerOrderAck ack;

        try
        {
            ack = await _adapter.PlaceAsync(command.ClientOrderId, request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            RejectPlace(command, request, $"Broker adapter failure: {exception.Message}");
            return;
        }

        if (!ack.Accepted)
        {
            RejectPlace(command, request, ack.Reason ?? "Broker rejected the order.");
            return;
        }

        if (string.IsNullOrEmpty(ack.BrokerOrderId))
        {
            RejectPlace(command, request, "Broker accepted the order without an order id.");
            return;
        }

        if (_brokerOrders.ContainsKey(ack.BrokerOrderId))
        {
            RejectPlace(command, request, "Broker returned a duplicate order id.");
            return;
        }

        var order = new TrackedOrder
        {
            ClientOrderId = command.ClientOrderId,
            Request = request,
            BrokerOrderId = ack.BrokerOrderId,
            State = OrderState.Open,
        };

        _orders.Add(command.ClientOrderId, order);
        _brokerOrders.Add(ack.BrokerOrderId, order);
        Publish(order, command.RequestId, OrderEventKind.Accepted);
    }

    private async ValueTask ModifyAsync(OrderCommand command, CancellationToken cancellationToken)
    {
        if (!_orders.TryGetValue(command.ClientOrderId, out var order))
        {
            RejectCommand(command, OrderEventKind.ModifyRejected, "Unknown ClientOrderId.");
            return;
        }

        var request = command.Modify
            ?? throw new InvalidDataException("[PLATFORM] - Modify command has no request payload.");

        if (order.State is not (OrderState.Open or OrderState.PartiallyFilled))
        {
            RejectCommand(command, OrderEventKind.ModifyRejected, "Order is not open.", order);
            return;
        }

        var error = ValidateModify(request);

        if (error is not null)
        {
            RejectCommand(command, OrderEventKind.ModifyRejected, error, order);
            return;
        }

        BrokerOrderAck ack;

        try
        {
            ack = await _adapter.ModifyAsync(order.BrokerOrderId, request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            RejectCommand(command, OrderEventKind.ModifyRejected, $"Broker adapter failure: {exception.Message}", order);
            return;
        }

        if (!ack.Accepted)
        {
            RejectCommand(command, OrderEventKind.ModifyRejected, ack.Reason ?? "Broker rejected the modify.", order);
            return;
        }

        if (request.Fields.HasFlag(ModifyFields.Price))
            order.Request = order.Request with { LimitPrice = request.LimitPrice };

        if (request.Fields.HasFlag(ModifyFields.Quantity))
            order.Request = order.Request with { Lots = request.Lots };

        if (request.Fields.HasFlag(ModifyFields.Trigger))
            order.Request = order.Request with { TriggerPrice = request.TriggerPrice };

        Publish(order, command.RequestId, OrderEventKind.Modified);
    }

    private async ValueTask CancelAsync(OrderCommand command, CancellationToken cancellationToken)
    {
        if (!_orders.TryGetValue(command.ClientOrderId, out var order))
        {
            RejectCommand(command, OrderEventKind.CancelRejected, "Unknown ClientOrderId.");
            return;
        }

        if (order.State is not (OrderState.Open or OrderState.PartiallyFilled))
        {
            RejectCommand(command, OrderEventKind.CancelRejected, "Order is not open.", order);
            return;
        }

        BrokerOrderAck ack;

        try
        {
            ack = await _adapter.CancelAsync(order.BrokerOrderId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            RejectCommand(command, OrderEventKind.CancelRejected, $"Broker adapter failure: {exception.Message}", order);
            return;
        }

        if (!ack.Accepted)
        {
            RejectCommand(command, OrderEventKind.CancelRejected, ack.Reason ?? "Broker rejected the cancel.", order);
            return;
        }

        order.State = OrderState.Cancelled;
        Publish(order, command.RequestId, OrderEventKind.Cancelled);
    }

    /// <summary>
    /// Applies an asynchronous broker update (fill / cancel / expire / reject
    /// after acceptance). Called only by the single order pump. RequestId is 0
    /// because no client command triggered it. Unknown or terminal orders are ignored.
    /// </summary>
    public void ApplyBrokerUpdate(BrokerOrderUpdate update)
    {
        if (!_brokerOrders.TryGetValue(update.BrokerOrderId, out var order))
            return;

        if (order.State is OrderState.Filled or OrderState.Cancelled or OrderState.Rejected or OrderState.Expired)
            return;

        switch (update.Kind)
        {
            case OrderEventKind.PartiallyFilled:
                order.FilledLots = update.FilledLots;
                order.AvgFillPrice = update.AvgFillPrice;
                order.State = OrderState.PartiallyFilled;
                break;

            case OrderEventKind.Filled:
                order.FilledLots = update.FilledLots;
                order.AvgFillPrice = update.AvgFillPrice;
                order.State = OrderState.Filled;
                break;

            case OrderEventKind.Cancelled:
                order.FilledLots = update.FilledLots;
                order.AvgFillPrice = update.AvgFillPrice;
                order.State = OrderState.Cancelled;
                break;

            case OrderEventKind.Rejected:
                order.State = OrderState.Rejected;
                break;

            case OrderEventKind.Expired:
                order.State = OrderState.Expired;
                break;

            default:
                return;
        }

        Emit(new OrderUpdate
        {
            ClientOrderId = order.ClientOrderId,
            RequestId = 0,
            StrategyId = order.Request.StrategyId,
            GroupId = order.Request.GroupId,
            LegIndex = order.Request.LegIndex,
            Kind = update.Kind,
            State = order.State,
            BrokerOrderId = order.BrokerOrderId,
            FilledLots = order.FilledLots,
            Lots = order.Request.Lots,
            LotSize = order.Request.LotSize,
            AvgFillPrice = order.AvgFillPrice,
            LastFillLots = update.LastFillLots,
            LastFillPrice = update.LastFillPrice,
            BrokerTimestamp = update.BrokerTimestamp,
            Reason = update.Reason,
        });
    }

    private void RejectPlace(OrderCommand command, OrderRequest request, string reason)
    {
        Emit(new OrderUpdate
        {
            ClientOrderId = command.ClientOrderId,
            RequestId = command.RequestId,
            StrategyId = request.StrategyId,
            GroupId = request.GroupId,
            LegIndex = request.LegIndex,
            Kind = OrderEventKind.Rejected,
            State = OrderState.Rejected,
            Lots = request.Lots,
            LotSize = request.LotSize,
            Reason = reason,
        });
    }

    private void RejectCommand(OrderCommand command, OrderEventKind kind, string reason, TrackedOrder? order = null)
    {
        Emit(new OrderUpdate
        {
            ClientOrderId = command.ClientOrderId,
            RequestId = command.RequestId,
            StrategyId = order?.Request.StrategyId ?? command.StrategyId,
            GroupId = order?.Request.GroupId ?? command.GroupId,
            LegIndex = order?.Request.LegIndex ?? command.LegIndex,
            Kind = kind,
            State = order?.State ?? OrderState.Rejected,
            BrokerOrderId = order?.BrokerOrderId ?? "",
            FilledLots = order?.FilledLots ?? 0,
            Lots = order?.Request.Lots ?? 0,
            LotSize = order?.Request.LotSize ?? 0,
            AvgFillPrice = order?.AvgFillPrice ?? 0,
            Reason = reason,
        });
    }

    private void Publish(TrackedOrder order, ulong requestId, OrderEventKind kind)
    {
        Emit(new OrderUpdate
        {
            ClientOrderId = order.ClientOrderId,
            RequestId = requestId,
            StrategyId = order.Request.StrategyId,
            GroupId = order.Request.GroupId,
            LegIndex = order.Request.LegIndex,
            Kind = kind,
            State = order.State,
            BrokerOrderId = order.BrokerOrderId,
            FilledLots = order.FilledLots,
            Lots = order.Request.Lots,
            LotSize = order.Request.LotSize,
            AvgFillPrice = order.AvgFillPrice,
            Reason = "",
        });
    }

    private void Emit(OrderUpdate update)
    {
        _publish(update with { Sequence = ++_sequence });
    }

    private static string? Validate(OrderRequest request)
    {
        if (string.IsNullOrEmpty(request.StrategyId))
            return "StrategyId is required.";

        if (!Fits(request.StrategyId, L.OrderText.StrategyIdBytes))
            return "StrategyId exceeds the wire field capacity.";

        if (!Fits(request.GroupId, L.OrderText.GroupIdBytes))
            return "GroupId exceeds the wire field capacity.";

        if (string.IsNullOrEmpty(request.InstrumentKey))
            return "InstrumentKey is required.";

        if (!Fits(request.InstrumentKey, L.OrderText.InstrumentKeyBytes))
            return "InstrumentKey exceeds the wire field capacity.";

        if (request.Lots <= 0 || request.LotSize <= 0)
            return "Lots and LotSize must be positive.";

        if (!Enum.IsDefined(request.Side) || !Enum.IsDefined(request.Type) ||
            !Enum.IsDefined(request.Product) || !Enum.IsDefined(request.Validity))
            return "Invalid order enum value.";

        switch (request.Type)
        {
            case OrderType.Market:
                break;

            case OrderType.Limit:
                if (request.LimitPrice <= 0)
                    return "LimitPrice must be positive for a Limit order.";
                break;

            case OrderType.StopLossLimit:
                if (request.LimitPrice <= 0 || request.TriggerPrice <= 0)
                    return "StopLossLimit needs positive LimitPrice and TriggerPrice.";
                break;

            case OrderType.StopLossMarket:
                if (request.TriggerPrice <= 0)
                    return "TriggerPrice must be positive for a StopLossMarket order.";
                break;
        }

        return null;
    }

    private static string? ValidateModify(ModifyRequest request)
    {
        const ModifyFields allowed = ModifyFields.Price | ModifyFields.Quantity | ModifyFields.Trigger;

        if (request.Fields == 0 || (request.Fields & ~allowed) != 0)
            return "Modify Fields is empty or contains unknown bits.";

        if (request.Fields.HasFlag(ModifyFields.Price) && request.LimitPrice <= 0)
            return "LimitPrice must be positive when modifying Price.";

        if (request.Fields.HasFlag(ModifyFields.Quantity) && request.Lots <= 0)
            return "Lots must be positive when modifying Quantity.";

        if (request.Fields.HasFlag(ModifyFields.Trigger) && request.TriggerPrice <= 0)
            return "TriggerPrice must be positive when modifying Trigger.";

        return null;
    }

    private static bool Fits(string value, int capacity) =>
        Encoding.UTF8.GetByteCount(value) < capacity;

    private sealed class TrackedOrder
    {
        public required ulong ClientOrderId { get; init; }
        public required OrderRequest Request { get; set; }
        public string BrokerOrderId { get; init; } = "";
        public OrderState State { get; set; }
        public int FilledLots { get; set; }
        public long AvgFillPrice { get; set; }
    }
}