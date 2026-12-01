namespace CoreX.Gateway.Brokers;

internal class UpstoxWSFeedV3(
    HttpClient httpClient,
    BrokerOptions brokerConfig,
    ILogger<Upstox> logger) : IDisposable
{
    private ClientWebSocket? _socket;
    public enum Mode : byte
    {
        ltpc,
        option_greeks,
        full,
        full_d30
    }
    private int symbolUpdateCounts = 0;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (_socket is { State: WebSocketState.Open }) return;

        using var response = await httpClient.GetAsync(brokerConfig.Endpoints.WsFeedAuthEndpoint, cancellationToken);
        response.EnsureSuccessStatusCode();

        byte[] json = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        string uri = ExtractRedirectUri(json) ??
            throw new InvalidOperationException("[PLATFORM] - Failed to obtain authorized WebSocket URI.");

        if (!Uri.TryCreate(uri, UriKind.Absolute, out var wsUri) || wsUri.Scheme != Uri.UriSchemeWss)
            throw new InvalidOperationException("[PLATFORM] - Invalid WebScoket URI.");

        var socket = new ClientWebSocket();

        try
        {
            await socket.ConnectAsync(wsUri, cancellationToken);
            logger.LogInformation("[PLATFORM] - Upstox Websocket data feed client connected.");
            
            _socket?.Dispose();
            _socket = socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task SubscribeAsync(IReadOnlyCollection<string> instruments, Mode mode, CancellationToken cancellationToken = default)
    {
        if (_socket is not { State: WebSocketState.Open })
            throw new InvalidOperationException("[PLATFORM] - WebScoket is not connected.");

        if (instruments.Count == 0)
            throw new ArgumentException("[PLATFORM] - No instruments provided.", nameof(instruments));

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            writer.WriteString("guid", Guid.NewGuid().ToString("N"));
            writer.WriteString("method", "sub");

            writer.WriteStartObject("data");
            writer.WriteString("mode", mode.ToString());

            writer.WriteStartArray("instrumentKeys");

            foreach(var instrument in instruments)
                writer.WriteStringValue(instrument);

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        await _socket.SendAsync(buffer.WrittenMemory, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);
        logger.LogInformation(
            "[PLATFORM] - Subscription request sent for {Count} instruments in {Mode} mode, Update #{Update}",
            instruments.Count,
            mode.ToString(),
            ++symbolUpdateCounts);
        symbolUpdateCounts++;
    }

    // internal async Task GetWSDataFeedClientAsync(CancellationToken cancellationToken = default)
    // {
    //     var response = await httpClient.GetByteArrayAsync(brokerConfig.Endpoints.WsFeedAuthEndpoint, cancellationToken);
    //     string? WsDataFeedUri = ExtractRedirectUri(response);

    //     if (string.IsNullOrEmpty(WsDataFeedUri))
    //     {
    //         throw new InvalidOperationException("[PLATFORM] - Failed to get Websocket authorized redirect Uri");
    //     }

    //     using ClientWebSocket socket = new();
    //     await socket.ConnectAsync(new Uri(WsDataFeedUri), cancellationToken);
    // }

    // internal async Task GetWsPortfolioFeedAsync(CancellationToken cancellationToken = default)
    // {
    //     var response = await httpClient.GetByteArrayAsync(brokerConfig.Endpoints.WsPortfolioFeedAuthEndpoint, cancellationToken);
    //     string? WsPortfolioFeedUri = ExtractRedirectUri(response);

    //     using ClientWebSocket socket = new();
    // }

    private string? ExtractRedirectUri(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json);
        while(reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName &&
                reader.ValueTextEquals("authorized_redirect_uri"u8))
            {
                if (reader.Read() && reader.TokenType == JsonTokenType.String) return reader.GetString();
            }
        }
        return null;
    }

    public void Dispose()
    {
        _socket?.Dispose();
        _socket = null;
    }
}