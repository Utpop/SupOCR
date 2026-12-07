using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SupOCR.Application;

/// <summary>
/// Connection details for the two optional channels, saved between runs.
///
/// Both channels are configured per task by hand today, which means the endpoint and the
/// key are retyped for every film. They are machine settings, not task settings, so they
/// belong in one place beside the data root rather than in each dialog.
/// </summary>
public sealed class ApiSettings
{
    public DeepSeekSettings Document { get; set; } = new();

    public ChatSettings Chat { get; set; } = new();

    public ProofreadSettings Proofread { get; set; } = new();
}

/// <summary>The per-page document OCR endpoint. It has no model to choose.</summary>
public sealed class DeepSeekSettings
{
    public string Endpoint { get; set; } = "https://api.deepseek.com/v1/tools/ocr";

    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>A chat vision model reading the same pages, billed per token.</summary>
public sealed class ChatSettings
{
    public string Endpoint { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>The proofreading endpoint. Separate from OCR: it reads text, not images.</summary>
public sealed class ProofreadSettings
{
    public string Endpoint { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public int BatchSize { get; set; } = 60;
}

/// <summary>
/// Reads and writes <see cref="ApiSettings"/> beside the task store.
///
/// A key is a credential, so it is not written in the clear. Windows DPAPI ties the
/// ciphertext to the current user account: copying the file to another machine or another
/// profile yields bytes that cannot be decrypted, which is the property worth having. If
/// protection is unavailable the value is still saved, but marked as plain so the file
/// itself says what it contains instead of pretending to be encrypted.
/// </summary>
public sealed class ApiSettingsStore
{
    private const string ProtectedPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public ApiSettingsStore(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
            throw new ArgumentException("data root is required", nameof(dataRoot));

        FilePath = Path.Combine(dataRoot, "settings.json");
    }

    /// <summary>Full path of the settings file, for a dialog that names where it went.</summary>
    public string FilePath { get; }

    /// <summary>
    /// Loads the saved settings, or defaults when the file is missing or unreadable.
    ///
    /// A damaged settings file must not stop the app from opening: the cost of falling back
    /// is retyping a key, and the cost of throwing here is a tool that will not start.
    /// </summary>
    public ApiSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new ApiSettings();

            var json = File.ReadAllText(FilePath);
            var stored = JsonSerializer.Deserialize<StoredSettings>(json, Options);
            if (stored is null) return new ApiSettings();

            return new ApiSettings
            {
                Document = new DeepSeekSettings
                {
                    Endpoint = NonEmpty(stored.Document?.Endpoint, "https://api.deepseek.com/v1/tools/ocr"),
                    ApiKey = Unprotect(stored.Document?.ApiKey),
                },
                Chat = new ChatSettings
                {
                    Endpoint = NonEmpty(stored.Chat?.Endpoint, string.Empty),
                    Model = NonEmpty(stored.Chat?.Model, string.Empty),
                    ApiKey = Unprotect(stored.Chat?.ApiKey),
                },
                Proofread = new ProofreadSettings
                {
                    Endpoint = NonEmpty(stored.Proofread?.Endpoint, string.Empty),
                    Model = NonEmpty(stored.Proofread?.Model, string.Empty),
                    ApiKey = Unprotect(stored.Proofread?.ApiKey),
                    BatchSize = stored.Proofread?.BatchSize is > 0 and var n ? n : 60,
                },
            };
        }
        catch
        {
            return new ApiSettings();
        }
    }

    /// <summary>
    /// Writes the settings atomically.
    ///
    /// The same shape as the task store: a unique temporary file, then a replace, so a crash
    /// mid-write leaves the previous settings intact rather than a truncated file that reads
    /// back as defaults.
    /// </summary>
    public void Save(ApiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var stored = new StoredSettings
        {
            Document = new StoredDeepSeek
            {
                Endpoint = settings.Document.Endpoint,
                ApiKey = Protect(settings.Document.ApiKey),
            },
            Chat = new StoredChat
            {
                Endpoint = settings.Chat.Endpoint,
                Model = settings.Chat.Model,
                ApiKey = Protect(settings.Chat.ApiKey),
            },
            Proofread = new StoredProofread
            {
                Endpoint = settings.Proofread.Endpoint,
                Model = settings.Proofread.Model,
                ApiKey = Protect(settings.Proofread.ApiKey),
                BatchSize = settings.Proofread.BatchSize,
            },
        };

        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(stored, Options));
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>
    /// True when the saved key could be protected by the current account.
    ///
    /// The settings dialog reports this rather than claiming the file is encrypted when the
    /// platform refused and the value went to disk in the clear.
    /// </summary>
    public bool CanProtectKeys => Dpapi.IsAvailable();

    private static string NonEmpty(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        return Dpapi.TryProtect(value, out var protectedText)
            ? ProtectedPrefix + protectedText
            : PlainPrefix + value;
    }

    private static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return string.Empty;

        if (stored.StartsWith(ProtectedPrefix, StringComparison.Ordinal))
        {
            var payload = stored[ProtectedPrefix.Length..];
            return Dpapi.TryUnprotect(payload, out var plain) ? plain : string.Empty;
        }

        // A value with no recognised marker is a hand-edited file; read it as written.
        return stored.StartsWith(PlainPrefix, StringComparison.Ordinal)
            ? stored[PlainPrefix.Length..]
            : stored;
    }

    private sealed class StoredSettings
    {
        public StoredDeepSeek? Document { get; set; }

        public StoredChat? Chat { get; set; }

        public StoredProofread? Proofread { get; set; }
    }

    private sealed class StoredDeepSeek
    {
        public string? Endpoint { get; set; }

        public string? ApiKey { get; set; }
    }

    private sealed class StoredChat
    {
        public string? Endpoint { get; set; }

        public string? Model { get; set; }

        public string? ApiKey { get; set; }
    }

    private sealed class StoredProofread
    {
        public string? Endpoint { get; set; }

        public string? Model { get; set; }

        public string? ApiKey { get; set; }

        public int BatchSize { get; set; }
    }
}

/// <summary>
/// DPAPI, called directly so no extra package is needed and no key material leaves the account.
///
/// CRYPTPROTECT_UI_FORBIDDEN matters: without it a protection failure can raise a system
/// prompt, which would hang a background save with a dialog nobody is looking at.
/// </summary>
internal static class Dpapi
{
    private const int UiForbidden = 0x1;

    public static bool IsAvailable()
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            return TryProtect("probe", out _);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryProtect(string plain, out string base64)
    {
        base64 = string.Empty;
        if (!OperatingSystem.IsWindows()) return false;

        var input = Encoding.UTF8.GetBytes(plain);
        var blob = Alloc(input);
        try
        {
            if (!CryptProtectData(ref blob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output))
                return false;

            try
            {
                base64 = Convert.ToBase64String(Read(output));
                return true;
            }
            finally
            {
                LocalFree(output.pbData);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(blob.pbData);
        }
    }

    public static bool TryUnprotect(string base64, out string plain)
    {
        plain = string.Empty;
        if (!OperatingSystem.IsWindows()) return false;

        byte[] input;
        try
        {
            input = Convert.FromBase64String(base64);
        }
        catch
        {
            return false;
        }

        var blob = Alloc(input);
        try
        {
            if (!CryptUnprotectData(ref blob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output))
                return false;

            try
            {
                plain = Encoding.UTF8.GetString(Read(output));
                return true;
            }
            finally
            {
                LocalFree(output.pbData);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(blob.pbData);
        }
    }

    private static DataBlob Alloc(byte[] data)
    {
        var buffer = Marshal.AllocHGlobal(data.Length);
        Marshal.Copy(data, 0, buffer, data.Length);
        return new DataBlob { cbData = data.Length, pbData = buffer };
    }

    private static byte[] Read(DataBlob blob)
    {
        var result = new byte[blob.cbData];
        Marshal.Copy(blob.pbData, result, 0, blob.cbData);
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn, string? description, IntPtr entropy, IntPtr reserved,
        IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved,
        IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);
}
