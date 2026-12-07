namespace SupOCR.Rendering;

/// <summary>
/// Page geometry for the two reading modes.
///
/// They differ because the readers differ, not because of taste:
///
/// * Agent mode. A chat model is asked to echo one printed label per row. Every extra row
///   is another chance to skip, renumber, or hit an output limit, so accuracy falls as the
///   page grows. The size that was actually read correctly end to end is 12 slots on a
///   1280 px canvas, and that is what agent mode keeps.
///
/// * Document OCR mode. DeepSeek's /v1/tools/ocr returns every text box on the page with
///   normalised coordinates and bills **per page**. There is no per-row instruction to
///   follow and no token budget proportional to rows, so a taller page is free accuracy
///   wise and strictly cheaper. 40 slots on a 3280 px canvas cuts a 1200-event film from
///   98 pages to 30.
///
/// Setting the tall page in agent mode would save nothing (the agent bills per token, not
/// per page) and would risk the label contract, so the modes are kept apart on purpose.
/// </summary>
public static class PageLayoutPresets
{
    /// <summary>12 slots on 1920x1280. Measured: 12/12 labels recovered, 0 misreads.</summary>
    public static PageLayoutOptions Agent { get; } = new()
    {
        CanvasWidth = 1920,
        CanvasHeight = 1280,
        MaxSlots = 12,
        GlyphTargetHeight = 60,
        LabelColumnWidth = 120,
        LabelGlyphSize = 28,
        LabelGap = 16,
        LayoutVersion = 2,
    };

    /// <summary>40 slots on 1920x3280. Per-page billing makes the extra height free.</summary>
    public static PageLayoutOptions DocumentOcr { get; } = new()
    {
        CanvasWidth = 1920,
        CanvasHeight = 3280,
        MaxSlots = 40,
        GlyphTargetHeight = 60,
        LabelColumnWidth = 120,
        LabelGlyphSize = 28,
        LabelGap = 16,
        LayoutVersion = 3,
    };

    /// <summary>
    /// 8 slots on 1920x1280, for a reader that keeps losing labels at 12.
    ///
    /// This exists because label loss is not a hypothesis: a chat model occasionally skips a
    /// row, and the only fixes are a smaller page or a different reader. Shrinking the page
    /// costs more calls but keeps the label contract, which is worth more than the calls.
    /// </summary>
    public static PageLayoutOptions Compact { get; } = new()
    {
        CanvasWidth = 1920,
        CanvasHeight = 1280,
        MaxSlots = 8,
        GlyphTargetHeight = 60,
        LabelColumnWidth = 120,
        LabelGlyphSize = 28,
        LabelGap = 16,
        LayoutVersion = 2,
    };

    /// <summary>Picks the preset for an engine's preferred slot count.</summary>
    public static PageLayoutOptions ForSlots(int slots) => slots >= 24 ? DocumentOcr : slots <= 8 ? Compact : Agent;

    /// <summary>Resolves a page-mode name as the CLI, MCP server and app spell it.</summary>
    public static PageLayoutOptions? FromName(string? name) => name?.ToLowerInvariant() switch
    {
        "agent" => Agent,
        "document" => DocumentOcr,
        "compact" => Compact,
        _ => null,
    };
}
