using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// A page that produced nothing usable must stay Pending. Marking it Submitted drops it from
/// the work queue while every row on it is still empty, and the task then reports itself
/// finished. The mutation check found this had no test of its own: the blank-reply test only
/// looked at the rejected labels, not at the resulting page state.
/// </summary>
public class EmptyPageStateTests
{
    private static TaskService Service(out string taskId)
    {
        taskId = "eps1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-eps-" + Guid.NewGuid().ToString("N")[..8]));
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        store.Save(new TaskDocument
        {
            TaskId = taskId,
            SourcePath = Path.Combine(dir, "s.sup"),
            WorkDirectory = dir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
            Events = new List<EventRecord>
            {
                new() { EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0, VideoWidth = 1920, VideoHeight = 1080 },
                new() { EventId = "e2", StartPts = 90_000, EndPts = 180_000, SourceOrder = 1, VideoWidth = 1920, VideoHeight = 1080 },
            },
            Pages = new List<PageRecord>
            {
                new()
                {
                    PageNumber = 1, ImagePath = "pages/page_1.png", ImageHash = "h",
                    Width = 1920, Height = 1280,
                    Slots = new List<PageSlot>
                    {
                        new() { Label = "#001", EventId = "e1", RegionIndex = 0, ImageHash = "a", TopPx = 0, BottomPx = 90 },
                        new() { Label = "#002", EventId = "e2", RegionIndex = 0, ImageHash = "b", TopPx = 100, BottomPx = 190 },
                    },
                },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public void NoRowsAtAllLeavesThePagePending()
    {
        var service = Service(out var taskId);

        var outcome = service.SubmitPageOcr(taskId, 1, Array.Empty<(string, string, string?)>(), "test", null);

        Assert.Equal(0, outcome.Accepted);
        Assert.Equal(PageState.Pending, service.GetPage(taskId, 1).State);

        // And it is therefore still offered to the next run rather than counted as done.
        Assert.NotNull(service.LeaseNextPage(taskId, "later", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void UnknownLabelsOnlyLeaveThePagePending()
    {
        var service = Service(out var taskId);

        service.SubmitPageOcr(taskId, 1, new[] { ("#999", "无主文本", (string?)null) }, "test", null);

        Assert.Equal(PageState.Pending, service.GetPage(taskId, 1).State);
    }

    [Fact]
    public void OneRealRowIsEnoughToMarkThePageSubmitted()
    {
        // The rule is "nothing usable means pending", not "not everything means pending".
        var service = Service(out var taskId);

        var outcome = service.SubmitPageOcr(taskId, 1, new[] { ("#002", "只有这一行", (string?)null) }, "test", null);

        Assert.Equal(1, outcome.Accepted);
        Assert.Equal(PageState.Submitted, service.GetPage(taskId, 1).State);
    }
}
