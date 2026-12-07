using System.Text.Json;
using System.Text.Json.Nodes;

namespace SupOCR.Mcp;

/// <summary>Newline-delimited JSON-RPC 2.0 over stdio, the transport MCP stdio clients speak.</summary>
public sealed class JsonRpcChannel
{
    private readonly TextReader _reader;
    private readonly Stream _output;
    private readonly object _gate = new();

    public JsonRpcChannel(Stream input, Stream output)
    {
        // One reader for the whole session: a per-call StreamReader would drop every
        // frame already sitting in its buffer.
        _reader = new StreamReader(input, leaveOpen: true);
        _output = output;
    }

    public async Task<JsonObject?> ReadAsync(CancellationToken ct)
    {
        var reader = _reader;
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) return null;
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                var node = JsonNode.Parse(line);
                if (node is JsonObject obj) return obj;
            }
            catch (JsonException)
            {
                // Malformed frame: answer with a parse error rather than dying.
                return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = new JsonObject { ["code"] = -32700, ["message"] = "parse error" } };
            }
        }
        return null;
    }

    public void Write(JsonObject payload)
    {
        var json = payload.ToJsonString();
        lock (_gate)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(json + "\n");
            _output.Write(bytes, 0, bytes.Length);
            _output.Flush();
        }
    }

    public static JsonObject Result(JsonNode? id, JsonNode? result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    public static JsonObject Error(JsonNode? id, int code, string message, JsonNode? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null) error["data"] = data;
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = error };
    }
}
