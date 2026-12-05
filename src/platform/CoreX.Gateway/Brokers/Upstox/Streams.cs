using Google.Protobuf.WellKnownTypes;
using UpstoxClient.Client;

namespace CoreX.Gateway.Brokers;

internal class UpstoxDataStreams(HttpClient httpClient, BrokerOptions brokerConfig, ILogger<Upstox> logger)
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
            Path = brokerConfig.Endpoints.GetQuotes,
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
        var windows = optionWindows.Values.SelectMany(x => x).ToArray();
        int capacity = optionWindows.Count;

        foreach (var window in windows)
            capacity += window.StrikeCount * 2;

        List<string> instruments = new(capacity);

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

        await UpstoxWsClient.ConnectAsync(cancellationToken);

        await UpstoxWsClient.SubscribeAsync(instruments, UpstoxWSFeedV3.Mode.full, cancellationToken);

        await UpstoxWsClient.ReceiveAsync(cancellationToken);

        while (await UpstoxWsClient.ReceiveAsync(cancellationToken) is { } payload)
        {
            Console.WriteLine($"Received {payload.Length} bytes");
        }
    }

    public async Task TestWsAsync(CancellationToken cancellationToken = default)
    {

        // await UpstoxWsClient.ConnectAsync(cancellationToken);

        // await UpstoxWsClient.SubscribeAsync(["NSE_INDEX|Nifty 50"], UpstoxWSFeedV3.Mode.full, cancellationToken);

        // logger.LogInformation("[PLATFORM] - Nifty subscription request sent.");

        // while (await UpstoxWsClient.ReceiveAsync(cancellationToken) is { } payload)
        // {
        //     Console.WriteLine($"Received {payload.Length} bytes");
        // }
    }
}
