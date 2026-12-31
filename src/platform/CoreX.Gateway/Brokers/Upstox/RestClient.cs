namespace CoreX.Gateway.Brokers;

internal sealed class UpstoxRestClient(HttpClient httpClient, BrokerOptions options)
{
    public async Task<UpstoxProfileInfo> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(options.Endpoints.UserProfile, cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxProfileInfo, cancellationToken)
            ?? throw new JsonException("[PLATFORM] - Upstox returned an empty/invalid profile response");
    }

    public async Task<UpstoxOptionContracts> GetOptionContractsAsync(string instrumentKey, CancellationToken cancellationToken = default)
    {
        var uri = new UriBuilder(options.BaseUri)
        {
            Path = options.Endpoints.OptionContracts,
            Query = $"instrument_key={Uri.EscapeDataString(instrumentKey)}"
        }.Uri;

        using var response = await httpClient.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxOptionContracts, cancellationToken)
            ?? throw new JsonException("[PLATFORM] - Invalid option contract response.");
    }

    public async Task<UpstoxGetFundsAndMarginV3Response> GetFundsAndMarginAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(options.Endpoints.GetFundAndMarginEndpoint, cancellationToken);

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxGetFundsAndMarginV3Response, cancellationToken)
            ?? throw new JsonException("[PLATFORM] - Invalid Upstox funds and margin v3 response.");
    }

    public async Task<UpstoxStaticIpsResponse> GetStaticIpsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(options.Endpoints.GetStaticIpsEndpoint, cancellationToken);

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxStaticIpsResponse, cancellationToken)
            ?? throw new JsonException("[PLATFORM] - Failed to deserialize upstox static ip response.");
    }

    // ---------- market data: polled streams only ----------

    public async IAsyncEnumerable<UpstoxMarketQuoteResponse> QuoteStreamAsync(
        string[] instruments,
        int? pollIntervalMs = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (instruments.Length is < 1 or > 500)
            throw new ArgumentException("[PLATFORM] - Upstox quotes require between 1 and 500 instruments per request.", nameof(instruments));

        var uri = new UriBuilder(options.BaseUri)
        {
            Path = options.Endpoints.GetQuotes,
            Query = $"instrument_key={string.Join(",", instruments.Select(Uri.EscapeDataString))}"
        }.Uri;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(pollIntervalMs ?? options.ApiPollIntervalMs));

        do
        {
            using var response = await httpClient.GetAsync(uri, cancellationToken);
            response.EnsureSuccessStatusCode();

            yield return await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxMarketQuoteResponse, cancellationToken)
                ?? throw new JsonException("[PLATFORM] - Failed to deserialize Upstox market quote.");
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    public async IAsyncEnumerable<UpstoxLtpResponse> LtpStreamAsync(
        string[] instruments,
        int? pollIntervalMs = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (instruments.Length is < 1 or > 500)
            throw new ArgumentException("[PLATFORM] - Upstox quotes require between 1 and 500 instruments per request.", nameof(instruments));

        var uri = new UriBuilder(options.BaseUri)
        {
            Path = options.Endpoints.GetLtpQuotes,
            Query = $"instrument_key={string.Join(",", instruments.Select(Uri.EscapeDataString))}"
        }.Uri;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(pollIntervalMs ?? options.ApiPollIntervalMs));

        do
        {
            using var response = await httpClient.GetAsync(uri, cancellationToken);
            response.EnsureSuccessStatusCode();

            yield return await response.Content.ReadFromJsonAsync(UpstoxResponseJsonContext.Default.UpstoxLtpResponse, cancellationToken)
                ?? throw new JsonException("[PLATFORM] - Invalid LTP response.");
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

}