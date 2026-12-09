namespace CoreX.Gateway;

internal class CoreXPlatfrom
{
    internal static async Task Main(string[] args)
    {
        if (args is ["--shm-test", var name])
        {
            const int capacity = 16 * 1024 * 1024;

            MemoryLimits.ConfigureWindows(capacity);

            using var shared = new SharedMemory(name, capacity);

            Memory<byte> memory = shared.Memory;

            await Task.Yield();

            System.Buffers.Binary.BinaryPrimitives
                .WriteUInt32LittleEndian(memory.Span, 123456789);

            unsafe
            {
                using var pin = memory.Pin();

                Console.WriteLine($"Address: 0x{(nuint)pin.Pointer:X}");
                Console.WriteLine($"Capacity: {memory.Length} bytes");
            }

            Console.WriteLine($"Mapping ready: {name}");
            Console.ReadLine();

            uint acknowledgment = System.Buffers.Binary.BinaryPrimitives
                .ReadUInt32LittleEndian(memory.Span.Slice(4));

            Console.WriteLine($"C++ acknowledgment: {acknowledgment}");

            return;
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
