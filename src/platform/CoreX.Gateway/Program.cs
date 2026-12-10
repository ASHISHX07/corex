namespace CoreX.Gateway;

internal class CoreXPlatfrom
{
    internal static async Task Main(string[] args)
    {
        if (args is ["--shm-test", var name])
        {
            const int capacity = 4096;
            const int messageCount = 100;

            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new PlatformNotSupportedException();

            MemoryLimits.ConfigureMemoryLockBudget(capacity);

            using var shared = new SharedMemory(name, capacity);

            Span<byte> bytes = shared.GetSpan();

            ref int state = ref MemoryMarshal.AsRef<int>(bytes);

            Volatile.Write(ref state, 0);

            Console.WriteLine($"Producer ready: {name}");

            for (int i = 1; i <= messageCount; i++)
            {
                WaitForEmpty(ref state);

                BinaryPrimitives.WriteInt32LittleEndian(
                    bytes.Slice(4), sizeof(int));

                BinaryPrimitives.WriteInt32LittleEndian(
                    bytes.Slice(64), i);

                Volatile.Write(ref state, 1);
            }

            WaitForEmpty(ref state);

            Console.WriteLine($"Successfully transferred {messageCount} messages.");

            return;

            static void WaitForEmpty(ref int state)
            {
                long start = Stopwatch.GetTimestamp();

                while (Volatile.Read(ref state) != 0)
                {
                    if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 60)
                        throw new TimeoutException("Consumer not responding.");

                    Thread.Sleep(1);
                }
            }
        }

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

        using IHost host = builder.Build();

        var stoppingToken = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

        

        try
        {
            await host.StartAsync(stoppingToken);
            var broker = host.Services.GetRequiredService<IBroker>();
            await broker.LoginAsync(stoppingToken);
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
}
