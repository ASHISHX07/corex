namespace CoreX.Gateway;

internal class CoreXPlatfrom
{
    internal static async Task Main(string[] args)
    {
        // if (args is ["--ring-test"])
        // {
        //     const int messageCount = 1000;

        //     RegionConfig config = new(
        //         "CoreX-RingTest",
        //         SlotCount: 4,
        //         MaxPayloadBytes: 64);

        //     MemoryLimits.ConfigureMemoryLockBudget(
        //         (nuint)MemoryDirectory.Capacity +
        //         (nuint)config.Capacity);

        //     using var directory = new SharedMemory(
        //         "CoreX-RingTest-Directory",
        //         MemoryDirectory.Capacity);

        //     using var shared = new SharedMemory(
        //         config.Name,
        //         config.Capacity);

        //     var producer = new SpscRingProducer(shared, config);

        //     // Verify reservation cancellation.
        //     if (!producer.TryReserve(out _))
        //         throw new InvalidOperationException("Reservation failed.");

        //     producer.CancelReservation();

        //     for (int i = 1; i <= messageCount; i++)
        //     {
        //         long start = Stopwatch.GetTimestamp();

        //         Memory<byte> payload;

        //         while (!producer.TryReserve(out payload))
        //         {
        //             if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 60)
        //                 throw new TimeoutException("Consumer timeout.");

        //             Thread.Sleep(1);
        //         }

        //         int length = i % 3 == 0 ? 8 : 4;

        //         BinaryPrimitives.WriteInt32LittleEndian(
        //             payload.Span, i);

        //         if (length == 8)
        //         {
        //             BinaryPrimitives.WriteInt32LittleEndian(
        //                 payload.Span[4..], ~i);
        //         }

        //         producer.Publish(length);

        //         if (i == config.SlotCount)
        //         {
        //             // Verify that unread slots cannot be overwritten.
        //             if (producer.TryReserve(out _))
        //                 throw new InvalidOperationException("Ring overflow.");

        //             MemoryDirectory.Publish(directory, [config]);

        //             Console.WriteLine("Producer ready. Start C++.");
        //         }
        //     }

        //     Console.WriteLine($"Published {messageCount} messages.");

        //     return;
        // }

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
