using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>Result of walking a whole SUP file.</summary>
public sealed class PgsDocument
{
    public required IReadOnlyList<DisplaySet> DisplaySets { get; init; }
    public required IReadOnlyList<SubtitleEvent> Events { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public required int VideoWidth { get; init; }
    public required int VideoHeight { get; init; }
    public required double FrameRate { get; init; }
    public required long FirstPts { get; init; }
    public required long LastPts { get; init; }
    public required int SegmentCount { get; init; }
}

/// <summary>
/// Walks SUP segments into display sets. Epoch boundaries reset the palette and object
/// stores, exactly as a Blu-ray player would, so objects are never carried across epochs.
/// </summary>
public sealed class PgsDecoder
{
    private readonly Dictionary<int, PgsObject> _objects = new();
    private readonly Dictionary<int, PgsPalette> _palettes = new();
    private PgsPalette? _lastPalette;
    private readonly Dictionary<int, Rect> _windows = new();
    private readonly PtsUnwrapper _unwrapper = new();

    private readonly List<OdsFragment> _pendingOds = new();
    private readonly Dictionary<int, (int width, int height, List<byte> payload)> _partialObjects = new();

    /// <summary>
    /// Object-level decode problems. Collected separately and folded into the document
    /// warnings at the end, capped so a broken file does not produce thousands of lines.
    /// </summary>
    private readonly List<string> _objectWarnings = new();

    public PgsDocument DecodeFile(string path, int maxEvents = int.MaxValue)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Decode(stream, maxEvents);
    }

    public PgsDocument Decode(Stream stream, int maxEvents = int.MaxValue)
    {
        var reader = new SupReader(stream);
        var warnings = new List<string>();
        var displaySets = new List<DisplaySet>();

        PgsComposition? pendingPcs = null;
        var pendingObjects = new List<OdsFragment>();
        Dictionary<int, Rect>? pendingWindows = null;
        PgsPalette? pendingPalette = null;

        long sourceOrder = 0;
        long firstPts = -1, lastPts = 0;
        int segmentCount = 0;
        long streamLength = stream.CanSeek ? stream.Length : 0;
        int videoWidth = 1920, videoHeight = 1080;
        double frameRate = 24.0;

        foreach (var seg in reader.ReadSegments())
        {
            segmentCount++;
            long pts = _unwrapper.Unwrap(seg.RawPts);
            if (firstPts < 0) firstPts = pts;
            lastPts = Math.Max(lastPts, pts);

            switch (seg.Type)
            {
                case SegmentType.PresentationComposition:
                {
                    var pcs = SegmentParser.ParsePcs(seg.Data, pts, sourceOrder++);
                    videoWidth = pcs.VideoWidth;
                    videoHeight = pcs.VideoHeight;
                    frameRate = pcs.FrameRate;

                    if (pcs.State is CompositionState.EpochStart or CompositionState.EpochContinue)
                    {
                        _objects.Clear();
                        _partialObjects.Clear();
                        _windows.Clear();
                        _palettes.Clear();
                        _lastPalette = null;
                    }

                    pendingPcs = pcs;
                    pendingObjects.Clear();
                    pendingWindows = null;
                    pendingPalette = null;
                    break;
                }

                case SegmentType.WindowDefinition:
                    pendingWindows = SegmentParser.ParseWds(seg.Data);
                    foreach (var kv in pendingWindows) _windows[kv.Key] = kv.Value;
                    break;

                case SegmentType.PaletteDefinition:
                {
                    var pal = PgsPalette.Parse(seg.Data);
                    if (pal != null)
                    {
                        // Keyed by id: a composition names the palette it wants, and a stream
                        // may define more than one.
                        _palettes[pal.PaletteId] = pal;
                        _lastPalette = pal;
                        pendingPalette = pal;
                    }
                    break;
                }

                case SegmentType.ObjectDefinition:
                {
                    if (pendingPcs is null) break;
                    try
                    {
                        var frag = SegmentParser.ParseOds(seg.Data);
                        AssembleObject(frag);
                        pendingObjects.Add(frag);
                    }
                    catch (InvalidDataException ex)
                    {
                        warnings.Add($"ODS at offset {seg.FileOffset}: {ex.Message}");
                    }
                    break;
                }

                case SegmentType.EndOfDisplaySet:
                {
                    if (pendingPcs is null) break;

                    // A palette update re-colours what is already displayed. It carries no new
                    // picture, so it is not a new subtitle event; the timeline would otherwise
                    // gain an event every time a fade stepped its palette.
                    if (pendingPcs.PaletteUpdateOnly)
                    {
                        pendingPcs = null;
                        pendingObjects.Clear();
                        pendingWindows = null;
                        pendingPalette = null;
                        break;
                    }

                    var set = new DisplaySet
                    {
                        Composition = pendingPcs,
                        // The composition names its palette; the last one parsed is only a
                        // fallback for a stream that never declared the id it asks for.
                        Palette = _palettes.TryGetValue(pendingPcs.PaletteId, out var named)
                            ? named
                            : pendingPalette ?? _lastPalette,
                        Windows = pendingWindows ?? new Dictionary<int, Rect>(_windows),
                        Objects = new Dictionary<int, PgsObject>(_objects),
                        Pts = pts,
                    };

                    displaySets.Add(set);
                    pendingPcs = null;
                    pendingObjects.Clear();
                    pendingWindows = null;
                    pendingPalette = null;
                    break;
                }
            }
        }

        warnings.AddRange(reader.Warnings);

        if (_unwrapper.WrapCount > 0)
        {
            warnings.Add($"Timestamps wrapped {_unwrapper.WrapCount} time(s); the 32-bit 90 kHz "
                       + "counter covers about 13.25 hours. Unwrapped to a monotonic timeline.");
        }



        var events = TimelineBuilder.Build(displaySets, videoWidth, videoHeight, frameRate, maxEvents, warnings);

        // "0 events" has three very different meanings and the count alone does not say
        // which: the file is not a SUP, it is a SUP with no subtitle pictures, or the reader
        // never found a complete display set. Each gets its own sentence, because the fix
        // for each is different.
        int distinctObjectWarnings = _objectWarnings.Distinct().Count();
        warnings.AddRange(_objectWarnings.Distinct().Take(5));

        if (distinctObjectWarnings > 5)
            warnings.Add($"{distinctObjectWarnings - 5} more objects had decode problems.");

        if (segmentCount == 0)
        {
            warnings.Add(streamLength == 0
                ? "File is empty."
                : "No segments decoded. The first 13 bytes are not a SUP header "
                  + "(expected 'PG', a 90 kHz timestamp, a type byte and a size).");
        }
        else if (displaySets.Count == 0)
        {
            warnings.Add($"{segmentCount} segments read but no complete display set was assembled: "
                       + "the stream ends before an End-of-Display-Set segment.");
        }
        else if (events.Count == 0)
        {
            warnings.Add($"{displaySets.Count} display sets read but every composition was empty, "
                       + "so the file carries no subtitle pictures.");
        }

        return new PgsDocument
        {
            DisplaySets = displaySets,
            Events = events,
            Warnings = warnings,
            VideoWidth = videoWidth,
            VideoHeight = videoHeight,
            FrameRate = frameRate,
            FirstPts = firstPts < 0 ? 0 : firstPts,
            LastPts = lastPts,
            SegmentCount = segmentCount,
        };
    }

    private void AssembleObject(OdsFragment frag)
    {
        if (frag.IsFirst)
        {
            _partialObjects[frag.ObjectId] = (frag.Width, frag.Height, new List<byte>(frag.Data));
        }
        else if (_partialObjects.TryGetValue(frag.ObjectId, out var partial))
        {
            partial.payload.AddRange(frag.Data);
            _partialObjects[frag.ObjectId] = partial;
        }
        else
        {
            _partialObjects[frag.ObjectId] = (frag.Width, frag.Height, new List<byte>(frag.Data));
        }

        if (!frag.IsLast) return;

        var (width, height, payload) = _partialObjects[frag.ObjectId];
        _partialObjects.Remove(frag.ObjectId);

        if (PgsRleDecoder.TryDecode(payload.ToArray(), width, height, out var pixels, out var error))
        {
            _objects[frag.ObjectId] = new PgsObject
            {
                ObjectId = frag.ObjectId,
                Version = frag.Version,
                Width = width,
                Height = height,
                Pixels = pixels,
            };

            // A decode that succeeded but lost rows still matters: the bitmap is real but
            // incomplete, and the reader would transcribe a truncated line.
            if (error is not null) _objectWarnings.Add($"Object {frag.ObjectId} ({width}x{height}): {error}");
            return;
        }

        // Dropping the object silently made a subtitle vanish from every page while the file
        // reported zero warnings. The picture is gone; say so.
        _objectWarnings.Add($"Object {frag.ObjectId} ({width}x{height}) could not be decoded "
                          + $"({error ?? "unknown reason"}); its subtitle will be missing.");
    }
}
