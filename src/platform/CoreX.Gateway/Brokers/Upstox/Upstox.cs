namespace CoreX.Gateway.Brokers;

internal class Upstox(
    HttpClient httpClient,
    IBrokerAuthenticator brokerAuthenticator,
    IOptions<BrokerOptions> brokerConfig,
    SpscRingBuffer memoryBuffer,
    ILogger<Upstox> logger) : IBroker
{
    private readonly BrokerOptions _brokerOptions = brokerConfig.Value;
    private static readonly string _upstoxCachePath = Path.Combine(Fs.CachePath, "upstox");
    private readonly HttpClient _httpclient = httpClient;
    private Session? _session;
    private UpstoxProfileInfo? _profileInfo;

    // ---------- ACCOUNT RELATED --------------------------------------------------
    public async Task LoginAsync(CancellationToken cancellationToken = default)
    {
        var (statusCode, profile) = await TryGetProfileInfoAsync(cancellationToken);

        if (statusCode == HttpStatusCode.OK && profile is not null)
        {
            _profileInfo = profile;
        }
        else
        {
            if (statusCode is not null && statusCode != HttpStatusCode.Unauthorized)
            {
                throw new HttpRequestException($"[PLATFORM] - Failed to retrieve Upstox profile. HTTP {(int)statusCode}", null, statusCode);
            }

            await brokerAuthenticator.AuthenticateAsync(cancellationToken);
            var (newStatusCode, newProfile) = await TryGetProfileInfoAsync(cancellationToken);

            if (newStatusCode != HttpStatusCode.OK || newProfile is null)
            {
                throw new InvalidOperationException(
                    "[PLATFORM] - Failed to validate newly acquired Upstox token");
            }
            _profileInfo = newProfile;
        }

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("[PLATFORM] - Logged in as {Username}", _profileInfo.Data.Username);
        }
    }

    private async Task<(HttpStatusCode? StatusCode, UpstoxProfileInfo? Profile)> TryGetProfileInfoAsync(CancellationToken cancellationToken = default)
    {
        _session = await CacheHandler.ReadSessionAsync(cancellationToken);

        if (_session is null)
            return (null, null);

        _httpclient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _session.Value.Token);

        using var response = await _httpclient.GetAsync(_brokerOptions.Endpoints.UserProfile, cancellationToken);

        if (!response.IsSuccessStatusCode)
            return (response.StatusCode, null);

        var profile = await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxProfileInfo, cancellationToken)
            ?? throw new JsonException("[PLATFORM] - Upstox returned an empty/invalid profile response");

        if (!profile.Data.IsActive)
        {
            throw new InvalidOperationException("[PLATFORM] - Your upstox account is not active");
        }
        else if (!profile.Data.Exchanges.Contains("NSE")
            || !profile.Data.Exchanges.Contains("BSE")
            || !profile.Data.Exchanges.Contains("NFO")
            || !profile.Data.Exchanges.Contains("BFO")
            )
        {
            throw new InvalidOperationException("[PLATFORM] - Your upstox account lacks one of the listed exchanges\n\tNSE, BSE, NFO, BFO\n\tBefore proceeding please ensure this segments are enabled in your upstox account");
        }
        else if (!profile.Data.Products.Contains("D")
            || !profile.Data.Products.Contains("I")
            || !profile.Data.Products.Contains("CO")
            || !profile.Data.Products.Contains("OCO"))
        {
            throw new InvalidOperationException("[PLATFORM] - Your upstox account lacks one of the listed products\n\tDelivery, Cover Order, Intraday, OCO\n\tBefore proceeding please ensure this products are enabled in your upstox account");
        }
        else if (!profile.Data.OrderTypes.Contains("MARKET")
            || !profile.Data.OrderTypes.Contains("LIMIT")
            || !profile.Data.OrderTypes.Contains("SL")
            || !profile.Data.OrderTypes.Contains("SL-M"))
        {
            throw new InvalidOperationException("[PLATFORM] - Your upstox account lacks one of the listed order types\n\tMARKET, LIMIT, SL, SL-M\n\tBefore proceeding please ensure this order types are enabled in your upstox account");
        }

        return (response.StatusCode, profile);
    }

    private async Task<Dictionary<string, UpstoxOptionContracts>> GetOptionInstrumentsAsync(CancellationToken cancellationToken = default)
    {
        Dictionary<string, UpstoxOptionContracts> indexInstruments = new(StringComparer.Ordinal);

        foreach (string index in _brokerOptions.OptionChains.Keys)
        {
            string cacheName = index.Replace("|", "-").Replace(" ", "");
            string path = Path.Combine(_upstoxCachePath, $"{cacheName}.option-contracts.json");

            var instruments = await TryReadFreshCacheAsync(path, cancellationToken);

            if (instruments is null)
            {
                var uriBuilder = new UriBuilder(_httpclient.BaseAddress!)
                {
                    Path = _brokerOptions.Endpoints.OptionContracts,
                    Query = $"instrument_key={Uri.EscapeDataString(index)}"
                };

                logger.LogDebug("[PLATFORM] - Getting upstox option contracts for {InstrumentKey}", index);

                using var response = await _httpclient.GetAsync(uriBuilder.Uri, cancellationToken);
                response.EnsureSuccessStatusCode();

                string json = await response.Content.ReadAsStringAsync(cancellationToken);

                instruments = JsonSerializer.Deserialize(json, UpstoxResponseJsonContext.Default.UpstoxOptionContracts)
                    ?? throw new JsonException("[PLATFORM] - Invalid option contract response");

                await JsonHandler.WriteRawAsync(path, json, cancellationToken);

                logger.LogDebug(
                    "[PLATFORM] - Retrieved {Count} option contracts for {InstrumentKey}",
                    instruments.Contracts.Count,
                    index
                );
            }
            indexInstruments.Add(index, instruments);
        }
        return indexInstruments;
    }

    private async Task<UpstoxOptionContracts?> TryReadFreshCacheAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path) || !DateOnly.FromDateTime(File.GetLastWriteTime(path)).IsSameDay())
            return null;

        string? json = await JsonHandler.ReadRawAsync(path, cancellationToken);
        if (json is null) return null;

        try
        {
            return JsonSerializer.Deserialize(json, UpstoxResponseJsonContext.Default.UpstoxOptionContracts);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "[PLATFORM] - Discarding corrupt option-contract cache at {Path}", path);
            return null;
        }
    }

    private async Task<Dictionary<string, List<UpstoxOptionsWindow>>> GetOptionWindowsAsync(
        IReadOnlyDictionary<string, double> spotPrices,
        CancellationToken cancellationToken = default)
    {
        var instruments = await GetOptionInstrumentsAsync(cancellationToken);

        Dictionary<string, List<UpstoxOptionsWindow>> optionWindows =
            new(StringComparer.Ordinal);

        string[] weekly = ["current_week", "next_week", "far_week"];
        string[] monthly = ["current_month", "next_month", "far_month"];

        foreach (var (underlying, config) in _brokerOptions.OptionChains)
        {
            var contracts = instruments[underlying];
            double spotPrice = spotPrices[underlying];

            var contractsByExpiry = contracts.Contracts.ToLookup(x => x.Expiry);
            var expiryGroups = contractsByExpiry.OrderBy(x => x.Key).ToArray();

            Dictionary<string, DateOnly> expiryMap =
                new(StringComparer.OrdinalIgnoreCase);

            var weeklyDates = expiryGroups
                .Where(group => group.Any(contract => contract.IsWeekly))
                .Select(group => group.Key);

            var monthlyDates = expiryGroups
                .Where(group => group.Any(contract => !contract.IsWeekly))
                .Select(group => group.Key);

            foreach (var (key, date) in weekly.Zip(weeklyDates))
                expiryMap.Add(key, date);

            foreach (var (key, date) in monthly.Zip(monthlyDates))
                expiryMap.Add(key, date);

            var selectedExpiries = config.Expiry
                .Select(x => expiryMap[x])
                .Distinct();

            List<UpstoxOptionsWindow> windows = [];

            foreach (DateOnly expiry in selectedExpiries)
            {
                windows.Add(new UpstoxOptionsWindow(
                    underlying,
                    expiry,
                    contractsByExpiry[expiry],
                    spotPrice,
                    config.Window));
            }

            optionWindows.Add(underlying, windows);

            logger.LogDebug("[PLATFORM] - {Underlying}: {Count} expiry window(s)", underlying, windows.Count);
        }

        return optionWindows;
    }

    public async Task StreamMarketDataAsync(CancellationToken cancellationToken = default)
    {
        using var stream = new UpstoxDataStreams(_httpclient, _brokerOptions, logger);
        var quotes = await stream.GetQuoteAsync(_brokerOptions.OptionChains.Keys.ToArray(), cancellationToken);

        var spotPrices = quotes.InstrumentData.Values.ToDictionary(
            x => x.InstrumentToken,
            x => x.Ltp ?? throw new InvalidOperationException($"[PLATFORM] - Missing LTP for {x.InstrumentToken}"),
            StringComparer.Ordinal);

        var optionWindows = await GetOptionWindowsAsync(spotPrices, cancellationToken);

        await stream.OptionChainWsStream(optionWindows, memoryBuffer, cancellationToken);
    }
}
