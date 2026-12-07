using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class RecoveryTests
{
    private static TaskService Service(out string taskId, out string dir, bool createImage = true)
    {
        taskId = "rc1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-rc-" + Guid.NewGuid().ToString("N")[..8]));
        dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(Path.Combine(dir, "pages"));

        if (createImage)
            File.WriteAllBytes(Path.Combine(dir, "pages", "page_1.png"), new byte[] { 0x89 });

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
            },
            Pages = new List<PageRecord>
            {
                new()
                {
                    PageNumber = 1, ImagePath = "pages/page_1.png", ImageHash = "h",
                    Width = 1920, Height = 1280,
                    Slots = new List<PageSlot>
                    {
                        new() { Label = "#001", EventId = "e1", RegionIndex = 0, ImageHash = "s", TopPx = 0, BottomPx = 90 },
                    },
                },
            },
        });

        return new TaskService(store);
    }

    [Fact]
    public void AMissingImageIsListedRatherThanDiscoveredPageByPage()
    {
        var service = Service(out var taskId, out _, createImage: false);

        var missing = service.FindPagesWithoutImages(taskId);

        Assert.Equal(new[] { 1 }, missing.ToArray());
    }

    [Fact]
    public void ADamagedPageStaysAvailableForALaterRun()
    {
        // A failed read must not park the page: the only repair is to recompose, but until
        // then the page has to remain visible as outstanding work.
        var service = Service(out var taskId, out _);
        var lease = service.LeaseNextPage(taskId, "agent", TimeSpan.FromMinutes(10))!;

        service.ReleasePage(taskId, lease.Page.PageNumber);

        Assert.Equal(PageState.Pending, service.GetPage(taskId, 1).State);
    }

    [Fact]
    public void AnExpiredLeaseCanBeTakenAgain()
    {
        var service = Service(out var taskId, out _);

        var dead = service.LeaseNextPage(taskId, "dead", TimeSpan.FromSeconds(-1));
        var live = service.LeaseNextPage(taskId, "live", TimeSpan.FromMinutes(5));

        Assert.NotNull(dead);
        Assert.NotNull(live);
        Assert.Equal("live", service.GetPage(taskId, 1).LeaseOwner);
    }

    [Fact]
    public void ADeletedTaskIsGoneFromEveryListing()
    {
        var service = Service(out var taskId, out var dir);

        service.DeleteTask(taskId);

        Assert.Empty(service.ListTasks());
        Assert.Empty(service.ListDamagedTasks());
        Assert.False(Directory.Exists(dir));
    }
}
