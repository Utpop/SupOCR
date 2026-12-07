using SupOCR.Application;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// The settings file is the only place a credential is stored, so its two failure modes
/// matter: a key that survives a restart, and a key that does not land on disk in the clear.
/// </summary>
public sealed class ApiSettingsTests : IDisposable
{
    private readonly string _root;

    public ApiSettingsTests()
    {
        // Temp is not writable from the test host on this machine; TestPaths.Root is the
        // directory the rest of the suite already uses for scratch state.
        _root = Path.Combine(TestPaths.Root, "supocr-settings-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void Missing_file_yields_defaults()
    {
        var store = new ApiSettingsStore(_root);
        var settings = store.Load();

        Assert.Equal("https://api.deepseek.com/v1/tools/ocr", settings.Document.Endpoint);
        Assert.Equal(string.Empty, settings.Document.ApiKey);
        Assert.Equal(60, settings.Proofread.BatchSize);
    }

    [Fact]
    public void Saved_values_come_back_unchanged()
    {
        var store = new ApiSettingsStore(_root);
        var settings = new ApiSettings();
        settings.Document.ApiKey = "sk-document";
        settings.Chat.Endpoint = "https://example.test/v1/chat";
        settings.Chat.Model = "vision-mini";
        settings.Chat.ApiKey = "sk-chat";
        settings.Proofread.Endpoint = "https://example.test/v1/chat";
        settings.Proofread.Model = "proof";
        settings.Proofread.ApiKey = "sk-proof";
        settings.Proofread.BatchSize = 25;

        store.Save(settings);

        var loaded = new ApiSettingsStore(_root).Load();
        Assert.Equal("sk-document", loaded.Document.ApiKey);
        Assert.Equal("https://example.test/v1/chat", loaded.Chat.Endpoint);
        Assert.Equal("vision-mini", loaded.Chat.Model);
        Assert.Equal("sk-chat", loaded.Chat.ApiKey);
        Assert.Equal("sk-proof", loaded.Proofread.ApiKey);
        Assert.Equal(25, loaded.Proofread.BatchSize);
    }

    [Fact]
    public void Key_is_not_stored_in_the_clear()
    {
        var store = new ApiSettingsStore(_root);
        var settings = new ApiSettings();
        settings.Document.ApiKey = "sk-must-not-appear";

        store.Save(settings);

        var text = File.ReadAllText(store.FilePath);
        Assert.DoesNotContain("sk-must-not-appear", text);
    }

    [Fact]
    public void Damaged_file_does_not_stop_the_app()
    {
        var store = new ApiSettingsStore(_root);
        File.WriteAllText(store.FilePath, "{ this is not json");

        var settings = store.Load();

        Assert.Equal("https://api.deepseek.com/v1/tools/ocr", settings.Document.Endpoint);
    }

    [Fact]
    public void Empty_key_round_trips_as_empty()
    {
        var store = new ApiSettingsStore(_root);
        store.Save(new ApiSettings());

        var loaded = new ApiSettingsStore(_root).Load();

        Assert.Equal(string.Empty, loaded.Document.ApiKey);
        Assert.Equal(string.Empty, loaded.Proofread.ApiKey);
    }

    [Fact]
    public void Hand_edited_plain_key_is_read_as_written()
    {
        var store = new ApiSettingsStore(_root);
        File.WriteAllText(store.FilePath,
            "{\"document\":{\"endpoint\":\"https://x.test\",\"apiKey\":\"plain:sk-by-hand\"}}");

        var loaded = store.Load();

        Assert.Equal("sk-by-hand", loaded.Document.ApiKey);
        Assert.Equal("https://x.test", loaded.Document.Endpoint);
    }
}
