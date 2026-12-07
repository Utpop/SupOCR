namespace SupOCR.Domain;

/// <summary>
/// One subtitle *display event*: a composition that was on screen from StartPts to EndPts.
/// Distinct from a PGS object: the same object or the same rendered bitmap may back many events.
/// </summary>
public sealed class SubtitleEvent
{
    public required string EventId { get; init; }

    /// <summary>
    /// Unwrapped 90 kHz presentation timestamp of the composition that started the event.
    ///
    /// Settable because merging can move a start: a leading fade fragment hands its start to
    /// the cue it belongs to. Only the merger writes it, and never later than the parse-time
    /// value, so a timestamp still comes from the container rather than from a model.
    /// </summary>
    public required long StartPts { get; set; }

    /// <summary>Unwrapped 90 kHz timestamp at which the event stopped being displayed.</summary>
    public long EndPts { get; set; }

    public EndTimeSource EndTimeSource { get; set; } = EndTimeSource.Inferred;

    public required int CompositionNumber { get; init; }
    public required int SourceOrder { get; init; }
    public required CompositionState State { get; init; }

    /// <summary>Bounding rectangle of all non-transparent pixels, in video coordinates.</summary>
    public Rect Bounds { get; set; }

    /// <summary>SHA-256 of the composited RGBA bitmap. Stable across re-parses of the same file.</summary>
    public string? ImageHash { get; set; }

    public int ObjectCount { get; init; }
    public int VideoWidth { get; init; }
    public int VideoHeight { get; init; }
    public EventParseStatus Status { get; set; } = EventParseStatus.Ok;
    public string? StatusDetail { get; set; }

    public TimeSpan Start => TimeSpan.FromTicks(StartPts * TimeSpan.TicksPerSecond / 90_000);
    public TimeSpan End => TimeSpan.FromTicks(EndPts * TimeSpan.TicksPerSecond / 90_000);
    public TimeSpan Duration => End - Start;

    public override string ToString()
        => $"#{SourceOrder:0000} {Start:hh\\:mm\\:ss\\.fff} -> {End:hh\\:mm\\:ss\\.fff} ({Duration.TotalSeconds:F2}s) {Bounds}";
}
