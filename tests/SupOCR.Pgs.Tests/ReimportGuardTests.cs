using SupOCR.Application;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ReimportGuardTests
{
    private static string SupFile()
    {
        // The guard runs before parsing, so the file only has to exist.
        var dir = Path.Combine(TestPaths.Root, "supocr-re-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "sample.sup");
        File.WriteAllBytes(path, Array.Empty<byte>());
        return path;
    }

    [Fact]
    public void ReimportingOverAFreshTaskIsRefused()
    {
        // The task id comes from the source path, so a second open lands on the first task.
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-re2-" + Guid.NewGuid().ToString("N")[..8]));
        var service = new TaskService(store);
        var source = SupFile();

        service.CreateTask(source, "re1");

        var ex = Assert.Throws<InvalidOperationException>(() => service.CreateTask(source, "re1"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public void TheRefusalNamesWhatWouldBeLost()
    {
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-re3-" + Guid.NewGuid().ToString("N")[..8]));
        var service = new TaskService(store);
        var source = SupFile();

        service.CreateTask(source, "re2");

        // Put a row and a decision into the existing task, then try to re-import.
        store.Update("re2", doc =>
        {
            doc.Events.Add(new EventRecord
            {
                EventId = "e1", StartPts = 0, EndPts = 90_000, SourceOrder = 0,
                VideoWidth = 1920, VideoHeight = 1080,
            });
            doc.Ocr["e1"] = new OcrRecord
            {
                EventId = "e1", Text = "已识别", PageNumber = 1, Label = "#001", EngineName = "t",
            };
            doc.Manual["e1"] = new ManualRecord
            {
                EventId = "e1", FinalText = "定稿", Origin = Domain.TextOrigin.Manual,
            };
            return true;
        });

        var ex = Assert.Throws<InvalidOperationException>(() => service.CreateTask(source, "re2"));

        // A message that only says "exists" would make the user guess whether it matters.
        Assert.Contains("1 recognised rows", ex.Message);
        Assert.Contains("1 human decisions", ex.Message);
        Assert.Contains("supocr_rebuild_pages", ex.Message);

        // Nothing was touched.
        Assert.Single(store.Load("re2")!.Ocr);
    }

    [Fact]
    public void ExplicitOverwriteStillWorks()
    {
        var store = new TaskStore(Path.Combine(TestPaths.Root, "supocr-re4-" + Guid.NewGuid().ToString("N")[..8]));
        var service = new TaskService(store);
        var source = SupFile();

        service.CreateTask(source, "re3");
        service.CreateTask(source, "re3", new TaskBuildOptions { AllowOverwrite = true });

        Assert.Empty(service.GetTask("re3").Ocr);
    }
}
