namespace CoreX.Gateway.Memory;

internal static partial class MemoryLimits
{
    public static void ConfigureMemoryLockBudget(nuint lockedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(lockedBytes);

        if (OperatingSystem.IsWindows())
            ConfigureWindows(lockedBytes);
        else if (OperatingSystem.IsLinux())
            ConfigureLinux(lockedBytes);
        else
            throw new PlatformNotSupportedException();
    }

    // For Windows
    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetProcessWorkingSetSize(nint process, out nuint minimum, out nuint maximum);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetProcessWorkingSetSize(nint process, nuint minimum, nuint maximum);

    private static void ConfigureWindows(nuint lockedBytes)
    {
        if (!OperatingSystem.IsWindows())
            return;

        ArgumentOutOfRangeException.ThrowIfZero(lockedBytes);
        nint process = GetCurrentProcess();

        if (GetProcessWorkingSetSize(process, out nuint minimum, out nuint maximum) == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException($"[PLATFORM] - Failed to query working set.\n\tNative error: {error}.");
        }

        // Additional allowance for OS locking overhead.
        const uint overhead = 4 * 1024 * 1024;

        nuint required = checked(lockedBytes + overhead);
        nuint newMinimum = minimum > required ? minimum : required;
        nuint newMaximum = maximum > newMinimum ? maximum : newMinimum;

        if (minimum == newMinimum && maximum == newMaximum)
            return;

        if (SetProcessWorkingSetSize(process, newMinimum, newMaximum) == 0)
        {
            int error = Marshal.GetLastPInvokeError();

            throw new InvalidOperationException($"[PLATFORM] - Failed to configure working set.\n\tNative error: {error}.");
        }
    }

    // For Linux
    private const int RLIMIT_MEMLOCK = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct RLimit
    {
        public ulong Current;
        public ulong Maximum;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getrlimit(int resource, out RLimit limit);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setrlimit(int resource, in RLimit limit);

    private static void ConfigureLinux(nuint lockedBytes)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException();

        if (getrlimit(RLIMIT_MEMLOCK, out RLimit limit) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException($"[PLATFORM] - Failed to query memory lock limit.\n\tNative error: {error}.");
        }

        ulong required = (ulong)lockedBytes;

        if (limit.Current >= required)
            return;
        
        if (limit.Maximum < required)
        {
            throw new InvalidOperationException(
                $"[PLATFORM] - Insufficient hard memory lock limit. " +
                $"Required: {required}, Available: {limit.Maximum} bytes.");
        }

        limit.Current = required;

        if (setrlimit(RLIMIT_MEMLOCK, in limit) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException(
                $"[PLATFORM] - Failed to configure memory lock limit.\n\tNative error: {error}.");
        }
    }
}