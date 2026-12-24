using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreightDesk.Manager.Protocol;

/// <summary>
/// v1 JSON envelope (plan §4.3). Deferred: phase 1 answers only <c>hello</c> so future clients can
/// feature-detect; every other type is <c>UNKNOWN_TYPE</c>.
/// </summary>
public static class V1Handler
{
    public static readonly string AgentVersion =
        typeof(V1Handler).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>True when the frame is a v1 envelope (<c>{"v": 1, …}</c>); anything else is v0 (§3.4).</summary>
    public static bool TryParse(string text, out JsonObject? envelope)
    {
        envelope = null;
        var t = text.AsSpan().TrimStart();
        if (t.IsEmpty || t[0] != '{') return false;
        try
        {
            if (JsonNode.Parse(text) is JsonObject obj && obj["v"] is JsonValue v && v.TryGetValue<int>(out var version) && version == 1)
            {
                envelope = obj;
                return true;
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }

    public static string Handle(JsonObject request, OriginMode originMode)
    {
        var id = Str(request["id"]);
        var type = Str(request["type"]) ?? "";

        if (type == "hello")
        {
            var payload = new JsonObject
            {
                ["agent"] = new JsonObject
                {
                    ["name"] = "FreightDesk Manager",
                    ["version"] = AgentVersion,
                    ["os"] = Environment.OSVersion.VersionString,
                },
                ["protocol"] = new JsonObject { ["selected"] = 1, ["supported"] = new JsonArray(0, 1) },
                ["capabilities"] = new JsonArray("print.pdf", "scale.serial", "v0.scales", "v0.read_weight"),
                ["diagnostics"] = new JsonObject { ["originMode"] = originMode.ToString().ToLowerInvariant() },
            };
            return Result(id, "hello.result", payload);
        }

        return Error(id, type.Length > 0 ? type + ".result" : "error", "UNKNOWN_TYPE", $"'{type}' is not supported by this agent.");
    }

    private static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length <= 64 ? s : null;

    private static string Result(string? id, string type, JsonObject payload) =>
        new JsonObject { ["v"] = 1, ["id"] = id, ["type"] = type, ["ok"] = true, ["payload"] = payload }.ToJsonString();

    public static string Error(string? id, string type, string code, string message) =>
        new JsonObject
        {
            ["v"] = 1, ["id"] = id, ["type"] = type, ["ok"] = false,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message, ["retryable"] = false },
        }.ToJsonString();
}
