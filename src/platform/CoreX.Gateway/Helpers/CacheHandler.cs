namespace CoreX.Gateway.Helpers;

internal static class CacheHandler
{
    public static Task WriteSessionAsync(Session session, CancellationToken cancellationToken = default)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(session, CoreXDataSerializerContext.Default.Session);
        SecretStore.WriteSecret(Fs.SessionPath, plain);
        return Task.CompletedTask;
    }

    public static Task<Session?> ReadSessionAsync(CancellationToken cancellationToken = default)
    {
        byte[]? plain = SecretStore.TryReadSecret(Fs.SessionPath);

        if (plain is null)
            return Task.FromResult<Session?>(null);

        Session? session = JsonSerializer.Deserialize(plain, CoreXDataSerializerContext.Default.Session);
        return Task.FromResult(session);
    }
}