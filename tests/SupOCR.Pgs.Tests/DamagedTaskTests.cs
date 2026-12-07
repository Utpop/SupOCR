using SupOCR.Application;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// One unreadable document used to abort the whole task list, so a single damaged directory
/// hid every healthy task and the tool looked broken.
/// </summary>
public class DamagedTaskTests
{
    private static TaskStore Build(out string root)
    {
        root = Path.Combine(TestPaths.Root, "supocr-dmg-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new TaskStore(root);

        // healthy
        var good = store.TaskDirectory("good");
        Directory.CreateDirectory(good);
        store.Save(new TaskDocument
        {
            TaskId = "good",
            SourcePath = Path.Combine(good, "s.sup"),
            WorkDirectory = good,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = 1920,
            VideoHeight = 1080,
            FrameRate = 23.976,
            LayoutKey = "test",
        });

        // invalid JSON
        var broken = store.TaskDirectory("broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "task.json"), "{\"TaskId\": ");

        // empty document
        var empty = store.TaskDirectory("emptydoc");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "task.json"), "");

        return store;
    }

    [Fact]
    public void OneBrokenDocumentDoesNotHideTheHealthyTasks()
    {
        var store = Build(out _);
        var service = new TaskService(store);

        var tasks = service.ListTasks();

        var only = Assert.Single(tasks);
        Assert.Equal("good", only.TaskId);
    }

    [Fact]
    public void DamagedDirectoriesAreReportedWithAReason()
    {
        var store = Build(out _);
        var service = new TaskService(store);

        var damaged = service.ListDamagedTasks();

        Assert.Equal(2, damaged.Count);
        Assert.Contains(damaged, d => d.TaskId == "broken" && d.Reason.Contains("not valid JSON"));
        Assert.Contains(damaged, d => d.TaskId == "emptydoc" && d.Reason.Contains("empty"));
    }

    [Fact]
    public void ReadingABrokenTaskSaysItExistsButCannotBeRead()
    {
        // "not found" and "found but unreadable" need different fixes; saying only the former
        // sends the user looking for the wrong problem.
        var store = Build(out _);
        var service = new TaskService(store);

        var ex = Assert.Throws<InvalidOperationException>(() => service.GetTask("broken"));
        Assert.Contains("exists but its document cannot be read", ex.Message);

        var missing = Assert.Throws<InvalidOperationException>(() => service.GetTask("nope"));
        Assert.Contains("task not found", missing.Message);
    }

    [Fact]
    public void ADamagedDirectoryCanStillBeDeleted()
    {
        var store = Build(out _);
        var service = new TaskService(store);

        service.DeleteTask("broken");

        Assert.DoesNotContain(service.ListDamagedTasks(), d => d.TaskId == "broken");
        Assert.Single(service.ListTasks());
    }

    [Fact]
    public void AMissingDocumentIsDamageNotAbsence()
    {
        // The directory exists but its document was removed: that is a damaged task, and
        // listing it as "not found" would leave the directory in place forever.
        var store = Build(out _);
        var dir = store.TaskDirectory("nodoc");
        Directory.CreateDirectory(dir);

        var service = new TaskService(store);
        var damaged = service.ListDamagedTasks();

        Assert.Contains(damaged, d => d.TaskId == "nodoc" && d.Reason == "document missing");
    }
}
