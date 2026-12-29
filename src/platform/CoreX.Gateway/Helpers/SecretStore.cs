namespace CoreX.Gateway.Helpers;

/// <summary>
/// At-rest protection for small secrets with no key the user has to manage.
/// Windows: DPAPI (CurrentUser) - OS-owned key tied to this user account.
/// Linux  : AES-256-GCM with a random key generated on first use and stored
///          in the user's app-data folder with owner-only permissions (0600).
/// Protects against other OS users and a stolen session file on its own.
/// Does not protect against code already running as this same OS user.
/// </summary>
internal static class SecretStore
{
    private const byte FormatVersion = 1;
    private const int NonceBytes = 12;   // AES-GCM nonce size
    private const int TagBytes = 16;
    private const int KeyBytes = 32;     // AES-256

    // App scoping for DPAPI. Not a secret.
    private static readonly byte[] Context = "CoreX.Gateway/session/v1"u8.ToArray();

    public static void WriteSecret(string path, ReadOnlySpan<byte> plain)
    {
        if (OperatingSystem.IsWindows())
        {
            byte[] sealedBytes = ProtectedData.Protect(plain.ToArray(), Context, DataProtectionScope.CurrentUser);
            WriteSealed(path, sealedBytes);
        }
        else if (OperatingSystem.IsLinux())
        {
            byte[] sealedBytes = ProtectAes(plain);
            WriteSealed(path, sealedBytes);
        }
        else
        {
            throw new PlatformNotSupportedException("[PLATFORM] - Secret storage is supported only on Windows and Linux.");
        }
    }

    public static byte[]? TryReadSecret(string path)
    {
        if (OperatingSystem.IsWindows())
            return TryReadWindows(path);

        if (OperatingSystem.IsLinux())
            return TryReadLinux(path);

        throw new PlatformNotSupportedException("[PLATFORM] - Secret storage is supported only on Windows and Linux.");
    }

    [SupportedOSPlatform("windows")]
    private static byte[]? TryReadWindows(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            return ProtectedData.Unprotect(File.ReadAllBytes(path), Context, DataProtectionScope.CurrentUser);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Wrong user/machine, tampered file, or lost key: treat as absent.
            return null;
        }
    }

    [SupportedOSPlatform("linux")]
    private static byte[]? TryReadLinux(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            return UnprotectAes(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static void WriteSealed(string path, byte[] sealedBytes)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };

        if (OperatingSystem.IsLinux())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using (var file = new FileStream(path, options))
            file.Write(sealedBytes);

        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static byte[] ProtectAes(ReadOnlySpan<byte> plain)
    {
        byte[] key = LoadOrCreateKey();
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        byte[] ciphertext = new byte[plain.Length];
        byte[] tag = new byte[TagBytes];

        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, plain, ciphertext, tag);

        byte[] result = new byte[1 + NonceBytes + TagBytes + ciphertext.Length];
        result[0] = FormatVersion;
        nonce.CopyTo(result, 1);
        tag.CopyTo(result, 1 + NonceBytes);
        ciphertext.CopyTo(result, 1 + NonceBytes + TagBytes);
        return result;
    }

    private static byte[] UnprotectAes(byte[] blob)
    {
        if (blob.Length < 1 + NonceBytes + TagBytes || blob[0] != FormatVersion)
            throw new InvalidDataException("Unknown secret format.");

        byte[] key = LoadOrCreateKey();

        ReadOnlySpan<byte> nonce = blob.AsSpan(1, NonceBytes);
        ReadOnlySpan<byte> tag = blob.AsSpan(1 + NonceBytes, TagBytes);
        ReadOnlySpan<byte> ciphertext = blob.AsSpan(1 + NonceBytes + TagBytes);

        byte[] plain = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, TagBytes);
        aes.Decrypt(nonce, ciphertext, tag, plain);
        return plain;
    }

    // Reached only from the Linux AES branch.
    private static byte[] LoadOrCreateKey()
    {
        if (File.Exists(Fs.SessionKeyPath))
        {
            byte[] existing = File.ReadAllBytes(Fs.SessionKeyPath);

            if (existing.Length != KeyBytes)
                throw new InvalidDataException("Invalid secret key length.");

            return existing;
        }

        Directory.CreateDirectory(Fs.CachePath);

        byte[] key = RandomNumberGenerator.GetBytes(KeyBytes);

        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };

            if (OperatingSystem.IsLinux())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            using (var file = new FileStream(Fs.SessionKeyPath, options))
                file.Write(key);

            return key;
        }
        catch (IOException) when (File.Exists(Fs.SessionKeyPath))
        {
            // Another instance created it first; use that one.
            return File.ReadAllBytes(Fs.SessionKeyPath);
        }
    }
}