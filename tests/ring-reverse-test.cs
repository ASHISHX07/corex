#:property TargetFramework=net11.0
#:property AllowUnsafeBlocks=true

#:include ../shared/generated/TransportLayout.g.cs
#:include ../shared/generated/OrderLayout.g.cs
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
using K = CoreX.Gateway.Transport.TransportLayout.RegionKind;

if (args.Length != 1)
    throw new ArgumentException("Pass the path to the C++ writer test.");

const int count = 1000;
const ulong totalExpected = 30_517_200UL;

int[] lengths = [513, 4, 65536, 39488, 47045];

string name = $"CoreX-Test-{Guid.NewGuid():N}";

var config = new RegionConfig(
    name + "-Data",
    SlotCount: 4,
    MaxPayloadBytes: 65536,
    Kind: K.OrderCommands);

SharedMemory.ConfigureLockBudget(config);

using var directory = new SharedMemory(name, MemoryDirectory.Capacity);
using var shared = new SharedMemory(config.Name, config.Capacity);

// Test only. Start near rollover before either endpoint attaches.
const ulong start = ulong.MaxValue - 1;

Span<byte> bytes = shared.GetSpan();

BinaryPrimitives.WriteUInt64LittleEndian(bytes[H.WriteSequence..], start);
BinaryPrimitives.WriteUInt64LittleEndian(bytes[H.ReadSequence..], start);

var reader = new SpscRingBuffer(shared, config, RingRole.Consumer);

// Publish the directory once the region is initialised.
MemoryDirectory.Publish(directory, [config]);

using var core = Process.Start(args[0], name)
    ?? throw new Exception("Could not start the C++ writer test.");

long waitStart = Stopwatch.GetTimestamp();

int id = 0;
ulong total = 0;

while (id < count)
{
    if (reader.TryConsume((payload, slot) =>
    {
        if (slot.Epoch != 1u)
            throw new Exception($"Unexpected epoch {slot.Epoch} at {id}.");

        if (slot.ReceiveTimestampNsec != 0)
            throw new Exception($"Unexpected receive stamp {slot.ReceiveTimestampNsec} at {id}.");

        if (payload.Length != lengths[id % lengths.Length])
            throw new Exception($"Length mismatch at {id}.");

        int received = BinaryPrimitives.ReadInt32LittleEndian(payload);

        if (received != id)
            throw new Exception($"Order mismatch at {id}: got {received}.");

        for (int i = 4; i < payload.Length; i++)
        {
            byte expected = unchecked((byte)(id + i));

            if (payload[i] != expected)
                throw new Exception($"Corrupt message {id} at byte {i}.");
        }

        total += (ulong)payload.Length;
    }))
    {
        id++;
        continue;
    }

    if (Stopwatch.GetElapsedTime(waitStart).TotalSeconds > 30)
        throw new TimeoutException($"Timed out after {id} messages.");

    Thread.Yield();
}

if (total != totalExpected)
    throw new Exception($"Byte count mismatch: {total:N0}.");

if (!core.WaitForExit(10_000) || core.ExitCode != 0)
    throw new Exception("C++ writer failed or timed out.");

// Both counters must have advanced exactly `count` slots past the
// near-rollover start, proving the wraparound path works both ways.
ulong expected = unchecked(start + (ulong)count);

if (BinaryPrimitives.ReadUInt64LittleEndian(bytes[H.WriteSequence..]) != expected ||
    BinaryPrimitives.ReadUInt64LittleEndian(bytes[H.ReadSequence..]) != expected)
    throw new Exception("Final sequence mismatch.");

Console.WriteLine($"[C#] PASS: {count} messages, {total:N0} bytes, both counters = {expected}.");