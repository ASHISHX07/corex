using static CoreX.Gateway.Transport.TransportLayout;

namespace CoreX.Gateway.Memory;

/// <summary>
/// Read-only snapshot of a slot header, taken when the slot is consumed.
/// </summary>
internal readonly record struct RingSlot(uint Epoch, long ReceiveTimestampNsec);

/// <summary>Which direction this endpoint is allowed to use.</summary>
internal enum RingRole
{
    Producer,
    Consumer,
}

/// <summary>
/// One end of an SPSC ring: the producer side (TryReserve / Publish / ReserveAsync)
/// and the consumer side (TryConsume) share this one class and one validated
/// geometry. Each region is used in exactly one direction: the gateway writes
/// market data and order events, and reads order commands. Attaching never
/// resets either shared counter.
/// </summary>
internal sealed class SpscRingBuffer
{
    private readonly RingRole _role;
    private readonly Memory<byte> _memory;
    private readonly ulong _slotCount;
    private readonly int _stride;
    private readonly int _maxPayloadBytes;

    private ulong _writeSequence;
    private ulong _readSequence;
    private int _reservedOffset = -1;
    private int _largestPayload;
    private uint _epoch;
    private readonly bool _stampReceiveTime;

    /// <summary>Largest message published so far, in bytes. Safe to read from any thread.</summary>
    public int LargestPayload => Volatile.Read(ref _largestPayload);

    public SpscRingBuffer(SharedMemory shared, RegionConfig config, RingRole role, bool stampReceiveTime = false)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException();
        }

        if (shared.Size != config.Capacity)
            throw new ArgumentException("[PLATFORM] - Invalid ring capacity.", nameof(shared));

        _stampReceiveTime = stampReceiveTime;
        _role = role;
        _memory = shared.Memory;
        _slotCount = (ulong)config.SlotCount;
        _maxPayloadBytes = config.MaxPayloadBytes;
        _stride = Region.SlotHeaderSize + _maxPayloadBytes;

        // Attaching must never reset either shared counter.
        _writeSequence = Volatile.Read(ref Sequence(RingHeaderOffsets.WriteSequence));
        _readSequence = Volatile.Read(ref Sequence(RingHeaderOffsets.ReadSequence));
    }

    /// <summary>
    /// Marks the start of a new feed connection. Every message published afterwards
    /// carries the new epoch, so the core can tell where a connection's data begins.
    /// </summary>
    public void NewEpoch()
    {
        EnsureRole(RingRole.Producer, nameof(NewEpoch));
        _epoch = unchecked(_epoch + 1);
    }

    public bool TryReserve(out Memory<byte> payload)
    {
        EnsureRole(RingRole.Producer, nameof(TryReserve));

        if (_reservedOffset >= 0)
            throw new InvalidOperationException("[PLATFORM] - A slot is already reserved.");

        ulong consumed = Volatile.Read(ref Sequence(RingHeaderOffsets.ReadSequence));

        ulong occupied = unchecked(_writeSequence - consumed);

        if (occupied > _slotCount)
            throw new InvalidOperationException("[PLATFORM] - Invalid ring sequence distance.");

        if (occupied == _slotCount)
        {
            payload = default;
            return false;
        }

        int index = (int)(_writeSequence & (_slotCount - 1));
        int offset = Region.HeaderSize + index * _stride;

        payload = _memory.Slice(offset + Region.SlotHeaderSize, _maxPayloadBytes);
        _reservedOffset = offset;
        return true;
    }

    public ValueTask<Memory<byte>> ReserveAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        return TryReserve(out var payload)
            ? ValueTask.FromResult(payload)
            : WaitForSlotAsync(token);
    }

    private async ValueTask<Memory<byte>> WaitForSlotAsync(CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();

        for (int i = 0; i < 16; i++)
        {
            token.ThrowIfCancellationRequested();

            Thread.SpinWait(8);

            if (TryReserve(out var payload))
                return payload;
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();

            if (TryReserve(out var payload))
                return payload;

            if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 1)
                throw new TimeoutException("[PLATFORM] - Market data ring is full.");

            await Task.Yield();
        }
    }

    public void Publish(int length)
    {
        EnsureRole(RingRole.Producer, nameof(Publish));

        if (_reservedOffset < 0)
            throw new InvalidOperationException("[PLATFORM] - No slot is reserved.");

        if (length < 0 || length > _maxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(length));

        if (length > _largestPayload)
            Volatile.Write(ref _largestPayload, length);

        Span<byte> slot = _memory.Span[_reservedOffset..];

        BinaryPrimitives.WriteInt32LittleEndian(slot[SlotHeaderOffsets.PayloadLength..], length);
        BinaryPrimitives.WriteUInt32LittleEndian(slot[SlotHeaderOffsets.Epoch..], _epoch);
        BinaryPrimitives.WriteInt64LittleEndian(slot[SlotHeaderOffsets.ReceiveTimestamp..], _stampReceiveTime ? MonotonicNanoseconds() : 0);

        // Publish only after the payload and length are complete.
        _writeSequence = unchecked(_writeSequence + 1);
        Volatile.Write(ref Sequence(RingHeaderOffsets.WriteSequence), _writeSequence);

        _reservedOffset = -1;
    }

    public void CancelReservation()
    {
        EnsureRole(RingRole.Producer, nameof(CancelReservation));
        _reservedOffset = -1;
    }

    // Nanoseconds on the machine's monotonic clock (QueryPerformanceCounter on Windows,
    // CLOCK_MONOTONIC on Linux), the same clock std::chrono::steady_clock reads in the core.
    private static long MonotonicNanoseconds() =>
        (long)((UInt128)(ulong)Stopwatch.GetTimestamp() * 1_000_000_000UL / (ulong)Stopwatch.Frequency);

    // ---------- consumer side ----------

    /// <summary>
    /// Consumes one published slot. The payload passed to <paramref name="handler"/>
    /// is borrowed: it is valid only for the duration of the callback, and the
    /// callback must not retain it. Returns false when nothing new was published.
    /// </summary>
    public bool TryConsume(ReadOnlySpanAction<byte, RingSlot> handler)
    {
        EnsureRole(RingRole.Consumer, nameof(TryConsume));

        ArgumentNullException.ThrowIfNull(handler);

        ulong published = Volatile.Read(ref Sequence(RingHeaderOffsets.WriteSequence));
        ulong available = unchecked(published - _readSequence);

        if (available == 0)
            return false;

        if (available > _slotCount)
            throw new InvalidOperationException("[PLATFORM] - Invalid ring sequence distance.");

        Span<byte> bytes = _memory.Span;

        int index = (int)(_readSequence & (_slotCount - 1));
        int offset = Region.HeaderSize + index * _stride;

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + SlotHeaderOffsets.PayloadLength)..]);

        if (length > (uint)_maxPayloadBytes)
            throw new InvalidOperationException("[PLATFORM] - Invalid payload length.");

        RingSlot slot = new(
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + SlotHeaderOffsets.Epoch)..]),
            BinaryPrimitives.ReadInt64LittleEndian(bytes[(offset + SlotHeaderOffsets.ReceiveTimestamp)..]));

        handler(bytes.Slice(offset + Region.SlotHeaderSize, (int)length), slot);

        // Advance only after the handler is done with the borrowed payload.
        _readSequence = unchecked(_readSequence + 1);

        Volatile.Write(ref Sequence(RingHeaderOffsets.ReadSequence), _readSequence);

        return true;
    }

    private ref ulong Sequence(int offset) =>
        ref MemoryMarshal.AsRef<ulong>(_memory.Span[offset..]);

    private void EnsureRole(RingRole role, string operation)
    {
        if (_role != role)
            throw new InvalidOperationException($"[PLATFORM] - {operation} requires a {role} ring; this one is {_role}.");
    }
}