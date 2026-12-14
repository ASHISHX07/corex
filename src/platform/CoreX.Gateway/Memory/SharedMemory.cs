namespace CoreX.Gateway.Memory;

internal sealed unsafe partial class SharedMemory : MemoryManager<byte>
{
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly SafeMemoryMappedViewHandle _handle;
    private readonly byte* _pointer;
    private bool _disposed;
    public int Size { get; }

    // Construction
    public SharedMemory(string name, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);

        Size = size;
        _mapping = CreateMapping(name, size);

        try
        {
            _view = _mapping.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);

            _handle = _view.SafeMemoryMappedViewHandle;
            _pointer = AcquirePointer();

            LockPages();
        }
        catch
        {
            ReleaseMapping();
            throw;
        }
    }

    // Configure once before creating the directory and rings.
    internal static void ConfigureLockBudget(params ReadOnlySpan<RegionConfig> regions)
    {
        nuint bytes = MemoryDirectory.Capacity;

        foreach (var region in regions)
            bytes = checked(bytes + (nuint)region.Capacity);

        if (OperatingSystem.IsWindows())
            ConfigureWindows(bytes);
        else if (OperatingSystem.IsLinux())
            ConfigureLinux(bytes);
        else
            throw new PlatformNotSupportedException();
    }

    // Memory access

    public override Span<byte> GetSpan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new Span<byte>(_pointer, Size);
    }

    public override MemoryHandle Pin(int elementIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if ((uint)elementIndex > (uint)Size)
            throw new ArgumentOutOfRangeException(nameof(elementIndex));

        return new MemoryHandle(AcquirePointer() + elementIndex, pinnable: this);
    }

    public override void Unpin() => _handle.ReleasePointer();

    private byte* AcquirePointer()
    {
        long offset = _view.PointerOffset;
        byte* pointer = null;

        _handle.AcquirePointer(ref pointer);

        if (pointer == null)
            throw new InvalidOperationException("[PLATFORM] - Failed to acquire mapped memory.");

        return pointer + offset;
    }

    // Mapping creation
    private static MemoryMappedFile CreateMapping(string name, int size)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                throw new ArgumentException("[PLATFORM] - Invalid mapping name.", nameof(name));
        }

        if (OperatingSystem.IsWindows())
        {
            return MemoryMappedFile.CreateNew(name, size, MemoryMappedFileAccess.ReadWrite);
        }

        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException();

        var file = new FileStream(
            Path.Combine("/dev/shm", name),
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.ReadWrite,
                Options = FileOptions.DeleteOnClose,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });

        try
        {
            file.SetLength(size);

            return MemoryMappedFile.CreateFromFile(
                file,
                mapName: null,
                capacity: size,
                access: MemoryMappedFileAccess.ReadWrite,
                inheritability: HandleInheritability.None,
                leaveOpen: false);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // Page locking

    private void LockPages()
    {
        bool success = OperatingSystem.IsWindows()
            ? VirtualLock(_pointer, (nuint)Size) != 0
            : mlock(_pointer, (nuint)Size) == 0;

        if (!success)
            throw NativeError("Locking shared memory");
    }

    private void UnlockPages()
    {
        bool success = OperatingSystem.IsWindows()
            ? VirtualUnlock(_pointer, (nuint)Size) != 0
            : munlock(_pointer, (nuint)Size) == 0;

        if (!success)
            throw NativeError("Unlocking shared memory");
    }

    // Resource cleanup

    protected override void Dispose(bool disposing)
    {
        if (!disposing || _disposed)
            return;

        _disposed = true;

        try
        {
            UnlockPages();
        }
        finally
        {
            ReleaseMapping();
        }
    }

    private void ReleaseMapping()
    {
        // Dispose in reverse order, including partial initialization.
        using var mapping = _mapping;
        using var view = _view;

        if (_pointer != null)
            _handle.ReleasePointer();
    }

    private static InvalidOperationException NativeError(
        string operation)
    {
        int error = Marshal.GetLastPInvokeError();

        return new InvalidOperationException($"[PLATFORM] - {operation} failed (native error {error}).");
    }

    // Windows

    private static void ConfigureWindows(nuint bytes)
    {
        const uint overhead = 4 * 1024 * 1024;

        nint process = GetCurrentProcess();

        if (GetProcessWorkingSetSize(process, out nuint minimum, out nuint maximum) == 0)
        {
            throw NativeError("Reading working set limits");
        }

        nuint required = checked(bytes + overhead);

        if (minimum >= required)
            return;

        if (SetProcessWorkingSetSize(
                process,
                required,
                nuint.Max(maximum, required)) == 0)
        {
            throw NativeError("Setting working set limits");
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetProcessWorkingSetSize(
        nint process,
        out nuint minimum,
        out nuint maximum);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetProcessWorkingSetSize(
        nint process,
        nuint minimum,
        nuint maximum);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int VirtualLock(
        void* address, nuint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int VirtualUnlock(
        void* address, nuint size);

    // Linux x64

    private const int RLIMIT_MEMLOCK = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct RLimit
    {
        public ulong Current;
        public ulong Maximum;
    }

    private static void ConfigureLinux(nuint bytes)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException(
                "CoreX requires Linux x64.");

        if (getrlimit(RLIMIT_MEMLOCK, out RLimit limit) != 0)
            throw NativeError("Reading RLIMIT_MEMLOCK");

        if (limit.Current >= bytes)
            return;

        if (limit.Maximum < bytes)
        {
            throw new InvalidOperationException(
                $"RLIMIT_MEMLOCK requires {bytes} bytes, " +
                $"hard limit is {limit.Maximum}.");
        }

        limit.Current = bytes;

        if (setrlimit(RLIMIT_MEMLOCK, in limit) != 0)
            throw NativeError("Setting RLIMIT_MEMLOCK");
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getrlimit(
        int resource, out RLimit limit);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setrlimit(
        int resource, in RLimit limit);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int mlock(
        void* address, nuint size);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int munlock(
        void* address, nuint size);
}