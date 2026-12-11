namespace CoreX.Gateway.Memory;

internal sealed class SpscRingProducer
{
    private const int WriteOffset = 0;
    private const int ReadOffset = 64;

    private readonly Memory<byte> _memory;
    private readonly int _slotCount;
    private readonly int _slotStride;
    private readonly int _maxPayloadBytes;

    private ulong _writeSequence;
    private bool _reserved;

    public SpscRingProducer(SharedMemory shared, RegionConfig config)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException();

        if (shared.Size != config.Capacity)
            throw new ArgumentException("[PLATFORM] - Invalid memory region capacity.");

        _memory = shared.Memory;
        _slotCount = config.SlotCount;
        _maxPayloadBytes = config.MaxPayloadBytes;
        _slotStride = RegionConfig.SlotHeaderSize + _maxPayloadBytes;

        // Initialize a newly created region before publishing its directory.
        Span<byte> bytes = _memory.Span;

        Volatile.Write(ref MemoryMarshal.AsRef<ulong>(bytes[WriteOffset..]), 0UL);
        Volatile.Write(ref MemoryMarshal.AsRef<ulong>(bytes[ReadOffset..]), 0UL);
    }

    public bool TryReserve(out Memory<byte> payload)
    {
        if (_reserved)
            throw new InvalidOperationException("[PLATFORM] - Slot already reserved.");

        ulong consumed = Volatile.Read(ref MemoryMarshal.AsRef<ulong>(_memory.Span[ReadOffset..]));
        ulong occupied = unchecked(_writeSequence - consumed);

        if (occupied == (ulong)_slotCount)
        {
            payload = default;
            return false;
        }

        payload = _memory.Slice(GetSlotOffset() + RegionConfig.SlotHeaderSize, _maxPayloadBytes);

        _reserved = true;
        return true;
    }

    public void Publish(int length)
    {
        if (!_reserved)
            throw new InvalidOperationException("No reserved slot.");

        if (length < 0 || length > _maxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(length));

        Span<byte> bytes = _memory.Span;

        BinaryPrimitives.WriteInt32LittleEndian(
            bytes[GetSlotOffset()..], length);

        _writeSequence = unchecked(_writeSequence + 1);

        Volatile.Write(
            ref MemoryMarshal.AsRef<ulong>(bytes[WriteOffset..]),
            _writeSequence);

        _reserved = false;
    }

    public void CancelReservation()
    {
        _reserved = false;
    }

    private int GetSlotOffset()
    {
        int index = (int)(_writeSequence & (ulong)(_slotCount - 1));

        return RegionConfig.HeaderSize + index * _slotStride;
    }
}