namespace CoreX.Gateway.Brokers;

/// <summary>
/// WebSocket client for Upstox
/// </summary>
/// <param name="httpClient"></param>
/// <param name="brokerConfig"></param>
/// <param name="logger"></param>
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
    private readonly ArrayBufferWriter<byte> _receiveBuffer = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    /// <summary>
    /// Connects to Upstox websocket endpoint
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    /// <exception cref="InvalidOperationException"></exception>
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

    /// <summary>
    /// Subscribes given instrument(s) for websocket feed
    /// </summary>
    /// <param name="instruments">instruments to subscribe</param>
    /// <param name="mode">subscription mode</param>
    /// <param name="cancellationToken"></param>
    public Task SubscribeAsync(
        IReadOnlyCollection<string> instruments,
        Mode mode,
        CancellationToken cancellationToken = default)
        => SendCommandAsync("sub", instruments, mode, cancellationToken);

    /// <summary>
    /// Unsubscribes given instruments(s) from data feed (does nothing if the instrument(s) is not subscribed)
    /// </summary>
    /// <param name="instruments">instruments to unsubscribe</param>
    /// <param name="cancellationToken"></param>
    public Task UnsubscribeAsync(
        IReadOnlyCollection<string> instruments,
        CancellationToken cancellationToken = default)
        => SendCommandAsync("unsub", instruments, null, cancellationToken);

    /// <summary>
    /// Changes mode for the given instrument(S)
    /// </summary>
    /// <param name="instruments">instrument(S) to change mode for</param>
    /// <param name="mode">mode</param>
    /// <param name="cancellationToken"></param>
    public Task ChangeModeAsync(
        IReadOnlyCollection<string> instruments,
        Mode mode,
        CancellationToken cancellationToken = default)
        => SendCommandAsync("change_mode", instruments, mode, cancellationToken);

    /// <summary>
    /// Receives one complete binary WebSocket message.
    /// Returned memory is valid until the next receive or disposal.
    /// Only one receive operation may be active at a time.
    /// </summary>
    public async ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        if (_socket is not { } socket || socket.State is not (WebSocketState.Open or WebSocketState.CloseSent))
            throw new InvalidOperationException("[PLATFORM] - WebSocket is not connected");

        _receiveBuffer.ResetWrittenCount();

        ValueWebSocketReceiveResult result;

        do
        {
            result = await socket.ReceiveAsync(_receiveBuffer.GetMemory(), cancellationToken);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                await DisconnectAsync(cancellationToken);
                logger.LogInformation("[PLATFORM] - Upstox WebSocket closed. Status: {Status}", socket.CloseStatus);

                return null;
            }

            _receiveBuffer.Advance(result.Count);
        }
        while (!result.EndOfMessage);

        if (result.MessageType != WebSocketMessageType.Binary)
            throw new InvalidOperationException("[PLATFORM] - Unexpected WebSocket message type.");

        return _receiveBuffer.WrittenMemory;
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _sendLock.WaitAsync(cancellationToken);

        try
        {
            if (_socket is not { } socket)
                return;

            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Client Disconnect", cancellationToken);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Abort() => _socket?.Abort();
    
    private async Task SendCommandAsync(
        string method,
        IReadOnlyCollection<string>
        instruments, Mode? mode,
        CancellationToken cancellationToken = default)
    {
        if (instruments.Count == 0)
            throw new ArgumentException("[PLATFORM] - No instruments provided.", nameof(instruments));

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            writer.WriteString("guid", Guid.NewGuid().ToString("N"));
            writer.WriteString("method", method);

            writer.WriteStartObject("data");

            if (mode.HasValue)
                writer.WriteString("mode", mode.Value.ToString());

            writer.WriteStartArray("instrumentKeys");

            foreach (var instrument in instruments)
                writer.WriteStringValue(instrument);

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        await _sendLock.WaitAsync(cancellationToken);

        try
        {
            if (_socket is not { State: WebSocketState.Open } socket)
                throw new InvalidOperationException("[PLATFORM] - WebSocket is not connected");

            await socket.SendAsync(buffer.WrittenMemory, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);

            logger.LogInformation(
                "[PLATFORM] - {Method} request sent for {Count} instrument(S), Mode: {Mode}, Update #{Update}",
                method,
                instruments.Count,
                mode,
                ++symbolUpdateCounts);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static string? ExtractRedirectUri(ReadOnlySpan<byte> utf8Json)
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

        _sendLock.Dispose();
    }
}