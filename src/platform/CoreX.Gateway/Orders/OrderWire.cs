using L = CoreX.Gateway.Transport.OrderLayout;

namespace CoreX.Gateway.Orders;

/// <summary>
/// Reads OrderCommand records written by the C++ core and writes OrderEvent
/// records for the core. Field positions come from the generated OrderLayout
/// constants, the same contract the C++ structs are static_asserted against.
/// </summary>
internal static class OrderWire
{
    public static OrderCommand DecodeCommand(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != L.OrderCommandOffsets.RecordSize)
            throw new InvalidDataException($"[PLATFORM] - Invalid order command payload size {payload.Length}.");

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(payload[L.OrderCommandOffsets.Version..]);

        if (version != L.OrderContract.CommandVersion)
            throw new InvalidDataException($"[PLATFORM] - Unsupported order command version {version}.");

        ushort kindValue = BinaryPrimitives.ReadUInt16LittleEndian(payload[L.OrderCommandOffsets.Kind..]);
        var kind = (OrderCommandKind)kindValue;

        ulong clientOrderId = BinaryPrimitives.ReadUInt64LittleEndian(payload[L.OrderCommandOffsets.ClientOrderId..]);
        ulong requestId = BinaryPrimitives.ReadUInt64LittleEndian(payload[L.OrderCommandOffsets.RequestId..]);
        string strategyId = ReadText(payload.Slice(L.OrderCommandOffsets.StrategyId, L.OrderText.StrategyIdBytes));
        string groupId = ReadText(payload.Slice(L.OrderCommandOffsets.GroupId, L.OrderText.GroupIdBytes));
        uint legIndex = BinaryPrimitives.ReadUInt32LittleEndian(payload[L.OrderCommandOffsets.LegIndex..]);

         const int b = L.OrderCommandOffsets.Payload;

        OrderRequest? place = null;
        ModifyRequest? modify = null;

        switch (kind)
        {
            case OrderCommandKind.Place:
                place = new OrderRequest
                {
                    StrategyId = strategyId,
                    GroupId = groupId,
                    LegIndex = legIndex,
                    InstrumentKey = ReadText(payload.Slice(b + L.PlaceOrderOffsets.InstrumentKey, L.OrderText.InstrumentKeyBytes)),
                    Side = (OrderSide)payload[b + L.PlaceOrderOffsets.Side],
                    Type = (OrderType)payload[b + L.PlaceOrderOffsets.OrderType],
                    Product = (OrderProduct)payload[b + L.PlaceOrderOffsets.Product],
                    Validity = (OrderValidity)payload[b + L.PlaceOrderOffsets.Validity],
                    Lots = BinaryPrimitives.ReadInt32LittleEndian(payload[(b + L.PlaceOrderOffsets.Lots)..]),
                    LotSize = BinaryPrimitives.ReadInt32LittleEndian(payload[(b + L.PlaceOrderOffsets.LotSize)..]),
                    LimitPrice = BinaryPrimitives.ReadInt64LittleEndian(payload[(b + L.PlaceOrderOffsets.LimitPrice)..]),
                    TriggerPrice = BinaryPrimitives.ReadInt64LittleEndian(payload[(b + L.PlaceOrderOffsets.TriggerPrice)..]),
                };
                break;

            case OrderCommandKind.Modify:
                modify = new ModifyRequest
                {
                    Fields = (ModifyFields)BinaryPrimitives.ReadUInt32LittleEndian(payload[(b + L.ModifyOrderOffsets.ValidFields)..]),
                    Lots = BinaryPrimitives.ReadInt32LittleEndian(payload[(b + L.ModifyOrderOffsets.Lots)..]),
                    LimitPrice = BinaryPrimitives.ReadInt64LittleEndian(payload[(b + L.ModifyOrderOffsets.LimitPrice)..]),
                    TriggerPrice = BinaryPrimitives.ReadInt64LittleEndian(payload[(b + L.ModifyOrderOffsets.TriggerPrice)..]),
                };
                break;

            case OrderCommandKind.Cancel:
                break;

            default:
                throw new InvalidDataException($"[PLATFORM] - Unknown order command kind {kindValue}.");
        }

        return new OrderCommand
        {
            Kind = kind,
            ClientOrderId = clientOrderId,
            RequestId = requestId,
            StrategyId = strategyId,
            GroupId = groupId,
            LegIndex = legIndex,
            Place = place,
            Modify = modify,
        };
    }

    public static void EncodeEvent(OrderUpdate update, Span<byte> destination)
    {
        if (destination.Length < L.OrderEventOffsets.RecordSize)
            throw new InvalidOperationException("[PLATFORM] - Order event destination is too small.");

        destination = destination[..L.OrderEventOffsets.RecordSize];
        destination.Clear();

        BinaryPrimitives.WriteUInt16LittleEndian(destination[L.OrderEventOffsets.Version..], (ushort)L.OrderContract.EventVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[L.OrderEventOffsets.Kind..], (ushort)update.Kind);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[L.OrderEventOffsets.Sequence..], update.Sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[L.OrderEventOffsets.ClientOrderId..], update.ClientOrderId);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[L.OrderEventOffsets.RequestId..], update.RequestId);

        WriteText(destination.Slice(L.OrderEventOffsets.StrategyId, L.OrderText.StrategyIdBytes), update.StrategyId);
        WriteText(destination.Slice(L.OrderEventOffsets.GroupId, L.OrderText.GroupIdBytes), update.GroupId);

        BinaryPrimitives.WriteUInt32LittleEndian(destination[L.OrderEventOffsets.LegIndex..], update.LegIndex);
        destination[L.OrderEventOffsets.State] = (byte)update.State;

        BinaryPrimitives.WriteInt32LittleEndian(destination[L.OrderEventOffsets.FilledLots..], update.FilledLots);
        BinaryPrimitives.WriteInt32LittleEndian(destination[L.OrderEventOffsets.Lots..], update.Lots);
        BinaryPrimitives.WriteInt32LittleEndian(destination[L.OrderEventOffsets.LotSize..], update.LotSize);
        BinaryPrimitives.WriteInt64LittleEndian(destination[L.OrderEventOffsets.AvgFillPrice..], update.AvgFillPrice);
        BinaryPrimitives.WriteInt32LittleEndian(destination[L.OrderEventOffsets.LastFillLots..], update.LastFillLots);
        BinaryPrimitives.WriteInt64LittleEndian(destination[L.OrderEventOffsets.LastFillPrice..], update.LastFillPrice);

        WriteText(destination.Slice(L.OrderEventOffsets.BrokerOrderId, L.OrderText.BrokerOrderIdBytes), update.BrokerOrderId);
        WriteText(destination.Slice(L.OrderEventOffsets.Reason, L.OrderText.ReasonBytes), update.Reason);

        BinaryPrimitives.WriteInt64LittleEndian(destination[L.OrderEventOffsets.BrokerTimestamp..], update.BrokerTimestamp);
    }

    private static string ReadText(ReadOnlySpan<byte> source)
    {
        int terminator = source.IndexOf((byte)0);
        return Encoding.UTF8.GetString(terminator >= 0 ? source[..terminator] : source);
    }

    private static void WriteText(Span<byte> destination, string value)
    {
        if (Encoding.UTF8.GetByteCount(value) >= destination.Length)
            throw new InvalidOperationException("[PLATFORM] - Order text exceeds the wire field capacity.");

        Encoding.UTF8.GetBytes(value, destination);
    }
}