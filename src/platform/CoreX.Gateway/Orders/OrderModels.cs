namespace CoreX.Gateway.Orders;

internal enum OrderCommandKind : ushort
{
    Place = 1,
    Modify = 2,
    Cancel = 3,
}

internal enum OrderSide : byte
{
    Buy = 1,
    Sell = 2,
}

internal enum OrderType : byte
{
    Market = 1,
    Limit = 2,
    StopLossLimit = 3,
    StopLossMarket = 4,
}

internal enum OrderProduct : byte
{
    Delivery = 1,
    Intraday = 2,
}

internal enum OrderValidity : byte
{
    Day = 1,
    ImmediateOrCancel = 2,
}

[Flags]
internal enum ModifyFields : uint
{
    Price = 1,
    Quantity = 2,
    Trigger = 4,
}

internal enum OrderEventKind : ushort
{
    Accepted = 1,
    Rejected = 2,
    PartiallyFilled = 3,
    Filled = 4,
    Cancelled = 5,
    CancelRejected = 6,
    Modified = 7,
    ModifyRejected = 8,
    Expired = 9,
}

internal enum OrderState : byte
{
    Pending = 1,
    Open = 2,
    PartiallyFilled = 3,
    Filled = 4,
    Cancelled = 5,
    Rejected = 6,
    Expired = 7,
}

internal sealed record OrderRequest
{
    public string StrategyId { get; init; } = "";
    public string GroupId { get; init; } = "";
    public uint LegIndex { get; init; }
    public string InstrumentKey { get; init; } = "";
    public OrderSide Side { get; init; }
    public OrderType Type { get; init; }
    public int Lots { get; init; }
    public int LotSize { get; init; }
    public long LimitPrice { get; init; }
    public long TriggerPrice { get; init; }
    public OrderProduct Product { get; init; } = OrderProduct.Intraday;
    public OrderValidity Validity { get; init; } = OrderValidity.Day;
}

internal sealed record ModifyRequest
{
    public ModifyFields Fields { get; init; }
    public long LimitPrice { get; init; }
    public long TriggerPrice { get; init; }
    public int Lots { get; init; }
}

internal sealed record OrderCommand
{
    public OrderCommandKind Kind { get; init; }
    public ulong ClientOrderId { get; init; }
    public ulong RequestId { get; init; }
    public string StrategyId { get; init; } = "";
    public string GroupId { get; init; } = "";
    public uint LegIndex { get; init; }
    public OrderRequest? Place { get; init; }
    public ModifyRequest? Modify { get; init; }
}

internal sealed record OrderUpdate
{
    public ulong Sequence { get; init; }
    public ulong ClientOrderId { get; init; }
    public ulong RequestId { get; init; }
    public string StrategyId { get; init; } = "";
    public string GroupId { get; init; } = "";
    public uint LegIndex { get; init; }
    public OrderEventKind Kind { get; init; }
    public OrderState State { get; init; }
    public string BrokerOrderId { get; init; } = "";
    public int FilledLots { get; init; }
    public int Lots { get; init; }
    public int LotSize { get; init; }
    public long AvgFillPrice { get; init; }
    public int LastFillLots { get; init; }
    public long LastFillPrice { get; init; }
    public long BrokerTimestamp { get; init; }
    public string Reason { get; init; } = "";
}

internal sealed record BrokerOrderUpdate
{
    public string BrokerOrderId { get; init; } = "";
    public OrderEventKind Kind { get; init; }      // PartiallyFilled, Filled, Cancelled, Rejected, Expired
    public int FilledLots { get; init; }           // cumulative, in lots
    public int LastFillLots { get; init; }
    public long AvgFillPrice { get; init; }        // paise
    public long LastFillPrice { get; init; }       // paise
    public long BrokerTimestamp { get; init; }
    public string Reason { get; init; } = "";
}

internal readonly record struct BrokerOrderAck(bool Accepted, string BrokerOrderId, string? Reason)
{
    public static BrokerOrderAck Ok(string brokerOrderId) => new(true, brokerOrderId, null);
    public static BrokerOrderAck Rejected(string reason) => new(false, "", reason);
}

internal interface IBrokerOrderAdapter
{
    Task<BrokerOrderAck> PlaceAsync(ulong clientOrderId, OrderRequest request, CancellationToken cancellationToken);

    Task<BrokerOrderAck> ModifyAsync(string brokerOrderId, ModifyRequest request, CancellationToken cancellationToken);

    Task<BrokerOrderAck> CancelAsync(string brokerOrderId, CancellationToken cancellationToken);

    IAsyncEnumerable<BrokerOrderUpdate> StreamOrderUpdatesAsync(CancellationToken cancellationToken);
}