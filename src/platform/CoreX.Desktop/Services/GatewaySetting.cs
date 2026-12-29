using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoreX.Desktop.Services;

/// <summary>
/// Reads/writes only the handful of fields exposed in the UI. Everything
/// else in appsettings.json is preserved untouched.
/// </summary>
internal sealed class GatewaySettings
{
    public required string Path { get; init; }
    public string ActiveBroker { get; init; } = "";
    public int ApiPollIntervalMs { get; init; }
    public int CoreXServerPollIntervalMs { get; init; }

    public static GatewaySettings Locate()
    {
        string? dir = AppContext.BaseDirectory;

        while (dir is not null)
        {
            string candidate = System.IO.Path.Combine(dir, "config", "appsettings.json");

            if (File.Exists(candidate))
                return Load(candidate);

            dir = System.IO.Path.GetDirectoryName(dir);
        }

        throw new FileNotFoundException(
            "Could not find config/appsettings.json above the application directory.");
    }

    private static GatewaySettings Load(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;

        string broker = root.GetProperty("ActiveBroker").GetString() ?? "";

        int apiPoll = root.GetProperty("Brokers")
            .GetProperty(broker)
            .GetProperty("ApiPollIntervalMs")
            .GetInt32();

        int serverPoll = root.GetProperty("CoreXServer")
            .GetProperty("PollIntervalMs")
            .GetInt32();

        return new GatewaySettings
        {
            Path = path,
            ActiveBroker = broker,
            ApiPollIntervalMs = apiPoll,
            CoreXServerPollIntervalMs = serverPoll,
        };
    }

    public void Save(string activeBroker, int apiPollIntervalMs, int coreXServerPollIntervalMs)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path))?.AsObject()
            ?? throw new InvalidDataException("appsettings.json is not a JSON object.");

        root["ActiveBroker"] = activeBroker;

        var brokers = root["Brokers"]?.AsObject()
            ?? throw new InvalidDataException("Missing 'Brokers' section.");

        var brokerNode = brokers[activeBroker]?.AsObject()
            ?? throw new InvalidDataException($"Unknown broker '{activeBroker}'.");

        brokerNode["ApiPollIntervalMs"] = apiPollIntervalMs;

        var corexServer = root["CoreXServer"]?.AsObject()
            ?? throw new InvalidDataException("Missing 'CoreXServer' section.");

        corexServer["PollIntervalMs"] = coreXServerPollIntervalMs;

        // write next to the target then swap, so a crash can't leave a half file
        string temp = Path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, Path, overwrite: true);
    }
}