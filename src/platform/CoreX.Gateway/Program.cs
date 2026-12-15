namespace CoreX.Gateway;

internal class CoreXPlatfrom
{
    internal static async Task Main(string[] args)
    {
        Fs.Init();

        var environment = Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == "CoreXEnvironment")?.Value
            ?? throw new InvalidOperationException("[PLATFORM] - CoreXEnvironment is not configured");

        HostApplicationBuilder builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings
            {
                Args = args,
                EnvironmentName = environment,
                ApplicationName = "CoreX-Gateway",
                ContentRootPath = AppContext.BaseDirectory
            }
        );

        builder.Logging.Services.AddSingleton<ILoggerProvider, GatewayFileLoggerProvider>();
        CoreXDi.RegisterServices(builder.Services, builder.Configuration);

        string directoryName = $"CoreX-{Guid.NewGuid():N}";
        var config = new RegionConfig($"{directoryName}-MarketData", 32, 256 * 1024);
        SharedMemory.ConfigureLockBudget(config);

        using var directory = new SharedMemory(directoryName, MemoryDirectory.Capacity);
        using var shared = new SharedMemory(config.Name, config.Capacity);

        var ring = new SpscRingBuffer(shared, config);
        builder.Services.AddSingleton(ring);

        using IHost host = builder.Build();
        var stoppingToken = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;        

        try
        {
            await host.StartAsync(stoppingToken);

            MemoryDirectory.Publish(directory, [config]);
            Console.WriteLine("[PLATFORM] - Waiting for core...");
            
            await RunSessionAsync(host.Services, directory, directoryName, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // A host shutdown cancels the active HTTP request or timer wait.
        }
        finally
        {
            try
            {
                await host.StopAsync();
            }
            finally
            {
                await PerformanceProfiler.CloseAsync();
            }
        }
    }

    private static async Task RunSessionAsync(
        IServiceProvider services,
        SharedMemory directory,
        string directoryName,
        CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();

        string path = Path.Combine(
            AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? "corex.exe" : "corex");

        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            ArgumentList = { directoryName }
        };

        using var session =
            CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        using var core = Process.Start(start)
            ?? throw new InvalidOperationException(
                "[PLATFORM] - Could not start CoreX.");

        Task exited = core.WaitForExitAsync();

        async Task RunFeedAsync()
        {
            await MemoryDirectory.WaitForCoreAsync(directory, session.Token);

            session.Token.ThrowIfCancellationRequested();

            var broker = services.GetRequiredService<IBroker>();

            await broker.LoginAsync(session.Token);
            await broker.StreamMarketDataAsync(session.Token);
        }

        try
        {
            Task feed = RunFeedAsync();

            if (await Task.WhenAny(feed, exited) == exited)
            {
                session.Cancel();

                try
                {
                    await feed;
                }
                catch (OperationCanceledException)
                    when (session.IsCancellationRequested)
                {
                }

                stoppingToken.ThrowIfCancellationRequested();

                throw new InvalidOperationException($"[PLATFORM] - CoreX exited unexpectedly with code {core.ExitCode}.");
            }

            await feed;
        }
        finally
        {
            MemoryDirectory.RequestStop(directory);

            try
            {
                await exited.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (TimeoutException)
            {
                if (!core.HasExited)
                    core.Kill();

                await exited;

                Console.Error.WriteLine("[PLATFORM] - CoreX shutdown timed out.");
            }
        }
    }
}
