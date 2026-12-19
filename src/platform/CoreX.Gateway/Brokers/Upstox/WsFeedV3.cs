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
    internal const Mode DefaultFeedMode = Mode.full;
    private int symbolUpdateCounts = 0;
    private Utf8JsonWriter? _sendWriter;
    private readonly byte[] _overflowProbe = new byte[1];
    private const long DrainLimit = 64L * 1024 * 1024;
    private readonly ArrayBufferWriter<byte> _sendBuffer = new(256 * 1024);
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
    /// Receives one complete binary message into the supplied memory.
    /// Returns the number of bytes written, or null on closure.
    /// Only one receive operation may be active at a time.
    /// </summary>
    public async ValueTask<int?> ReceiveAsync(
        Memory<byte> destination,
        CancellationToken cancellationToken = default)
    {
        if (_socket is not { } socket || socket.State is not (WebSocketState.Open or WebSocketState.CloseSent))
            throw new WebSocketException(WebSocketError.InvalidState, "[PLATFORM] - WebSocket is not connected.");

        int received = 0;

        while (true)
        {
            Memory<byte> target = received == destination.Length ? _overflowProbe : destination[received..];
            var result = await socket.ReceiveAsync(target, cancellationToken);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                await DisconnectAsync(cancellationToken);

                logger.LogInformation("[PLATFORM] - WebSocket closed. Status: {Status}", socket.CloseStatus);

                return null;
            }

            if (result.MessageType != WebSocketMessageType.Binary)
                throw new InvalidOperationException("[PLATFORM] - Unexpected WebSocket message type.");

             // Does not fit. Count the rest of the message so the error can say how big it is.
            if (result.Count > destination.Length - received)
            {
                long total = (long)received + result.Count;
                bool complete = result.EndOfMessage;
                byte[] scratch = new byte[16 * 1024];   // failure path only

                while (!complete && total < DrainLimit)
                {
                    var rest = await socket.ReceiveAsync(scratch, cancellationToken);

                    if (rest.MessageType == WebSocketMessageType.Close)
                        break;

                    total += rest.Count;
                    complete = rest.EndOfMessage;
                }

                throw new MessageTooLargeException(destination.Length, total, complete);
            }

            received += result.Count;

            if (result.EndOfMessage)
                return received;
        }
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
        IReadOnlyCollection<string> instruments,
        Mode? mode,
        CancellationToken cancellationToken = default)
    {
        if (instruments.Count == 0)
            throw new ArgumentException("[PLATFORM] - No instruments provided.", nameof(instruments));

        await _sendLock.WaitAsync(cancellationToken);

        try
        {
            if (_socket is not { State: WebSocketState.Open } socket)
                throw new WebSocketException(WebSocketError.InvalidState, "[PLATFORM] - WebSocket is not connected.");

            WriteCommand(method, instruments, mode);

            await socket.SendAsync(
                _sendBuffer.WrittenMemory,
                WebSocketMessageType.Binary,
                endOfMessage: true,
                cancellationToken);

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

    private void WriteCommand(string method, IReadOnlyCollection<string> instruments, Mode? mode)
    {
        _sendBuffer.ResetWrittenCount();

        if (_sendWriter is null)
            _sendWriter = new Utf8JsonWriter(_sendBuffer);
        else
            _sendWriter.Reset(_sendBuffer);

        var writer = _sendWriter;

        Span<char> guid = stackalloc char[32];
        Guid.NewGuid().TryFormat(guid, out int written, "N");

        writer.WriteStartObject();
        writer.WriteString("guid"u8, guid[..written]);
        writer.WriteString("method"u8, method);

        writer.WriteStartObject("data"u8);

        if (mode.HasValue)
        {
            writer.WriteString("mode"u8, mode.Value switch
            {
                Mode.ltpc          => "ltpc",
                Mode.option_greeks => "option_greeks",
                Mode.full          => "full",
                Mode.full_d30      => "full_d30",

                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            });
        }

        writer.WriteStartArray("instrumentKeys"u8);

        foreach (var instrument in instruments)
            writer.WriteStringValue(instrument);

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.Flush();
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

        _sendWriter?.Reset();
        _sendWriter?.Dispose();

        _sendLock.Dispose();
    }
}

internal sealed class MessageTooLargeException(int slotBytes, long messageBytes, bool complete)
    : InvalidCastException(
        $"[PLATFORM] - A feed message of {(complete ? "" : "at least ")}{messageBytes:N0} bytes does not fit the {slotBytes:N0}-byte slot. " +
        $"Set Transport:MarketData:MaxPayloadBytes to at least {messageBytes:N0}, or raise MaxInstruments.")
{
    public int SlotBytes { get; } = slotBytes;
    public long MessageBytes { get; } = messageBytes;
    public bool Complete { get; } = complete;
}