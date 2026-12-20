// Generated from transport.layout
namespace CoreX.Gateway.Transport;

internal static class TransportLayout
{
    internal static class Protocol
	{
        internal const int Magic = 1163022147;
        internal const int Version = 4;
        internal const int CacheLineSize = 64;
    }
    internal static class Control
	{
        internal const int Capacity = 4096;
        internal const int HeaderSize = 192;
        internal const int EntrySize = 96;
        internal const int NameSize = 64;
    }
    internal static class ProcessState
	{
        internal const int Initializing = 0;
        internal const int Ready = 1;
        internal const int Stopping = 3;
        internal const int Stopped = 4;
    }
    internal static class ControlHeaderOffsets
	{
        internal const int Magic = 0;
        internal const int Version = 4;
        internal const int SessionId = 8;
        internal const int RegionCount = 16;
        internal const int GatewayState = 64;
        internal const int CoreState = 128;
    }
    internal static class EntryOffsets
	{
        internal const int Name = 0;
        internal const int SlotCount = 64;
        internal const int MaxPayloadBytes = 68;
        internal const int Capacity = 72;
        internal const int Kind = 76;
        internal const int MaxInstruments = 80;
    }
    internal static class Region
	{
        internal const int HeaderSize = 256;
        internal const int SlotHeaderSize = 64;
        internal const int AllocationAlignment = 4096;
    }
    internal static class RingHeaderOffsets
	{
        internal const int WriteSequence = 0;
        internal const int ReadSequence = 64;
    }
    internal static class SlotHeaderOffsets
	{
        internal const int PayloadLength = 0;
        internal const int Epoch = 4;
        internal const int ReceiveTimestamp = 8;
    }
    internal static class Limits
	{
        internal const int MaxLockedBytes = 268435456;
    }
    internal static class RegionKind
	{
        internal const int UpstoxMarketDataV3 = 1;
    }
}
