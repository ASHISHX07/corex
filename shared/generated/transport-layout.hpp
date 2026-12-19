// Generated from transport.layout
#pragma once

namespace corex::transport::layout
{
    namespace Protocol
	{
        inline constexpr int Magic = { 1163022147 };
        inline constexpr int Version = { 2 };
        inline constexpr int CacheLineSize = { 64 };
    }
    namespace Control
	{
        inline constexpr int Capacity = { 4096 };
        inline constexpr int HeaderSize = { 192 };
        inline constexpr int EntrySize = { 80 };
        inline constexpr int NameSize = { 64 };
    }
    namespace ProcessState
	{
        inline constexpr int Initializing = { 0 };
        inline constexpr int Ready = { 1 };
        inline constexpr int Stopping = { 3 };
        inline constexpr int Stopped = { 4 };
    }
    namespace ControlHeaderOffsets
	{
        inline constexpr int Magic = { 0 };
        inline constexpr int Version = { 4 };
        inline constexpr int SessionId = { 8 };
        inline constexpr int RegionCount = { 16 };
        inline constexpr int GatewayState = { 64 };
        inline constexpr int CoreState = { 128 };
    }
    namespace EntryOffsets
	{
        inline constexpr int Name = { 0 };
        inline constexpr int SlotCount = { 64 };
        inline constexpr int MaxPayloadBytes = { 68 };
        inline constexpr int Capacity = { 72 };
    }
    namespace Region
	{
        inline constexpr int HeaderSize = { 256 };
        inline constexpr int SlotHeaderSize = { 64 };
        inline constexpr int AllocationAlignment = { 4096 };
    }
    namespace RingHeaderOffsets
	{
        inline constexpr int WriteSequence = { 0 };
        inline constexpr int ReadSequence = { 64 };
    }
    namespace SlotHeaderOffsets
	{
        inline constexpr int PayloadLength = { 0 };
    }
    namespace Limits
	{
        inline constexpr int MaxLockedBytes = { 268435456 };
    }
}
