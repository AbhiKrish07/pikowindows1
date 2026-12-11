using System.Text.Json;
using System.Text.Json.Nodes;

namespace Piko.Core;

/// A whiteboard of cards and connecting lines in a JSON Canvas file, which Obsidian opens too.
/// Anything this doesn't understand is kept as it was.
public sealed class Board
{
    readonly JsonObject root;
    Board(JsonObject root) => this.root = root;

    public static Board? Read(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject found) return null;
            foreach (var key in new[] { "nodes", "edges" })
            {
                found[key] ??= new JsonArray();
                if (found[key] is not JsonArray) return null;
            }
            return new Board(found);
        }
        catch (JsonException) { return null; }
    }

    JsonArray Nodes => (JsonArray)root["nodes"]!;
    JsonArray Edges => (JsonArray)root["edges"]!;

    static string Text(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static double Number(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue<double>(out var n) ? n : 0;

    public IEnumerable<(string Id, string Text, double X, double Y, double Width, double Height)> Cards =>
        Nodes.OfType<JsonObject>().Select(n => (Text(n, "id"), Text(n, "text") is { Length: > 0 } t ? t : Text(n, "file") + Text(n, "url") + Text(n, "label"),
            Number(n, "x"), Number(n, "y"), Math.Max(80, Number(n, "width")), Math.Max(40, Number(n, "height"))));

    public IEnumerable<(string From, string To)> Lines => Edges.OfType<JsonObject>().Select(e => (Text(e, "fromNode"), Text(e, "toNode")));

    JsonObject? Node(string id) => Nodes.OfType<JsonObject>().FirstOrDefault(n => Text(n, "id") == id);

    public string Add(double x, double y)
    {
        var id = Guid.NewGuid().ToString("N")[..16];
        Nodes.Add(new JsonObject { ["id"] = id, ["type"] = "text", ["text"] = "", ["x"] = (long)x, ["y"] = (long)y, ["width"] = 160, ["height"] = 80 });
        return id;
    }

    public void Write(string id, string text) { if (Node(id) is { } n && Text(n, "type") == "text") n["text"] = text; }

    public void Move(string id, double x, double y)
    {
        if (Node(id) is not { } n) return;
        n["x"] = (long)x;
        n["y"] = (long)y;
    }

    public void Join(string from, string to)
    {
        if (from == to || Node(from) is null || Node(to) is null || Lines.Any(l => l == (from, to) || l == (to, from))) return;
        Edges.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString("N")[..16], ["fromNode"] = from, ["toNode"] = to });
    }

    public void Remove(string id)
    {
        if (Node(id) is { } n) Nodes.Remove(n);
        foreach (var edge in Edges.OfType<JsonObject>().Where(e => Text(e, "fromNode") == id || Text(e, "toNode") == id).ToList()) Edges.Remove(edge);
    }

    public string Json => root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
}
