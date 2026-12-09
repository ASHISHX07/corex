namespace CoreX.Gateway.Memory;

internal sealed unsafe partial class SharedMemory : MemoryManager<byte>
{
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly SafeMemoryMappedViewHandle _handle;
    private readonly byte* _pointer;
    private readonly long _offset;
    private bool _disposed;
    public int Size { get; }

    // ---------- NATIVE MEMORY OPERATIONS ----------
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int VirtualLock(void* address, nuint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int VirtualUnlock(void* address, nuint size);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int mlock(void* address, nuint size);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int munlock(void* address, nuint size);

    public SharedMemory(string name, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        Size = size;

        _mapping = CreateMapping(name, size);

        try
        {
            _view = _mapping.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);

            try
            {
                _handle = _view.SafeMemoryMappedViewHandle;
                _offset = _view.PointerOffset;

                byte* pointer = null;

                _handle.AcquirePointer(ref pointer);

                if (pointer == null)
                {
                    _handle.ReleasePointer();
                    throw new InvalidOperationException("[PLATFORM] - Failed to acquire mapped memory pointer.");
                }

                _pointer = pointer + _offset;

                try
                {
                    LockPages();
                }
                catch
                {
                    _handle.ReleasePointer();
                    throw;
                }
            }
            catch
            {
                _view.Dispose();
                throw;
            }
        }
        catch
        {
            _mapping.Dispose();
            throw;
        }
    }

    public override Span<byte> GetSpan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new Span<byte>(_pointer, Size);
    }

    public override MemoryHandle Pin(int elementIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if((uint)elementIndex > (uint)Size)
            throw new ArgumentOutOfRangeException(nameof(elementIndex));

        byte* pointer = null;
        _handle.AcquirePointer(ref pointer);

        if (pointer == null)
        {
            _handle.ReleasePointer();
            throw new InvalidOperationException("[PLATFORM] - Failed to pin mapped memory.");
        }

        return new MemoryHandle(pointer + _offset + elementIndex, pinnable: this);
    }

    public override void Unpin()
    {
        _handle.ReleasePointer();
    }

    private static MemoryMappedFile CreateMapping(string name, int size)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // Restrict names to a portable, single-component identifier.
        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                throw new ArgumentException("[PLATFORM] - Invalid shared memory name.", nameof(name));
        }

        if (OperatingSystem.IsWindows())
            return MemoryMappedFile.CreateNew(name, size, MemoryMappedFileAccess.ReadWrite);
        else if (OperatingSystem.IsLinux())
        {
            string path = Path.Combine("/dev/shm", name);
            var file = new FileStream(path, new FileStreamOptions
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
                    leaveOpen: false
                );
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }
        else
            throw new PlatformNotSupportedException();


    }

    private void LockPages()
    {
        bool success = OperatingSystem.IsWindows() ? VirtualLock(_pointer, (nuint)Size) != 0 : mlock(_pointer, (nuint)Size) == 0;

        if (!success)
        {
            int error = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException(
                $"[PLATFORM] - Failed to lock {Size} bytes of shared memory.\n\tNative error: {error}.");
        }
    }

    private void UnlockPages()
    {
        bool success = OperatingSystem.IsWindows() ? VirtualUnlock(_pointer, (nuint)Size) != 0 : munlock(_pointer, (nuint)Size) == 0;
        if (!success)
        {
            int error = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException($"[PLATFORM] - Failed to unlock shared memory.\n\tNative error: {error}.");
        }
    }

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
            try
            {
                _handle.ReleasePointer();
            }
            finally
            {
                try
                {
                    _view.Dispose();
                }
                finally
                {
                    _mapping.Dispose();
                }
            }
        }
    }
}