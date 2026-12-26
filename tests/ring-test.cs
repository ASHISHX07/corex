#:property TargetFramework=net11.0
#:property AllowUnsafeBlocks=true

#:include ../shared/generated/TransportLayout.g.cs
#:include ../src/platform/CoreX.Gateway/Memory/MemoryDirectory.cs
#:include ../src/platform/CoreX.Gateway/Memory/SharedMemory.cs
#:include ../src/platform/CoreX.Gateway/Memory/SpscRingBuffer.cs

global using System.Buffers;
global using System.Buffers.Binary;
global using System.IO.MemoryMappedFiles;
global using System.Runtime.InteropServices;
global using System.Text;
global using Microsoft.Win32.SafeHandles;

using System.Diagnostics;
using CoreX.Gateway.Memory;
using H = CoreX.Gateway.Transport.TransportLayout.RingHeaderOffsets;

if (args.Length != 1)
    throw new ArgumentException("Pass the path to the C++ ring test.");

const int count = 1000;

int[] lengths = [47045, 39488, 65536, 4, 513];

string name = $"CoreX-Test-{Guid.NewGuid():N}";

var config = new RegionConfig(
    name + "-Data",
    SlotCount: 4,
    MaxPayloadBytes: 65536,
    CoreX.Gateway.Transport.TransportLayout.RegionKind.UpstoxMarketDataV3);

SharedMemory.ConfigureLockBudget(config);

using var directory = new SharedMemory(
    name,
    MemoryDirectory.Capacity);

using var shared = new SharedMemory(
    config.Name,
    config.Capacity);

// Test only. Start empty near rollover before either endpoint attaches.
const ulong start = ulong.MaxValue - 1;

var bytes = shared.GetSpan();

BinaryPrimitives.WriteUInt64LittleEndian(
    bytes[H.WriteSequence..], start);

BinaryPrimitives.WriteUInt64LittleEndian(
    bytes[H.ReadSequence..], start);

var ring = new SpscRingBuffer(shared, config, RingRole.Producer);

// Verify reservation cancellation.

if (!ring.TryReserve(out _))
    throw new Exception("Initial reservation failed.");

ring.CancelReservation();

// Publish a deterministic message directly into shared memory.

void Send(int id)
{
    long waitStart = Stopwatch.GetTimestamp();

    Memory<byte> buffer;

    while (!ring.TryReserve(out buffer))
    {
        if (Stopwatch.GetElapsedTime(waitStart).TotalSeconds > 10)
            throw new TimeoutException(
                $"Ring full at message {id}.");

        Thread.Yield();
    }

    int length = lengths[id % lengths.Length];

    Span<byte> payload = buffer.Span[..length];

    BinaryPrimitives.WriteInt32LittleEndian(payload, id);

    for (int i = 4; i < length; i++)
        payload[i] = unchecked((byte)(id + i));

    ring.Publish(length);
}

// Fill the entire ring before starting C++.

for (int id = 0; id < config.SlotCount; id++)
    Send(id);

if (ring.TryReserve(out _))
    throw new Exception("An unread slot was offered for reuse.");

// Publish the directory once the ring is ready.

MemoryDirectory.Publish(directory, [config]);

Console.WriteLine("[C#] Cancellation and full-ring checks passed.");

// Launch the C++ consumer.

using var core = Process.Start(args[0], name)
    ?? throw new Exception("Could not start the C++ test.");

try
{
    for (int id = config.SlotCount; id < count; id++)
        Send(id);

    if (!core.WaitForExit(10000) || core.ExitCode != 0)
        throw new Exception("C++ timed out or failed.");

    ulong expected = unchecked(start + (ulong)count);

    if (BinaryPrimitives.ReadUInt64LittleEndian(
            bytes[H.ReadSequence..]) != expected ||
        BinaryPrimitives.ReadUInt64LittleEndian(
            bytes[H.WriteSequence..]) != expected)
    {
        throw new Exception("Final sequence mismatch.");
    }

    Console.WriteLine(
        $"[C#] PASS: {count} messages, both counters = {expected}.");
}
finally
{
    if (!core.HasExited)
        core.Kill();
}