using static CoreX.Gateway.Transport.TransportLayout;
using System.Diagnostics;

namespace CoreX.Gateway.Memory;

internal sealed class SpscRingBuffer
{
    private readonly Memory<byte> _memory;
    private readonly ulong _slotCount;
    private readonly int _stride;
    private readonly int _maxPayloadBytes;

    private ulong _writeSequence;
    private int _reservedOffset = -1;
    private int _largestPayload;
    /// <summary>Largest message published so far, in bytes. Safe to read from any thread.</summary>
    public int LargestPayload => Volatile.Read(ref _largestPayload);

    public SpscRingBuffer(SharedMemory shared, RegionConfig config)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException();
        }

        if (shared.Size != config.Capacity)
            throw new ArgumentException("[PLATFORM] - Invalid ring capacity.", nameof(shared));

        _memory = shared.Memory;
        _slotCount = (ulong)config.SlotCount;
        _maxPayloadBytes = config.MaxPayloadBytes;
        _stride = Region.SlotHeaderSize + _maxPayloadBytes;

        // Attaching must never reset either shared counter.
        _writeSequence = Volatile.Read(ref Sequence(RingHeaderOffsets.WriteSequence));
    }

    public bool TryReserve(out Memory<byte> payload)
    {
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
        if (_reservedOffset < 0)
            throw new InvalidOperationException("[PLATFORM] - No slot is reserved.");

        if (length < 0 || length > _maxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(length));

        if (length > _largestPayload)
            Volatile.Write(ref _largestPayload, length);

        int offset = _reservedOffset + SlotHeaderOffsets.PayloadLength;

        BinaryPrimitives.WriteInt32LittleEndian(_memory.Span[offset..], length);

        // Publish only after the payload and length are complete.
        _writeSequence = unchecked(_writeSequence + 1);
        Volatile.Write(ref Sequence(RingHeaderOffsets.WriteSequence), _writeSequence);

        _reservedOffset = -1;
    }

    public void CancelReservation() => _reservedOffset = -1;

    private ref ulong Sequence(int offset) =>
        ref MemoryMarshal.AsRef<ulong>(_memory.Span[offset..]);
}