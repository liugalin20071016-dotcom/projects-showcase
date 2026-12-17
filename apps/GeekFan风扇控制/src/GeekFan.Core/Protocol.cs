using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeekFan.Core;

/// <summary>Newline-delimited JSON over a local named pipe between the service and the app.</summary>
public static class GeekFanProtocol
{
    public const string PipeName = "GeekFan.Control";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public static class Requests
    {
        public const string Subscribe = "subscribe";
        public const string GetHistory = "getHistory";
        public const string GetConfig = "getConfig";
        public const string SaveConfig = "saveConfig";
        public const string ResetPolicy = "resetPolicy";
        public const string SetEnabled = "setEnabled";
        public const string SwitchMode = "switchMode";
        public const string TrustBios = "trustBios";
    }

    public static class Events
    {
        public const string Status = "status";
        public const string History = "history";
        public const string Config = "config";
        public const string Result = "result";
    }
}

public sealed record PipeRequest(int Id, string Type, JsonElement? Payload = null);

public sealed record PipeMessage(
    string Type,
    int? Id = null,
    bool? Ok = null,
    string? Error = null,
    object? Data = null);
