namespace CoreX.Gateway.Brokers;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Strict),
    JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(UpstoxProfileInfo))]
[JsonSerializable(typeof(UpstoxProfileInfo.UserData))]
[JsonSerializable(typeof(UpstoxOptionContracts))]
[JsonSerializable(typeof(UpstoxOptionContracts.Contract))]
[JsonSerializable(typeof(UpstoxMarketQuoteResponse))]
internal partial class UpstoxResponseJsonContext : JsonSerializerContext
{
}

internal sealed record UpstoxProfileInfo(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] UpstoxProfileInfo.UserData Data
)
{
    internal sealed record UserData(
        [property: JsonPropertyName("email")] string Email,
        [property: JsonPropertyName("exchanges")] string[] Exchanges,
        [property: JsonPropertyName("products")] string[] Products,
        [property: JsonPropertyName("broker")] string Broker,
        [property: JsonPropertyName("user_id")] string UserId,
        [property: JsonPropertyName("user_name")] string Username,
        [property: JsonPropertyName("order_types")] string[] OrderTypes,
        [property: JsonPropertyName("user_type")] string UserType,
        [property: JsonPropertyName("poa")] bool? Poa,
        [property: JsonPropertyName("ddpi")] bool IsDdpiActivated,
        [property: JsonPropertyName("is_active")] bool IsActive
    );
}

internal sealed record UpstoxOptionContracts(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] List<UpstoxOptionContracts.Contract> Contracts
)
{
    [property: JsonPropertyName("saved_at")]
    public DateTimeOffset SavedAt { get; set; } = Time.GetTime().GetLocalNow();

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record Contract(
        [property: JsonPropertyName("instrument_key")] string InstrumentKey,
        [property: JsonPropertyName("expiry")] DateOnly Expiry,
        [property: JsonPropertyName("weekly")] bool IsWeekly,
        [property: JsonPropertyName("instrument_type")] string InstrumentType,
        [property: JsonPropertyName("strike_price")] double StrikePrice
    );
}

internal sealed record UpstoxMarketQuoteResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] Dictionary<string, UpstoxMarketQuoteResponse.InstrumentQuote> InstrumentData
)
{
    internal sealed record InstrumentQuote(
        [property: JsonPropertyName("instrument_token")] string InstrumentToken,
        [property: JsonPropertyName("ohlc")] OhlcData? Ohlc = null,
        [property: JsonPropertyName("depth")] DepthData? Depth = null,
        [property: JsonPropertyName("timestamp")] string? Timestamp = null,
        [property: JsonPropertyName("symbol")] string? Symbol = null,
        [property: JsonPropertyName("last_price")] double? Ltp = null,
        [property: JsonPropertyName("volume")] long? Volume = null,
        [property: JsonPropertyName("average_price")] double? AvgPrice = null,
        [property: JsonPropertyName("oi")] double? Oi = null,
        [property: JsonPropertyName("net_change")] double? Change = null,
        [property: JsonPropertyName("total_buy_quantity")] double? TotalBuyQty = null,
        [property: JsonPropertyName("total_sell_quantity")] double? TotalSellQty = null,
        [property: JsonPropertyName("lower_circuit_limit")] double? LowerCircuit = null,
        [property: JsonPropertyName("upper_circuit_limit")] double? UpperCircuit = null,
        [property: JsonPropertyName("last_trade_time"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long? LastTradedTime = null,
        [property: JsonPropertyName("oi_day_high")] double? OiDayHigh = null,
        [property: JsonPropertyName("oi_day_low")] double? OiDayLow = null,
        [property: JsonPropertyName("prev_close_price")] double? PrevClose = null,
        [property: JsonPropertyName("year_high")] double? YearHigh = null,
        [property: JsonPropertyName("year_low")] double? YearLow = null,
        [property: JsonPropertyName("previous_oi")] double? PrevOi = null,
        [property: JsonPropertyName("indicative_equilibrium_price")] double? IEP = null,
        [property: JsonPropertyName("reference_price")] double? ReferencePrice = null,
        [property: JsonPropertyName("indicative_equilibrium_quantity")] int? IEQ = null,
        [property: JsonPropertyName("indicative_imbalance_quantity_total")] int? IIQT = null,
        [property: JsonPropertyName("indicative_imbalance_quantity_market")] int? IIQM = null,
        [property: JsonPropertyName("cas_eligible")] bool? CasEligible = null
    );

    internal sealed record OhlcData(
        [property: JsonPropertyName("open")] double? Open = null,
        [property: JsonPropertyName("high")] double? High = null,
        [property: JsonPropertyName("low")] double? Low = null,
        [property: JsonPropertyName("close")] double? Close = null,
        [property: JsonPropertyName("volume")] long? Volume = null,
        [property: JsonPropertyName("ts")] long? TimeStamp = null
    );

    internal sealed record DepthData(
        [property: JsonPropertyName("buy")] OrderBookEntry[]? Buy = null,
        [property: JsonPropertyName("sell")] OrderBookEntry[]? Sell = null
    );

    internal sealed record OrderBookEntry(
        [property: JsonPropertyName("quantity")] int Quantity,
        [property: JsonPropertyName("price")] double Price,
        [property: JsonPropertyName("orders")] int Orders
    );
}

internal sealed class UpstoxOptionsWindow
{
    internal readonly record struct Strike(double StrikePrice, string? CE, string? PE);

    private readonly Strike[] _strikes;

    public string UnderlyingInstrument { get; }
    public DateOnly Expiry { get; }
    public int Window { get; }
    public UpstoxWSFeedV3.Mode Mode { get; }

    public int AtmIndex { get; private set; }
    
    public double AtmStrike =>_strikes[AtmIndex].StrikePrice;
    public int Start => Math.Max(0, AtmIndex - Window);
    public int End => AtmIndex + Math.Min(Window, _strikes.Length - 1 - AtmIndex);
    public int TotalStrikes => _strikes.Length;
    public int StrikeCount => End - Start + 1;
    public ReadOnlySpan<Strike> ActiveStrikes => _strikes.AsSpan(Start, StrikeCount);

    public UpstoxOptionsWindow(
        string underLyingInstrumentKey,
        DateOnly expiry,
        IEnumerable<UpstoxOptionContracts.Contract> contracts,
        double spotPrice,
        int window,
        UpstoxWSFeedV3.Mode mode = UpstoxWSFeedV3.Mode.full
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(window);

        UnderlyingInstrument = underLyingInstrumentKey;
        Expiry = expiry;
        Window = window;
        Mode = mode;

        _strikes = contracts
            .GroupBy(x => x.StrikePrice)
            .OrderBy(x => x.Key)
            .Select(x => new Strike(
                x.Key,
                x.SingleOrDefault(c => c.InstrumentType == "CE")?.InstrumentKey,
                x.SingleOrDefault(c => c.InstrumentType == "PE")?.InstrumentKey
            )).ToArray();

        if (_strikes.Length == 0)
            throw new ArgumentException("[PLATFORM] - Option catalogue cannot be empty.", nameof(contracts));

        AtmIndex = FindAtmIndex(spotPrice);
    }

    public int Count
    {
        get
        {
            int count = 0;

            foreach (ref readonly var strike in ActiveStrikes)
            {
                if (strike.CE is not null) count++;
                if (strike.PE is not null) count++;
            }

            return count;
        }
    }

    public (ReadOnlyMemory<Strike> Entering, ReadOnlyMemory<Strike> Leaving) UpdateWindow(double spotPrice)
    {
        int newAtmIndex = FindAtmIndex(spotPrice);

        if (newAtmIndex == AtmIndex) return default;

        int oldStart = Start;
        int oldEnd = End;
        int oldAtmIndex = AtmIndex;

        AtmIndex = newAtmIndex;

        int newStart = Start;
        int newEnd = End;

        if (newAtmIndex > oldAtmIndex)
        {
            // Window shifted right
            int leavingEnd = Math.Min(newStart, oldEnd + 1);
            int enteringStart = Math.Max(oldEnd + 1, newStart);

            return (
                _strikes.AsMemory(enteringStart, newEnd - enteringStart + 1),
                _strikes.AsMemory(oldStart, leavingEnd - oldStart)
            );
        }
        else
        {
            // Window shifted left
            int enteringEnd = Math.Min(oldStart, newEnd + 1);
            int leavingStart = Math.Max(newEnd + 1, oldStart);

            return (
                _strikes.AsMemory(newStart, enteringEnd - newStart),
                _strikes.AsMemory(leavingStart, oldEnd - leavingStart + 1)
            );
        }
    }

    private int FindAtmIndex(double spotPrice)
    {
        if (!double.IsFinite(spotPrice) || spotPrice <= 0)
            throw new ArgumentOutOfRangeException(nameof(spotPrice));

        int low = 0;
        int high = _strikes.Length;

        while (low < high)
        {
            int mid = low + (high - low) / 2;

            if (_strikes[mid].StrikePrice < spotPrice)
                low = mid + 1;
            else
                high = mid;
        }

        int lower = Math.Max(0, low - 1);
        int upper = Math.Min(_strikes.Length - 1, low);

        return Math.Abs(_strikes[lower].StrikePrice - spotPrice)
            <= Math.Abs(_strikes[upper].StrikePrice - spotPrice)
                ? lower
                : upper;
    }

    public string[] GetInstrumentKeys()
    {
        string[] keys = new string[Count];

        int index = 0;

        foreach (ref readonly var strike in ActiveStrikes)
        {
            if (strike.CE is not null) keys[index++] = strike.CE;
            if (strike.PE is not null) keys[index++] = strike.PE;
        }

        return keys;
    }
}