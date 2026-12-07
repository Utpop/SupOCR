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

    /// <summary>True when the returned object is a frame the server must answer and not act on.</summary>
    public static bool IsProtocolError(JsonObject frame) => frame.ContainsKey("error") && !frame.ContainsKey("method");

    private static JsonObject ProtocolError(int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = null,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    public async Task<JsonObject?> ReadAsync(CancellationToken ct)
    {
        var reader = _reader;
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) return null;
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonNode? node;

            try
            {
                node = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                // Not JSON at all: JSON-RPC -32700. Silence leaves the host unable to tell a
                // parse failure from a hung server.
                return ProtocolError(-32700, "parse error: a frame must be a single JSON object");
            }

            if (node is JsonObject obj)
            {
                // A replacement character means the reader had to invent bytes: the frame as
                // parsed is not what was sent, and answering it would act on corrupted input.
                if (line.Contains('\uFFFD'))
                    return ProtocolError(-32700, "parse error: the frame contains bytes that are not valid UTF-8");

                return obj;
            }

            // JSON, but not a request: -32600. A batch array is legal JSON-RPC, which this
            // server does not implement, so saying so is more useful than "parse error".
            return ProtocolError(-32600,
                node is JsonArray ? "batch requests are not supported" : "a frame must be a JSON object");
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
