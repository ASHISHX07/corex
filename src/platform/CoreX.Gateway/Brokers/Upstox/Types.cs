namespace CoreX.Gateway.Brokers;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Strict)]
[JsonSerializable(typeof(UpstoxProfileInfo))]
[JsonSerializable(typeof(UpstoxOptionContracts))]
[JsonSerializable(typeof(UpstoxMarketQuoteResponse))]
[JsonSerializable(typeof(UpstoxLtpResponse))]
[JsonSerializable(typeof(UpstoxGetFundsAndMarginV3Response))]
[JsonSerializable(typeof(UpstoxStaticIpsResponse))]
internal partial class UpstoxResponseJsonContext : JsonSerializerContext
{
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record UpstoxProfileInfo(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] UpstoxProfileInfo.UserData Data
)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record UpstoxOptionContracts(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] List<UpstoxOptionContracts.Contract> Contracts
)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record Contract(
        [property: JsonPropertyName("instrument_key")] string InstrumentKey,
        [property: JsonPropertyName("expiry")] DateOnly Expiry,
        [property: JsonPropertyName("weekly")] bool IsWeekly,
        [property: JsonPropertyName("instrument_type")] string InstrumentType,
        [property: JsonPropertyName("strike_price")] double StrikePrice
    );
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record UpstoxMarketQuoteResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] Dictionary<string, UpstoxMarketQuoteResponse.InstrumentQuote> InstrumentData
)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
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

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record OhlcData(
        [property: JsonPropertyName("open")] double? Open = null,
        [property: JsonPropertyName("high")] double? High = null,
        [property: JsonPropertyName("low")] double? Low = null,
        [property: JsonPropertyName("close")] double? Close = null,
        [property: JsonPropertyName("volume")] long? Volume = null,
        [property: JsonPropertyName("ts")] long? Timestamp = null
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record DepthData(
        [property: JsonPropertyName("buy")] OrderBookEntry[]? Buy = null,
        [property: JsonPropertyName("sell")] OrderBookEntry[]? Sell = null
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record OrderBookEntry(
        [property: JsonPropertyName("quantity")] int Quantity,
        [property: JsonPropertyName("price")] double Price,
        [property: JsonPropertyName("orders")] int Orders
    );
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record UpstoxLtpResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] Dictionary<string, UpstoxLtpResponse.LtpcData> Data
)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record LtpcData(
        [property: JsonPropertyName("last_price")] double Ltp,
        [property: JsonPropertyName("instrument_token")] string InstrumentKey,
        [property: JsonPropertyName("ltq")] int Ltq,
        [property: JsonPropertyName("volume")] long Volume,
        [property: JsonPropertyName("cp")] float Cp
    );
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed record UpstoxGetFundsAndMarginV3Response(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] UpstoxGetFundsAndMarginV3Response.FundsAndMargin Data
)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record FundsAndMargin(
        [property: JsonPropertyName("available_to_trade")] AvailableToTrade AvailableToTrade,
        [property: JsonPropertyName("unavailable_to_trade")] UnavailableToTrade UnavailableToTrade
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record AvailableToTrade(
        [property: JsonPropertyName("total")] double Total,
        [property: JsonPropertyName("cash_available_to_trade")] CashAvailableToTrade CashAvailableToTrade,
        [property: JsonPropertyName("pledge_available_to_trade")] PledgeAvailableToTrade PledgeAvailableToTrade
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record CashAvailableToTrade(
        [property: JsonPropertyName("total")] double Total,
        [property: JsonPropertyName("cash")] CashBalance Cash,
        [property: JsonPropertyName("margin_used")] CashMarginUsed MarginUsed
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record CashBalance(
        [property: JsonPropertyName("opening_balance")] double OpeningBalance,
        [property: JsonPropertyName("added_today")] double AddedToday,
        [property: JsonPropertyName("withdrawn_today")] double WithdrawnToday,
        [property: JsonPropertyName("amount_from_stock_sale")] double AmountFromStockSale,
        [property: JsonPropertyName("unpaid_charges")] double UnpaidCharges
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record CashMarginUsed(
        [property: JsonPropertyName("total")] double Total,
        [property: JsonPropertyName("mtf")] double Mtf,
        [property: JsonPropertyName("loss")] Loss Loss,
        [property: JsonPropertyName("span_exposure")] double SpanExposure,
        [property: JsonPropertyName("cash_margin_var_elm")] double CashMarginVarElm,
        [property: JsonPropertyName("premium_present")] double PremiumPresent,
        [property: JsonPropertyName("delivery_margin")] DeliveryMargin DeliveryMargin
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record Loss(
        [property: JsonPropertyName("total")] double Total,
        [property: JsonPropertyName("realised")] double Realised,
        [property: JsonPropertyName("unrealised")] double UnRealised
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record PledgeAvailableToTrade(
        [property: JsonPropertyName("margin_from_pledge")] MarginFromPledge MarginFromPledge,
        [property: JsonPropertyName("margin_used")] PledgeMarginUsed MarginUsed
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record MarginFromPledge(
        [property: JsonPropertyName("total")] double Total,
        [property: JsonPropertyName("equity")] double Equity,
        [property: JsonPropertyName("mutual_funds")] double MutualFunds
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record PledgeMarginUsed(
        [property: JsonPropertyName("total")] double Total,
        [property: JsonPropertyName("mtf")] double Mtf,
        [property: JsonPropertyName("span_exposure")] double SpanExposure,
        [property: JsonPropertyName("cash_margin_var_elm")] double CashMarginVarElm,
        [property: JsonPropertyName("premium_present")] double PremiumPresent,
        [property: JsonPropertyName("delivery_margin")] DeliveryMargin DeliveryMargin
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record DeliveryMargin(
        [property: JsonPropertyName("total")] double Total,
        [property: JsonPropertyName("equity")] double Equity,
        [property: JsonPropertyName("fo_settlement")] double FoSettlement
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record UnavailableToTrade(
        [property: JsonPropertyName("cash_unavailable_to_trade")] CashUnavailableToTrade CashUnavailableToTrade,
        [property: JsonPropertyName("pledge_unavailable_to_trade")] PledgeUnavailableToTrade PledgeUnavailableToTrade
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record CashUnavailableToTrade(
        [property: JsonPropertyName("unsettled_profit")] UnsettledProfit UnsettledProfit
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record UnsettledProfit(
        [property: JsonPropertyName("todays_profit")] double TodaysProfit,
        [property: JsonPropertyName("previous_days")] double PreviousDays
    );

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record PledgeUnavailableToTrade(
        [property: JsonPropertyName("equity")] double Equity,
        [property: JsonPropertyName("mutual_funds")] double MutualFunds
    );
}

internal sealed class UpstoxOptionsWindow
{
    internal readonly record struct Strike(double StrikePrice, string? CE, string? PE);
    private readonly Strike[] _strikes;

    // ---------- METADATA ----------
    public string UnderlyingInstrument { get; }
    public DateOnly Expiry { get; }
    public int Window { get; }

    // ---------- ATM STATE ----------
    public int AtmIndex { get; private set; }
    public double LowerBoundary => AtmIndex == 0 ? double.NegativeInfinity : MidPoint(AtmIndex - 1);
    public double UpperBoundary => AtmIndex == _strikes.Length - 1 ? double.PositiveInfinity : MidPoint(AtmIndex);

    // ---------- WINDOW STATE ----------
    public int Start => Math.Max(0, AtmIndex - Window);
    public int End => AtmIndex + Math.Min(Window, _strikes.Length - 1 - AtmIndex) + 1;
    public int TotalStrikes => _strikes.Length;
    public int StrikeCount => End - Start;
    public ReadOnlySpan<Strike> ActiveStrikes => _strikes.AsSpan(Start, StrikeCount);

    public UpstoxOptionsWindow(
        string underlyingInstrumentKey,
        DateOnly expiry,
        IEnumerable<UpstoxOptionContracts.Contract> contracts,
        double spotPrice,
        int window)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(window);

        UnderlyingInstrument = underlyingInstrumentKey;
        Expiry = expiry;
        Window = window;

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

        foreach (ref readonly var strike in _strikes.AsSpan())
            if (!double.IsFinite(strike.StrikePrice) || strike.StrikePrice <= 0)
                throw new ArgumentException("[PLATFORM] - Invalid strike price in option catalogue.", nameof(contracts));

        AtmIndex = FindAtmIndex(spotPrice);
    }

    // ---------- WINDOW MANAGEMENT ----------
    public (ReadOnlyMemory<Strike> Entering, ReadOnlyMemory<Strike> Leaving) UpdateWindow(double spotPrice)
    {
        if (!double.IsFinite(spotPrice) || spotPrice <= 0)
            throw new ArgumentOutOfRangeException(nameof(spotPrice));

        if (spotPrice > LowerBoundary && spotPrice <= UpperBoundary)
            return default;

        int newAtmIndex = FindAtmIndex(spotPrice);

        if (newAtmIndex == AtmIndex)
            return default;

        int oldStart = Start;
        int oldEnd = End;

        bool movingRight = newAtmIndex > AtmIndex;

        AtmIndex = newAtmIndex;

        int start = Start;
        int end = End;

        ReadOnlyMemory<Strike> strikes = _strikes;

        if (movingRight)
        {
            return (
                strikes[Math.Max(oldEnd, start)..end],
                strikes[oldStart..Math.Min(start, oldEnd)]
            );
        }

        return (
            strikes[start..Math.Min(oldStart, end)],
            strikes[Math.Max(end, oldStart)..oldEnd]
        );
    }

    private double MidPoint(int left) =>
        (_strikes[left].StrikePrice + _strikes[left + 1].StrikePrice) * 0.5;

    private int FindAtmIndex(double spotPrice)
    {
        if (!double.IsFinite(spotPrice) || spotPrice <= 0)
            throw new ArgumentOutOfRangeException(nameof(spotPrice));

        int low = 0;
        int high = _strikes.Length - 1;

        while (low < high)
        {
            int mid = low + (high - low) / 2;

            if (_strikes[mid].StrikePrice < spotPrice)
                low = mid + 1;
            else high = mid;
        }
        if (low == 0)
            return 0;

        return spotPrice <= MidPoint(low - 1) ? low - 1 : low;
    }
}

internal sealed record UpstoxStaticIpsResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("data")] UpstoxStaticIpsResponse.UpstoxStaticIps Data
)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
    internal sealed record UpstoxStaticIps(
        [property: JsonPropertyName("primary_ip")] string? PrimaryIp = null,
        [property: JsonPropertyName("secondary_ip")] string? SecondaryIp = null,
        [property: JsonPropertyName("primary_ip_updated_at")] DateTime? PrimaryIpUpdatedAt = null,
        [property: JsonPropertyName("secondary_ip_updated_at")] DateTime? SecondaryIpUpdatedAt = null
    );
}