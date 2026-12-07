using System.Text.Json.Nodes;
using SupOCR.Application;
using SupOCR.Mcp;

// stdio MCP server. Only JSON-RPC frames go to stdout; logs go to stderr.

string? storageRoot = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--storage" && i + 1 < args.Length) storageRoot = args[++i];
}

storageRoot = StorageLocator.ResolveTasks(storageRoot);

var store = new TaskStore(storageRoot);
var service = new TaskService(store);
var server = new SupServer(service);
var channel = new JsonRpcChannel(Console.OpenStandardInput(), Console.OpenStandardOutput());

Console.Error.WriteLine($"[supocr-mcp] storage={storageRoot}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

while (!cts.IsCancellationRequested)
{
    JsonObject? frame;
    try
    {
        frame = await channel.ReadAsync(cts.Token);
    }
    catch (OperationCanceledException)
    {
        break;
    }

    if (frame is null) break;

    // A frame the reader could not parse comes back as a ready-made error; send it and carry
    // on rather than dropping it.
    if (JsonRpcChannel.IsProtocolError(frame))
    {
        channel.Write(frame);
        continue;
    }

    var idNode = frame["id"];
    var method = frame["method"]?.GetValue<string>();
    if (method is null) continue;   // this server is request-driven; client responses are ignored

    JsonObject response;
    switch (method)
    {
        case "initialize":
            response = server.Initialize(idNode);
            break;

        case "notifications/initialized":
        case "notifications/cancelled":
            continue;

        case "ping":
            response = JsonRpcChannel.Result(idNode, new JsonObject());
            break;

        case "tools/list":
            response = server.ListTools(idNode);
            break;

        case "tools/call":
        {
            var name = frame["params"]?["name"]?.GetValue<string>() ?? string.Empty;
            var arguments = frame["params"]?["arguments"] as JsonObject ?? new JsonObject();
            var payload = server.CallTool(idNode, name, arguments);

            response = payload.ContainsKey("jsonrpc") ? payload : JsonRpcChannel.Result(idNode, payload);
            break;
        }

        default:
            response = JsonRpcChannel.Error(idNode, -32601, $"unknown method: {method}");
            break;
    }

    channel.Write(response);
}

return 0;
