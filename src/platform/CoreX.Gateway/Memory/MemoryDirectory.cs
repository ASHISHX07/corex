using System.Drawing;

namespace CoreX.Gateway.Memory;

internal static class MemoryDirectory
{
    public const int Capacity = 4096;
    private const uint Magic = 0x45524F43; // CORE
    private const uint Version = 1;

    private const int HeaderSize = 64;
    private const int EntrySize = 80;
    private const int NameSize = 64;

    private const int MaxRegions = (Capacity - HeaderSize) / EntrySize;

    public static void Publish(SharedMemory directory, IReadOnlyList<RegionConfig> regions)
    {
        if (directory.Size != Capacity)
            throw new ArgumentException("[PLATFORM] - Invalid memory directory capacity.");

        if (regions.Count is < 1 or > MaxRegions)
            throw new ArgumentException("[PLATFORM] - Invalid memory region count.");

        Span<byte> bytes = directory.GetSpan();
        ref int state = ref MemoryMarshal.AsRef<int>(bytes);

        if (Volatile.Read(ref state) != 0)
            throw new InvalidOperationException("[PLATFORM] - Memory directory is already published or invalid.");

        HashSet<string> names = new(StringComparer.Ordinal);

        BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[8..], Version);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[12..], (uint)regions.Count);

        for (int i = 0; i < regions.Count; i++)
        {
            RegionConfig region = regions[i];

            ValidateName(region.Name);

            if (!names.Add(region.Name))
                throw new ArgumentException("[PLATFORM] - Duplicacte memory region.");

            Span<byte> entry = bytes.Slice(HeaderSize + i * EntrySize, EntrySize);
            entry.Clear();

            Encoding.ASCII.GetBytes(region.Name.AsSpan(), entry[..NameSize]);

            BinaryPrimitives.WriteUInt32LittleEndian(entry[64..], (uint)region.SlotCount);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[68..], (uint)region.MaxPayloadBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[72..], (uint)region.Capacity);
        }

        Volatile.Write(ref state, 1);
    }

    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (name.Length >= NameSize)
            throw new ArgumentException($"[PLATFORM] - Region name: {name} is too long.");
        
        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                throw new ArgumentException("[PLATFORM] - Invalid Memory region name.");
        }
    }
}