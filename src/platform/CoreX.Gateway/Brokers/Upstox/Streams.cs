namespace CoreX.Gateway.Brokers;

internal class UpstoxDataStreams(HttpClient httpClient, BrokerOptions brokerConfig, ILogger<Upstox> logger) : IDisposable
{
    private UpstoxWSFeedV3 UpstoxWsClient = new(httpClient, brokerConfig, logger);

    public async Task<UpstoxMarketQuoteResponse> GetQuoteAsync(string[] instruments, CancellationToken cancellationToken = default)
    {
        if (instruments.Length is < 1 or > 500)
            throw new ArgumentException("Upstox quotes require between 1 and 500 instruments per request.", nameof(instruments));

        string keys = string.Join(",", instruments.Select(Uri.EscapeDataString));
        string query = $"instrument_key={keys}";

        UriBuilder uriBuilder = new(brokerConfig.BaseUri)
        {
            Path = brokerConfig.Endpoints.GetQuotes,
            Query = query
        };

        using var response = await httpClient.GetAsync(uriBuilder.Uri, cancellationToken);
        response.EnsureSuccessStatusCode();

        var quote = await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxMarketQuoteResponse, cancellationToken)
            ?? throw new JsonException("[PLATFORM] - Failed to deserialize upstox market quote.");

        return quote;
    }

    public async Task QuoteStreamAsync(string[] instruments, CancellationToken cancellationToken = default)
    {
        if (instruments.Length is < 1 or > 500)
            throw new ArgumentException("Upstox quotes require between 1 and 500 instruments per request.", nameof(instruments));

        string keys = string.Join(",", instruments.Select(Uri.EscapeDataString));
        string query = $"instrument_key={keys}";

        UriBuilder uriBuilder = new(brokerConfig.BaseUri)
        {
            Path = brokerConfig.Endpoints.GetQuotes,
            Query = query
        };

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(brokerConfig.ApiPollIntervalMs));
        do
        {
            using var response = await httpClient.GetAsync(uriBuilder.Uri, cancellationToken);
            response.EnsureSuccessStatusCode();

            var quote = await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxMarketQuoteResponse, cancellationToken);
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    public async IAsyncEnumerable<UpstoxLtpResponse> LtpStreamAsync(
        string[] instruments,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (instruments.Length is < 1 or > 500)
            throw new ArgumentException("Upstox quotes require between 1 and 500 instruments per request.", nameof(instruments));

        string keys = string.Join(",", instruments.Select(Uri.EscapeDataString));
        string query = $"instrument_key={keys}";

        Uri uri = new UriBuilder(brokerConfig.BaseUri)
        {
            Path = brokerConfig.Endpoints.GetLtpQuotes,
            Query = query
        }.Uri;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(brokerConfig.ApiPollIntervalMs));

        do
        {
            UpstoxLtpResponse quotes;

            using (var response = await httpClient.GetAsync(uri, cancellationToken))
            {
                response.EnsureSuccessStatusCode();

                quotes = await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxLtpResponse, cancellationToken) ??
                    throw new JsonException("[PLATFORM] - Invalid LTP response.");
            }
            yield return quotes;
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    public async Task OptionChainPollStream(CancellationToken cancellationToken = default)
    {
        throw new NotImplementedException();
    }

    public async Task OptionChainWsStream(
        IReadOnlyDictionary<string, List<UpstoxOptionsWindow>> optionWindows,
        CancellationToken cancellationToken = default)
    {
        RegionConfig config = new("CoreX-Upstox-MarketData", SlotCount: 32, MaxPayloadBytes: 512 * 1024);
        MemoryLimits.ConfigureMemoryLockBudget((nuint)MemoryDirectory.Capacity + (nuint)config.Capacity);

        using var directory = new SharedMemory("CoreX-Directory", MemoryDirectory.Capacity);
        using var shared = new SharedMemory(config.Name, config.Capacity);

        var producer = new SpscRingProducer(shared, config);

        MemoryDirectory.Publish(directory, [config]);

        Console.WriteLine("Memory ready. Start C++ and press Enter.");
        Console.ReadLine();

        cancellationToken.ThrowIfCancellationRequested();

        var windows = optionWindows.Values.SelectMany(x => x).ToArray();
        int capacity = optionWindows.Count;

        foreach (var window in windows)
            capacity += window.StrikeCount * 2;

        List<string> instruments = new(capacity);

        while (!cancellationToken.IsCancellationRequested)
        {
            instruments.Clear();
            instruments.AddRange(optionWindows.Keys);

            foreach (var window in windows)
            {
                foreach (ref readonly var strike in window.ActiveStrikes)
                {
                    if (strike.CE is not null)
                        instruments.Add(strike.CE);

                    if (strike.PE is not null)
                        instruments.Add(strike.PE);
                }
            }

            try
            {
                await UpstoxWsClient.ConnectAsync(cancellationToken);
                await UpstoxWsClient.SubscribeAsync(instruments, UpstoxWSFeedV3.Mode.full, cancellationToken);

                using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task receiveTask = ReceiveAsync(session.Token);
                Task optionManagementTask = ManageOptionWindowsAsync(optionWindows, session.Token);
                Task completed = await Task.WhenAny(receiveTask, optionManagementTask);

                session.Cancel();

                try
                {
                    await Task.WhenAll(receiveTask, optionManagementTask);
                }
                catch (OperationCanceledException)
                    when (completed.IsCompletedSuccessfully && !cancellationToken.IsCancellationRequested)
                {
                }
            }
            catch (WebSocketException ex)
            {
                logger.LogWarning(ex, "[PLATFORM] - WEBSOCKET connection failed.");
            }
            catch (HttpRequestException ex)
                when (ex.StatusCode is null or
                    HttpStatusCode.RequestTimeout or
                    HttpStatusCode.TooManyRequests ||
                    (int)ex.StatusCode >= 500)
            {
                logger.LogWarning(ex, "[PLATFORM] - Temporary HTTP failure.");
            }
            finally
            {
                UpstoxWsClient.Abort();
            }

            cancellationToken.ThrowIfCancellationRequested();

            logger.LogInformation("[PLATFORM] - Reconnecting Upstox feed...");

            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }

        async Task ReceiveAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                if (!producer.TryReserve(out Memory<byte> destination))
                {
                    long start = Stopwatch.GetTimestamp();

                    do
                    {
                        token.ThrowIfCancellationRequested();

                        if (Stopwatch.GetElapsedTime(start) >=TimeSpan.FromSeconds(1))
                        {
                            throw new TimeoutException(
                                "[PLATFORM] - Market data ring is full.");
                        }

                        await Task.Delay(1, token);
                    }
                    while (!producer.TryReserve(out destination));
                    try
                    {
                        int? length = await UpstoxWsClient.ReceiveAsync(
                            destination, token);

                        if (length is null)
                        {
                            producer.CancelReservation();
                            return;
                        }

                        producer.Publish(length.Value);
                    }
                    catch
                    {
                        producer.CancelReservation();
                        throw;
                    }
                }
            }
        }
    }

    private async Task ManageOptionWindowsAsync(
        IReadOnlyDictionary<string, List<UpstoxOptionsWindow>> optionWindows,
        CancellationToken cancellationToken = default)
    {
        string[] underlyings = optionWindows.Keys.ToArray();

        List<string> subscribe = [];
        List<string> unsubscribe = [];

        await foreach (var quotes in LtpStreamAsync(
            underlyings, cancellationToken))
        {
            subscribe.Clear();
            unsubscribe.Clear();

            foreach (var quote in quotes.Data.Values)
            {
                if (!double.IsFinite(quote.Ltp) || quote.Ltp <= 0)
                    continue;

                if (!optionWindows.TryGetValue(
                    quote.InstrumentKey, out var windows))
                    continue;

                foreach (var window in windows)
                {
                    var (entering, leaving) = window.UpdateWindow(quote.Ltp);

                    foreach (ref readonly var strike in entering.Span)
                    {
                        if (strike.CE is not null) subscribe.Add(strike.CE);
                        if (strike.PE is not null) subscribe.Add(strike.PE);
                    }

                    foreach (ref readonly var strike in leaving.Span)
                    {
                        if (strike.CE is not null) unsubscribe.Add(strike.CE);
                        if (strike.PE is not null) unsubscribe.Add(strike.PE);
                    }
                }
            }

            if (unsubscribe.Count > 0)
                await UpstoxWsClient.UnsubscribeAsync(
                    unsubscribe, cancellationToken);

            if (subscribe.Count > 0)
                await UpstoxWsClient.SubscribeAsync(
                    subscribe,
                    UpstoxWSFeedV3.Mode.full,
                    cancellationToken);
        }
    }

    public void Dispose() => UpstoxWsClient.Dispose();
}
