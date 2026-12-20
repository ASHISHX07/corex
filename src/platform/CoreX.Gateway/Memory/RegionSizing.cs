using static CoreX.Gateway.Transport.TransportLayout;

namespace CoreX.Gateway.Memory;

/// <summary>
/// "Transport:MarketData" in appsettings.json. Zero means "derive it".
/// </summary>
internal sealed record MarketDataTransportOptions
{
    /// <summary>Stamp each message with the gateway's receive time so the core can measure the hop.
    /// Diagnostic only; costs one clock read per message.</summary>
    public bool StampReceiveTime { get; set; }

    /// <summary>Most instruments subscribed at once. 0 = derive from the broker's OptionChains.</summary>
    public int MaxInstruments { get; set; }

    /// <summary>Slots in the ring. Power of two.</summary>
    public int SlotCount { get; set; } = 32;

    /// <summary>Bytes per slot payload. 0 = MaxInstruments x bytes-per-instrument x headroom.</summary>
    public int MaxPayloadBytes { get; set; }

    /// <summary>
    /// Ceiling for this region's (page-locked) shared memory. The core refuses a total above
    /// Limits.MaxLockedBytes (see transport.layout), so this cannot exceed that minus the directory.
    /// </summary>   
    public long MaxRingBytes { get; set; } = 64L * 1024 * 1024;
}

/// <summary>
/// Turns configuration into a validated RegionConfig. Pure: no I/O, no globals.
/// </summary>
internal static class RegionSizing
{
    private const string Key = "Transport:MarketData";

    // One WebSocket message must fit in one slot, and the largest message is the
    // snapshot that carries every subscribed instrument.
    private const double PayloadHeadroom = 1.5;
    private const int MinPayloadBytes = 4 * 1024;
    private const int MinSlots = 4;
    private const int MaxSlots = 1024;

    /// <summary>
    /// Upper bound of wire bytes one instrument adds to a feed frame (key included).
    /// Estimated from synthetic frames. Replace with measured values after recording a real session.
    /// </summary>
    public static int BytesPerInstrument(UpstoxWSFeedV3.Mode mode) => mode switch
    {
        UpstoxWSFeedV3.Mode.ltpc          => 96,
        UpstoxWSFeedV3.Mode.option_greeks => 256,
        UpstoxWSFeedV3.Mode.full          => 512,
        UpstoxWSFeedV3.Mode.full_d30      => 1536,

        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    /// <summary>
    /// Upper bound of simultaneously subscribed instruments:
    /// each underlying, plus (expiries x strikes in the window x CE/PE).
    /// Real counts are lower where the window is clipped at the ends of the chain.
    /// </summary>
    
    public static int InstrumentBound(IReadOnlyDictionary<string, BrokerOptions.OptionConfig> chains)
    {
        long total = 0;

        foreach (var (underlying, chain) in chains)
        {
            if (chain.Window < 0)
                throw new InvalidOperationException($"[PLATFORM] - OptionChains:{underlying}:Window cannot be negative.");

            total += 1 + (long)chain.Expiry.Length * (2L * chain.Window + 1) * 2;
        }

        return checked((int)total);
    }

    public static (RegionConfig Region, string Summary) ForMarketData(
        string name,
        MarketDataTransportOptions options,
        IReadOnlyDictionary<string, BrokerOptions.OptionConfig> chains,
        UpstoxWSFeedV3.Mode mode)
    {
        int slots = options.SlotCount;

        if (!BitOperations.IsPow2(slots) || slots is < MinSlots or > MaxSlots)
            throw new InvalidOperationException(
                $"[PLATFORM] - {Key}:SlotCount must be a power of two between {MinSlots} and {MaxSlots}, got {slots}.");

        // Same constant the core enforces, so we can never publish a region it would reject.
        long limit = options.MaxRingBytes;
        long ceiling = Limits.MaxLockedBytes - Control.Capacity;

        if (limit <= 0 || limit > ceiling)
            throw new InvalidOperationException(
                $"[PLATFORM] - {Key}:MaxRingBytes must be between 1 and {ceiling:N0} " +
                $"(the {Limits.MaxLockedBytes:N0}-byte lock budget minus the directory), got {limit:N0}.");

        // ---- instruments ----
        int instruments;
        string instrumentSource;

        if (options.MaxInstruments > 0)
        {
            instruments = options.MaxInstruments;
            instrumentSource = "configured";
        }
        else
        {
            instruments = InstrumentBound(chains);
            instrumentSource = "derived from OptionChains";
        }

        // ---- payload per slot ----
        int bytesPerInstrument = BytesPerInstrument(mode);
        int payload;
        string payloadSource;

        if (options.MaxPayloadBytes > 0)
        {
            if (options.MaxPayloadBytes < MinPayloadBytes)
                throw new InvalidOperationException(
                    $"[PLATFORM] - {Key}:MaxPayloadBytes must be at least {MinPayloadBytes}, got {options.MaxPayloadBytes}.");

            payload = RoundUpToCacheLine(options.MaxPayloadBytes);
            payloadSource = "configured";
        }
        else
        {
            if (instruments <= 0)
                throw new InvalidOperationException(
                    $"[PLATFORM] - Cannot size the market data region: no instruments in OptionChains. " +
                    $"Set {Key}:MaxInstruments or {Key}:MaxPayloadBytes.");

            double wanted = Math.Ceiling(instruments * (double)bytesPerInstrument * PayloadHeadroom);

            if (wanted > int.MaxValue / 2)
                throw new InvalidOperationException(
                    $"[PLATFORM] - {instruments:N0} instruments need a {wanted:N0}-byte slot, which is too large.");

            payload = RoundUpToCacheLine(Math.Max((int)wanted, MinPayloadBytes));
            payloadSource = $"{instruments:N0} x {bytesPerInstrument} B x {PayloadHeadroom}";
        }

        // ---- does it fit the ceiling? ----
        if (Rough(payload, slots) > limit)
            throw TooBig(payload, slots, limit);

        var region = new RegionConfig(name, slots, payload, RegionKind.UpstoxMarketDataV3, instruments);
        int capacity = region.Capacity;           // exact, page-aligned

        if (capacity > limit)
            throw TooBig(payload, slots, limit);

        string summary =
            $"[PLATFORM] - Market data region \"{name}\": {instruments:N0} instruments ({instrumentSource}), " +
            $"mode {mode}, {payload:N0} B/slot ({payloadSource}) x {slots} slots " +
            $"= {Mib(capacity)} of {Mib(limit)} limit.";

        return (region, summary);
    }

    private static int RoundUpToCacheLine(int bytes) =>
        checked((bytes + Protocol.CacheLineSize - 1) / Protocol.CacheLineSize * Protocol.CacheLineSize);

    // Ring size before page alignment; enough to compare against the ceiling.
    private static long Rough(int payload, int slots) =>
        Region.HeaderSize + (long)(Region.SlotHeaderSize + payload) * slots;

    private static string Mib(long bytes) => $"{bytes / 1048576.0:F1} MiB";

    private static InvalidOperationException TooBig(int payload, int slots, long limit)
    {
        int fit = slots;

        while (fit > MinSlots && Rough(payload, fit) > limit)
            fit >>= 1;

        string hint = Rough(payload, fit) <= limit
            ? $"SlotCount {fit} would fit ({Mib(Rough(payload, fit))})"
            : "even the minimum slot count does not fit; raise MaxRingBytes or lower MaxInstruments/MaxPayloadBytes";

        return new InvalidOperationException(
            $"[PLATFORM] - {Key} needs {Mib(Rough(payload, slots))} ({slots} slots x {payload:N0} B) " +
            $"but MaxRingBytes is {Mib(limit)}: {hint}.");
    }
}