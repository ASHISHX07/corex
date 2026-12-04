internal class UpstoxDataStreams(
    HttpClient httpClient,
    BrokerOptions brokerConfig,
    ILogger<Upstox> logger
    ) : IMarketDataStreams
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

    public async Task QuoteStreamAsync(string[] instruments, CancellationToken cancellationToken)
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

    public async Task OptionChainPollStream(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public async Task OptionChainWsStream(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public async Task TestWsAsync(CancellationToken cancellationToken = default)
    {
        await UpstoxWsClient.ConnectAsync(cancellationToken);

        await UpstoxWsClient.SubscribeAsync(["NSE_INDEX|Nifty 50"], UpstoxWSFeedV3.Mode.full, cancellationToken);

        logger.LogInformation("[PLATFORM] - Nifty subscription request sent.");

        while (await UpstoxWsClient.ReceiveAsync(cancellationToken) is { } payload)
        {
            Console.WriteLine($"Received {payload.Length} bytes");
        }
    }
}
