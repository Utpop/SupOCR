using SupOCR.Application;
using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Two channels share one task and take the same lease. The contract is that one page is held
/// by one owner at a time, and that an expired lease is reclaimable so a dead agent cannot
/// wedge the task. Both are load-bearing: a double handout would have two readers paying for
/// one page, and an unreclaimable lease would freeze the task forever.
/// </summary>
public class LeaseExclusivityTests
{
    private static TaskService Service(out string taskId, int pages = 8)
    {
        taskId = "lx1";
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-lx-" + Guid.NewGuid().ToString("N")[..8]));
        var dir = store.TaskDirectory(taskId);
        Directory.CreateDirectory(dir);

        var records = new List<PageRecord>();
        for (int i = 1; i <= pages; i++)
        {
            records.Add(new PageRecord
            {
                PageNumber = i,
                ImagePath = $"pages/page_{i}.png",
                ImageHash = "h" + i,
                Width = 1920,
                Height = 1280,
                Slots = new List<PageSlot>(),
            });
        }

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
            Pages = records,
        });

        return new TaskService(store);
    }

    [Fact]
    public void TwoOwnersNeverGetTheSamePage()
    {
        var service = Service(out var taskId);
        var seen = new Dictionary<int, string>();

        for (int i = 0; i < 4; i++)
        {
            var a = service.LeaseNextPage(taskId, "agent-a", TimeSpan.FromMinutes(5));
            var b = service.LeaseNextPage(taskId, "agent-b", TimeSpan.FromMinutes(5));

            foreach (var handout in new[] { a, b })
            {
                if (handout is null) continue;

                int page = handout.Page.PageNumber;
                Assert.False(seen.ContainsKey(page),
                    $"page {page} was handed to {seen.GetValueOrDefault(page)} and again to {handout.Page.LeaseOwner}");
                seen[page] = handout.Page.LeaseOwner!;
            }
        }

        Assert.Equal(8, seen.Count);
    }

    [Fact]
    public void AnExpiredLeaseGoesToTheNextOwnerOnly()
    {
        var service = Service(out var taskId);

        var dead = service.LeaseNextPage(taskId, "dead", TimeSpan.FromSeconds(-1))!;
        var live = service.LeaseNextPage(taskId, "live", TimeSpan.FromMinutes(5))!;

        Assert.Equal(dead.Page.PageNumber, live.Page.PageNumber);
        Assert.Equal("live", service.GetPage(taskId, dead.Page.PageNumber).LeaseOwner);
    }

    [Fact]
    public void ReleaseReturnsThePageToPendingAndClearsTheOwner()
    {
        var service = Service(out var taskId);
        var lease = service.LeaseNextPage(taskId, "agent", TimeSpan.FromMinutes(5))!;

        service.ReleasePage(taskId, lease.Page.PageNumber);

        var page = service.GetPage(taskId, lease.Page.PageNumber);
        Assert.Equal(PageState.Pending, page.State);
        Assert.Null(page.LeaseOwner);
        Assert.Null(page.LeaseExpiresAt);
    }

    [Fact]
    public void SubmittingAPageClearsItsLease()
    {
        // A submitted page that keeps its owner looks leased to every later reader, so the
        // task would slowly fill with phantom leases.
        var service = Service(out var taskId, pages: 1);
        var lease = service.LeaseNextPage(taskId, "agent", TimeSpan.FromMinutes(5))!;

        service.SubmitPageOcr(taskId, lease.Page.PageNumber, Array.Empty<(string, string, string?)>(), "test", null);

        var page = service.GetPage(taskId, lease.Page.PageNumber);
        Assert.Null(page.LeaseOwner);
        Assert.Null(page.LeaseExpiresAt);
    }

    [Fact]
    public void ExcludedPagesAreSkippedRatherThanReturned()
    {
        // A run that has already handled a page must not be handed it again, or a broken page
        // consumes the whole budget.
        var service = Service(out var taskId, pages: 3);
        var exclude = new HashSet<int>();

        for (int i = 0; i < 3; i++)
        {
            var handout = service.LeaseNextPage(taskId, "run", TimeSpan.FromMinutes(5), exclude);
            Assert.NotNull(handout);
            exclude.Add(handout!.Page.PageNumber);
        }

        Assert.Null(service.LeaseNextPage(taskId, "run", TimeSpan.FromMinutes(5), exclude));
    }
}
