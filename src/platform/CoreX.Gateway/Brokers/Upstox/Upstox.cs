namespace CoreX.Gateway.Brokers;

internal class Upstox(
    HttpClient httpClient,
    IBrokerAuthenticator brokerAuthenticator,
    IOptions<BrokerOptions> brokerConfig,
    ILogger<Upstox> logger) : IBroker
{
    private readonly BrokerOptions _brokerOptions = brokerConfig.Value;
    private static string _upstoxCachePath = Path.Combine(Fs.CachePath, "upstox");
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
        await Stream(cancellationToken);
    }

    public async Task<(HttpStatusCode? StatusCode, UpstoxProfileInfo? Profile)> TryGetProfileInfoAsync(CancellationToken cancellationToken = default)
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

    public async Task<Dictionary<string, UpstoxOptionContracts>> GetOptionInstrumentsAsync(CancellationToken cancellationToken = default)
    {
        Dictionary<string, UpstoxOptionContracts> indexInstruments = new(StringComparer.Ordinal);

        foreach (string index in _brokerOptions.OptionChains.Keys)
        {
            string cacheName = index.Replace("|", "-").Replace(" ", "");
            string path = Path.Combine(_upstoxCachePath, $"{cacheName}.option-contracts.json");
            var instruments = await JsonHandler.ReadJsonAsync(path, UpstoxResponseJsonContext.Default.UpstoxOptionContracts, cancellationToken);

            if (instruments is null || !DateOnly.FromDateTime(instruments.SavedAt.LocalDateTime).IsSameDay())
            {
                var uriBuilder = new UriBuilder(_httpclient.BaseAddress!)
                {
                    Path = _brokerOptions.Endpoints.OptionContracts,
                    Query = $"instrument_key={Uri.EscapeDataString(index)}"
                };

                logger.LogInformation("[PLATFORM] - Getting upstox option contracts for {InstrumentKey}", index);

                using var response = await _httpclient.GetAsync(uriBuilder.Uri, cancellationToken);
                response.EnsureSuccessStatusCode();

                instruments = await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxOptionContracts, cancellationToken)
                    ?? throw new JsonException("[PLATFORM] - Invalid option contract response");

                await JsonHandler.WriteJsonAsync(path, instruments, UpstoxResponseJsonContext.Default.UpstoxOptionContracts, cancellationToken);

                logger.LogInformation(
                    "[PLATFORM] - Retrieved {Count} option contracts for {InstrumentKey}",
                    instruments.Contracts.Count,
                    index
                );
            }
            indexInstruments.Add(index, instruments);
        }

        return indexInstruments;
    }

    private static List<UpstoxOptionWindow> GetOptionWindows(
        string underlying,
        UpstoxOptionContracts contracts,
        string[] expiries,
        double spotPrice,
        int window)
    {
        if (!double.IsFinite(spotPrice) || spotPrice <= 0)
            throw new ArgumentOutOfRangeException(nameof(spotPrice));

        // Group contracts by expiry
        var contractsByExpiry = contracts.Contracts
            .ToLookup(x => x.Expiry);

        var expiryGroups = contractsByExpiry
            .OrderBy(x => x.Key)
            .ToArray();

        // Map relative expiries to actual dates
        string[] weekly  = [ "current_week", "next_week", "far_week" ];
        string[] monthly = [ "current_month", "next_month", "far_month" ];

        Dictionary<string, DateOnly> expiryMap = new(StringComparer.OrdinalIgnoreCase);

        if (contracts.Contracts.Any(x => x.IsWeekly))
        {
            foreach (var (key, date) in weekly.Zip(expiryGroups.Select(x => x.Key)))
                expiryMap.Add(key, date);
        }

        foreach (var (key, date) in monthly.Zip(expiryGroups.Where(x => x.Any(c => !c.IsWeekly)).Select(x => x.Key)))
            expiryMap.Add(key, date);

        
        // Resolve and deduplicate requested expiries
        var selectedExpiries = expiries
            .Select(x => expiryMap[x])
            .Distinct();

        List<UpstoxOptionWindow> windows = [];

        foreach (DateOnly expiry in selectedExpiries)
        {
            var expiryContracts = contractsByExpiry[expiry];

            // Get sorted, unique strikes
            var strikes = expiryContracts
                .Select(x => x.StrikePrice)
                .Distinct()
                .Order()
                .ToArray();

            // Locate the nearest ATM strike
            int atmIndex = Array.BinarySearch(strikes, spotPrice);

            if (atmIndex < 0)
            {
                int insertionIndex = ~atmIndex;

                int lower = Math.Max(0, insertionIndex - 1);
                int upper = Math.Min(strikes.Length - 1, insertionIndex);

                atmIndex = Math.Abs(strikes[lower] - spotPrice) <= Math.Abs(strikes[upper] - spotPrice) ? lower : upper;
            }
            
            double atmStrike = strikes[atmIndex];

            int start = Math.Max(0, atmIndex - window);
            int end = Math.Min(strikes.Length - 1, atmIndex + window);

            double lowerStrike = strikes[start];
            double upperStrike = strikes[end];

            var selectedContracts = expiryContracts
                .Where(x => x.StrikePrice >= lowerStrike && x.StrikePrice <= upperStrike).ToArray();

            windows.Add(new UpstoxOptionWindow(
                underlying,
                expiry,
                atmStrike,
                window,
                selectedContracts
            ));
        }

        return windows;   
    }

    public async Task Stream(CancellationToken cancellationToken = default)
    {
        var instruments = await GetOptionInstrumentsAsync(cancellationToken);
        var stream = new UpstoxDataStreams(_httpclient, _brokerOptions, logger);
        

        foreach (var (underlying, contracts) in instruments)
        {
            

            var config = _brokerOptions.OptionChains[underlying];

            double spotPrice = underlying switch
            {
                "NSE_INDEX|Nifty 50" => 26073.45,
                "NSE_INDEX|Nifty Bank" => 59823.15,
                _ => throw new InvalidOperationException("Unknown underlying")
            };

            var windows = GetOptionWindows(
                underlying,
                contracts,
                config.Expiry,
                spotPrice,
                config.Window);

            foreach (var optionWindow in windows)
            {
                Console.WriteLine(
                    $"{optionWindow.UnderlyingInstrumentKey} | " +
                    $"{optionWindow.Expiry:dd-MM-yyyy} | " +
                    $"ATM: {optionWindow.AtmStrike} | " +
                    $"Contracts: {optionWindow.Count}");
            }
        }

        // await stream.TestWsAsync(cancellationToken);

        // await stream.QuoteStreamAsync(["NSE_FO|76396"], cancellationToken);        
    }
}
