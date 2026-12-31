namespace CoreX.Gateway.Brokers;

internal class UpstoxDataStreams(UpstoxRestClient restClient, HttpClient httpClient, BrokerOptions brokerConfig, ILogger<Upstox> logger) : IDisposable
{
    private readonly UpstoxRestClient _restClient = restClient;
    private UpstoxWSFeedV3 UpstoxWsClient = new(httpClient, brokerConfig, logger);

    public async Task OptionChainWsStream(
        IReadOnlyDictionary<string, List<UpstoxOptionsWindow>> optionWindows,
        SpscRingBuffer buffer,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<string> instruments = new(optionWindows.Count);

        while (!cancellationToken.IsCancellationRequested)
        {
            BuildSubscriptions(optionWindows, instruments);

            try
            {
                await UpstoxWsClient.ConnectAsync(cancellationToken);
                buffer.NewEpoch();
                await UpstoxWsClient.SubscribeAsync(instruments, UpstoxWSFeedV3.DefaultFeedMode, cancellationToken);

                using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

                Task receiveTask = ReceiveAsync(buffer, session.Token);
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
                logger.LogWarning(ex, "[PLATFORM] - WebSocket connection failed.");
            }
            catch (HttpRequestException ex)
                when (ex.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)ex.StatusCode >= 500)
            {
                logger.LogWarning(ex, "[PLATFORM] - Temporary HTTP failure.");
            }
            finally
            {
                UpstoxWsClient.Abort();
            }

            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning("[PLATFORM] - Reconnecting Upstox feed...");
            await Task.Delay(TimeSpan.FromSeconds(2),cancellationToken);
        }
    }

    async Task ReceiveAsync(SpscRingBuffer buffer, CancellationToken token)
    {
        while (true)
        {
            Memory<byte> destination = await buffer.ReserveAsync(token);

            try
            {
                int? length = await UpstoxWsClient.ReceiveAsync(destination, token);

                if (length is null)
                {
                    buffer.CancelReservation();
                    return;
                }

                buffer.Publish(length.Value);
            }
            catch
            {
                buffer.CancelReservation();
                throw;
            }
        }
    }

    private static void BuildSubscriptions(IReadOnlyDictionary<string, List<UpstoxOptionsWindow>> optionWindows, List<string> instruments)
    {
        instruments.Clear();
        instruments.AddRange(optionWindows.Keys);

        foreach (var windows in optionWindows.Values)
        {
            foreach (var window in windows)
                AddStrikes(instruments, window.ActiveStrikes);
        }
    }

    private static void AddStrikes(List<string> instruments, ReadOnlySpan<UpstoxOptionsWindow.Strike> strikes)
    {
        foreach (ref readonly var strike in strikes)
        {
            if (strike.CE is not null)
                instruments.Add(strike.CE);

            if (strike.PE is not null)
                instruments.Add(strike.PE);
        }
    }

    private async Task ManageOptionWindowsAsync(IReadOnlyDictionary<string, List<UpstoxOptionsWindow>> optionWindows, CancellationToken cancellationToken = default)
    {
        string[] underlyings = optionWindows.Keys.ToArray();

        List<string> subscribe = [];
        List<string> unsubscribe = [];

        await foreach (var quotes in _restClient.LtpStreamAsync(underlyings, cancellationToken: cancellationToken))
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

                    AddStrikes(subscribe, entering.Span);
                    AddStrikes(unsubscribe, leaving.Span);
                }
            }

            if (unsubscribe.Count > 0)
                await UpstoxWsClient.UnsubscribeAsync(
                    unsubscribe, cancellationToken);

            if (subscribe.Count > 0)
                await UpstoxWsClient.SubscribeAsync(
                    subscribe,
                    UpstoxWSFeedV3.DefaultFeedMode,
                    cancellationToken);
        }
    }

    public void Dispose() => UpstoxWsClient.Dispose();
}
