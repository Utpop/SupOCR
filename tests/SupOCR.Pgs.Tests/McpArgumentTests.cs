using System.Text.Json.Nodes;
using SupOCR.Application;
using SupOCR.Mcp;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Tools are called by a model that can easily send "1" where 1 is expected. Answering with
/// a default turns a wrong call into a plausible-looking success, or into an error about
/// something unrelated ("page not found: 0" for a string page number).
/// </summary>
public class McpArgumentTests
{
    private static SupServer Server(out string root)
    {
        root = Path.Combine(TestPaths.Root, "supocr-mcp-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);
        var dir = store.TaskDirectory("t");
        Directory.CreateDirectory(dir);

        // A real task: GetPage reads the task before the page number, so without one the
        // argument check is never reached and the test would pass for the wrong reason.
        store.Save(new TaskDocument
        {
            TaskId = "t",
            SourcePath = Path.Combine(dir, "s.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
        });

        return new SupServer(new TaskService(store));
    }

    private static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void AStringWhereAnIntegerIsExpectedIsRefused()
    {
        var server = Server(out _);

        var result = server.CallTool(JsonValue.Create(1), "supocr_get_page",
            Args("""{"taskId":"t","pageNumber":"1"}"""));

        Assert.Contains("must be an integer", result.ToJsonString());
    }

    [Fact]
    public void ANumberWhereAStringIsExpectedIsRefused()
    {
        var server = Server(out _);

        // The path is validated first, so it has to be a real file for the taskId check to be
        // the thing under test.
        var dir = Path.Combine(TestPaths.Root, "supocr-arg-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var sup = Path.Combine(dir, "s.sup");
        File.WriteAllBytes(sup, new byte[] { (byte)'P', (byte)'G' });

        var args = new JsonObject { ["path"] = sup, ["taskId"] = 12345 };
        var result = server.CallTool(JsonValue.Create(1), "supocr_create_task", args);

        Assert.Contains("must be a string", result.ToJsonString());
        Assert.Contains("taskId", result.ToJsonString());
    }

    [Fact]
    public void AWholeNumberSentAsADoubleIsAccepted()
    {
        // JSON parsers that keep numbers as doubles must not make every page number invalid.
        var server = Server(out _);

        var result = server.CallTool(JsonValue.Create(1), "supocr_get_page",
            Args("""{"taskId":"t","pageNumber":1.0}"""));

        // The page lookup fails, but on the page, not on the type.
        Assert.Contains("page not found", result.ToJsonString());
        Assert.DoesNotContain("must be an integer", result.ToJsonString());
    }

    [Fact]
    public void ABooleanWhereAnIntegerIsExpectedIsRefused()
    {
        var server = Server(out _);

        var result = server.CallTool(JsonValue.Create(1), "supocr_get_page",
            Args("""{"taskId":"t","pageNumber":true}"""));

        Assert.Contains("must be an integer", result.ToJsonString());
    }

    [Fact]
    public void AMissingRequiredArgumentIsNamed()
    {
        var server = Server(out _);

        var result = server.CallTool(JsonValue.Create(1), "supocr_get_page", Args("{}"));

        Assert.Contains("missing argument: taskId", result.ToJsonString());
    }

    [Fact]
    public void AnUnknownToolIsRejectedRatherThanIgnored()
    {
        var server = Server(out _);

        var result = server.CallTool(JsonValue.Create(1), "supocr_nope", Args("{}"));

        Assert.Contains("unknown tool", result.ToJsonString());
    }
}
