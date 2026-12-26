using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;
using static CoreX.Gateway.Transport.TransportLayout;
using H = CoreX.Gateway.Transport.TransportLayout.ControlHeaderOffsets;
using E = CoreX.Gateway.Transport.TransportLayout.EntryOffsets;
using System.Diagnostics;

namespace CoreX.Gateway.Memory;

internal sealed record RegionConfig(
    string Name,
    int SlotCount,
    int MaxPayloadBytes,
    int Kind = 0,
    int MaxInstruments = 0
)
{
    public const int HeaderSize = Region.HeaderSize;
    public const int SlotHeaderSize = Region.SlotHeaderSize;

    public int Capacity
    {
        get
        {
            if (!BitOperations.IsPow2(SlotCount))
                throw new ArgumentException("[PLATFORM] - Slot count must be a positive power of two.");

            if (MaxPayloadBytes <= 0 || MaxPayloadBytes % Protocol.CacheLineSize != 0)
                throw new ArgumentException( "[PLATFORM] - Invalid payload capacity.");

            const int alignment = Region.AllocationAlignment;

            long stride = SlotHeaderSize + (long)MaxPayloadBytes;
            long size = HeaderSize + stride * SlotCount;

            return checked((int)((size + alignment - 1) / alignment * alignment));
        }
    }
}

internal static class MemoryDirectory
{
    public const int Capacity = Control.Capacity;
    private const int MaxRegions = (Capacity - Control.HeaderSize) / Control.EntrySize;

    public static void Publish(SharedMemory directory, IReadOnlyList<RegionConfig> regions)
    {
        if (directory.Size != Capacity || regions.Count is < 1 or > MaxRegions)
            throw new ArgumentException("[PLATFORM] - Invalid directory size or region count.");

        Span<byte> bytes = directory.GetSpan();

        ref int state = ref MemoryMarshal.AsRef<int>(bytes[H.GatewayState..]);

        if (Volatile.Read(ref state) != ProcessState.Initializing)
            throw new InvalidOperationException("[PLATFORM] - Directory already published.");
        
        HashSet<string> names = new(StringComparer.Ordinal);

        for (int i = 0; i < regions.Count; i++)
        {
            RegionConfig region = regions[i];
            string name = region.Name;

            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            if (name.Length >= Control.NameSize || !names.Add(name))
                throw new ArgumentException("[PLATFORM] - Region name is too long or duplicated.");

            foreach (char c in name)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                    throw new ArgumentException("[PLATFORM] - Invalid region name.");
            }

            if (region.Kind <= 0)
                throw new ArgumentException($"[PLATFORM] - Region \"{name}\" has no kind.");

            int capacity = region.Capacity;
            int offset = Control.HeaderSize + i * Control.EntrySize;

            Span<byte> entry = bytes.Slice(offset, Control.EntrySize);

            entry.Clear();

            Encoding.ASCII.GetBytes(name.AsSpan(), entry.Slice(E.Name, Control.NameSize));

            WriteUInt32LittleEndian(entry[E.SlotCount..], (uint)region.SlotCount);
            WriteUInt32LittleEndian(entry[E.MaxPayloadBytes..], (uint)region.MaxPayloadBytes);
            WriteUInt32LittleEndian(entry[E.Capacity..], (uint)capacity);
            WriteUInt32LittleEndian(entry[E.Kind..], (uint)region.Kind);
            WriteUInt32LittleEndian(entry[E.MaxInstruments..], (uint)region.MaxInstruments);
        }

        WriteUInt32LittleEndian(bytes[H.Magic..], Protocol.Magic);
        WriteUInt32LittleEndian(bytes[H.Version..], Protocol.Version);
        WriteInt64LittleEndian(bytes[H.SessionId..], Random.Shared.NextInt64(1, long.MaxValue));
        WriteUInt32LittleEndian(bytes[H.RegionCount..], (uint)regions.Count);

        Volatile.Write(ref state, ProcessState.Ready);
    }

    public static async Task WaitForCoreAsync( SharedMemory directory, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();

        while (Volatile.Read(ref MemoryMarshal.AsRef<int>(directory.GetSpan()[H.CoreState..])) != ProcessState.Ready)
        {
            if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 60)
            {
                throw new TimeoutException(
                    "[PLATFORM] - Core did not attach.");
            }

            await Task.Delay(100, token);
        }
    }

    public static void RequestStop(SharedMemory directory)
    {
        ref int state = ref MemoryMarshal.AsRef<int>(
            directory.GetSpan()[H.GatewayState..]);

        Volatile.Write(ref state, ProcessState.Stopping);
    }
}