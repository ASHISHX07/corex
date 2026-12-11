namespace CoreX.Gateway.Memory;

internal sealed record RegionConfig(
    string Name, 
    int SlotCount,
    int MaxPayloadBytes
)
{
    public const int HeaderSize = 256;
    public const int SlotHeaderSize = 64;
    public const int AllocationAlignment = 4096;

    public int Capacity
    {
        get
        {
            if (SlotCount <= 0 || (SlotCount & (SlotCount - 1)) != 0)
                throw new ArgumentException("[PLATFORM] - Slot count must be a positive power of two.");

            if (MaxPayloadBytes <= 0 || MaxPayloadBytes % 64 != 0)
                throw new ArgumentException("[PLATFORM] - Payload capacity must be a positive multiple of 64.");

            long stride = SlotHeaderSize + (long)MaxPayloadBytes;
            long size = HeaderSize + stride * SlotCount;
            long alignedSize = (size + AllocationAlignment - 1) / AllocationAlignment * AllocationAlignment;

            return checked((int)alignedSize);
        }
    }
}