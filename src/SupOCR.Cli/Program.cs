using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SupOCR.Domain;
using SupOCR.Pgs;
using SupOCR.Rendering;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: supocr <file.sup> [--pages <dir>] [--region-images <dir>] [--max <n>] [--mode agent|document|compact] [--diag <n>] [--mismatch] [--list] [--list-short] [--at <pts>] [--at-out <dir>] [--region-crops <dir>]");
    return 2;
}

string path = args[0];
string? pageDir = null;
string? regionDir = null;
string? atPts = null;
string? atDir = null;
string? regionCropsDir = null;
int maxEvents = int.MaxValue;
int diagCount = 0;
string pageMode = "agent";
bool list = false;

for (int i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--pages": pageDir = args[++i]; break;
        case "--region-images": regionDir = args[++i]; break;
        case "--max": maxEvents = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--diag": diagCount = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--mode": pageMode = args[++i]; break;
        case "--list": list = true; break;
        case "--at": atPts = args[++i]; break;
        case "--at-out": atDir = args[++i]; break;
        case "--region-crops": regionCropsDir = args[++i]; break;
    }
}

if (!File.Exists(path)) { Console.Error.WriteLine($"not found: {path}"); return 2; }

// Sparse clip: an object whose decoded pixel extents touch its declared edge is suspect —
// PGS text objects are trimmed to the glyph box, so ink on the last row or column means the
// RLE stream was clipped or the declared size was too small.
static string InkBounds(SupOCR.Pgs.PgsObject o)
{
    int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
    for (int y = 0; y < o.Height; y++)
    {
        for (int x = 0; x < o.Width; x++)
        {
            if (o.Pixels[y * o.Width + x] == 0) continue;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
    }
    if (maxX < 0) return "empty";
    return $"{minX},{minY} {maxX - minX + 1}x{maxY - minY + 1}";
}

var sw = Stopwatch.StartNew();
var doc = new PgsDecoder().DecodeFile(path, maxEvents);
sw.Stop();

Console.WriteLine($"file        : {Path.GetFileName(path)}");
Console.WriteLine($"size        : {new FileInfo(path).Length / 1024.0 / 1024.0:F2} MiB");
Console.WriteLine($"segments    : {doc.SegmentCount}");
Console.WriteLine($"display sets: {doc.DisplaySets.Count}");
Console.WriteLine($"events(raw) : {doc.Events.Count}");
Console.WriteLine($"canvas      : {doc.VideoWidth}x{doc.VideoHeight} @ {doc.FrameRate}fps");
Console.WriteLine($"duration    : {(doc.LastPts - doc.FirstPts) / 90000.0:F1}s");
Console.WriteLine($"parse time  : {sw.ElapsedMilliseconds} ms");

// --- region extraction, grouped by event -------------------------------------
var sw2 = Stopwatch.StartNew();
var eventsByPts = doc.Events.GroupBy(e => e.StartPts).ToDictionary(g => g.Key, g => g.First());
var regionsByEvent = new Dictionary<string, List<SubtitleRegion>>();
var cropsByEvent = new Dictionary<string, List<RegionCrop>>();
int emptySets = 0;

foreach (var set in doc.DisplaySets)
{
    if (set.IsEmpty) continue;
    if (!eventsByPts.TryGetValue(set.Pts, out var evt)) continue;

    var crops = RegionExtractor.Extract(set, out _);
    if (crops.Count == 0) { emptySets++; continue; }

    var list2 = new List<SubtitleRegion>();
    var cropList = new List<RegionCrop>();
    foreach (var crop in crops)
    {
        var tagged = new SubtitleRegion
        {
            EventId = evt.EventId,
            RegionIndex = crop.Region.RegionIndex,
            Bounds = crop.Region.Bounds,
            ImageHash = crop.Region.ImageHash,
            Shape = crop.Region.Shape,
            Width = crop.Region.Width,
            Height = crop.Region.Height,
            EstimatedGlyphHeight = crop.Region.EstimatedGlyphHeight,
        };
        list2.Add(tagged);
        cropList.Add(new RegionCrop { Region = tagged, Image = crop.Image });
    }
    regionsByEvent[evt.EventId] = list2;
    cropsByEvent[evt.EventId] = cropList;

    if (evt.Bounds.IsEmpty) evt.Bounds = crops[0].Region.Bounds;
    evt.ImageHash = crops[0].Region.ImageHash;
}
sw2.Stop();

if (args.Contains("--mismatch"))
{
    // Compares the composited canvas ink against the union of extracted region boxes.
    // A region narrower than the canvas ink means the extractor lost pixels: either an
    // object was placed at the wrong origin, or a cluster boundary cut through a glyph.
    Console.WriteLine();
    Console.WriteLine("mismatch: canvas ink vs extracted regions");

    int checkedSets = 0, bad = 0;

    foreach (var set in doc.DisplaySets)
    {
        if (set.IsEmpty) continue;

        var full = SubtitleCompositor.Render(set, out _);
        var ink = full.GetContentBounds();
        if (ink.IsEmpty) continue;

        var crops = RegionExtractor.Extract(set, out _);
        if (crops.Count == 0) continue;

        checkedSets++;

        int minX = crops.Min(c => c.Region.Bounds.X);
        int minY = crops.Min(c => c.Region.Bounds.Y);
        int maxX = crops.Max(c => c.Region.Bounds.Right);
        int maxY = crops.Max(c => c.Region.Bounds.Bottom);
        var union = Rect.FromBounds(minX, minY, maxX, maxY);

        bool mismatch = Math.Abs(union.X - ink.X) > 2 || Math.Abs(union.Y - ink.Y) > 2 ||
                        Math.Abs(union.Width - ink.Width) > 2 || Math.Abs(union.Height - ink.Height) > 2;

        if (!mismatch) continue;

        bad++;
        if (bad > 15) continue;

        Console.WriteLine($"  pts={set.Pts} ink={ink} regions={union} count={crops.Count}");
        foreach (var co in set.Composition.Objects)
        {
            var dims = set.Objects.TryGetValue(co.ObjectId, out var od) ? $"{od.Width}x{od.Height}" : "(missing)";
            set.Windows.TryGetValue(co.WindowId, out var win);
            Console.WriteLine($"     obj {co.ObjectId} {dims} window={co.WindowId} {win} cropped={co.Cropped} crop={co.Crop}");
        }
    }

    Console.WriteLine($"mismatch    : {bad}/{checkedSets} sets differ by more than 2 px");
}

{
    // Whole-file check for clipped objects. PGS trims an object to its glyph box, so ink on
    // the last row or column means the bitmap was cut: either the declared size was wrong or
    // the RLE stream decoded short and the rest of the row stayed transparent.
    int objects = 0, touching = 0, empty = 0;
    var samples = new List<string>();

    foreach (var set in doc.DisplaySets)
    {
        foreach (var o in set.Objects.Values)
        {
            objects++;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (int y = 0; y < o.Height; y++)
                for (int x = 0; x < o.Width; x++)
                {
                    if (o.Pixels[y * o.Width + x] == 0) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }

            if (maxX < 0) { empty++; continue; }

            bool edge = maxX == o.Width - 1 || maxY == o.Height - 1 || minX == 0 || minY == 0;
            if (!edge) continue;

            touching++;
            if (samples.Count < 12)
                samples.Add($"obj {o.ObjectId} {o.Width}x{o.Height} ink={minX},{minY} {maxX - minX + 1}x{maxY - minY + 1} pts={set.Pts}");
        }
    }

    Console.WriteLine();
    Console.WriteLine($"edge check  : {touching}/{objects} objects touch a declared edge, {empty} empty");
    foreach (var s in samples) Console.WriteLine("  " + s);
}

if (atPts != null)
{
    // Dumps one instant: the composited canvas and every region the extractor split out of it.
    //
    // This answers the question a stored crop cannot. A task writes one crop per event, so a
    // two-block event shows only its first block and the second looks like text that came
    // from nowhere. Seeing the canvas beside the split regions says whether the two blocks
    // really were on screen together, which is the difference between a wrong cue and a cue
    // the film itself displays.
    var wanted = long.Parse(atPts, CultureInfo.InvariantCulture);
    var dir = atDir ?? "tools/at";
    Directory.CreateDirectory(dir);

    int shown = 0;
    foreach (var set in doc.DisplaySets.Where(s => !s.IsEmpty && Math.Abs(s.Pts - wanted) < 20_000))
    {
        var full = SubtitleCompositor.Render(set, out _);
        var crops = RegionExtractor.Extract(set, out _);

        Console.WriteLine();
        Console.WriteLine($"pts={set.Pts} objects={set.Composition.Objects.Count} regions={crops.Count} ink={full.GetContentBounds()}");
        foreach (var co in set.Composition.Objects)
        {
            var dims = set.Objects.TryGetValue(co.ObjectId, out var od) ? $"{od.Width}x{od.Height}" : "(missing)";
            set.Windows.TryGetValue(co.WindowId, out var win);
            Console.WriteLine($"   obj {co.ObjectId} {dims} window={co.WindowId} {win} cropped={co.Cropped}");
        }

        PngWriter.Write(Path.Combine(dir, $"pts{set.Pts}_canvas.png"), full);
        for (int i = 0; i < crops.Count; i++)
        {
            Console.WriteLine($"   region {i} bounds={crops[i].Region.Bounds} image={crops[i].Image.Width}x{crops[i].Image.Height}");
            PngWriter.Write(Path.Combine(dir, $"pts{set.Pts}_r{i}.png"), crops[i].Image);
        }

        shown++;
    }

    Console.WriteLine(shown == 0 ? $"no display set near {wanted}" : $"dumped {shown} sets to {dir}");
}

if (diagCount > 0)
{
    // Compares what the PCS says about each object against the box the extractor produced.
    // A crop that cuts through a glyph means the box is narrower than the ink, and the only
    // two candidates are the object placement and the placement-plus-crop-rectangle rule.
    Console.WriteLine();
    Console.WriteLine("diag: composition objects vs extracted regions");

    foreach (var set in doc.DisplaySets.Where(s => !s.IsEmpty).Take(diagCount))
    {
        var full = SubtitleCompositor.Render(set, out _);
        var fullInk = full.GetContentBounds();
        var crops = RegionExtractor.Extract(set, out _);

        Console.WriteLine($"  pts={set.Pts} canvasInk={fullInk} objects={set.Composition.Objects.Count} regions={crops.Count}");

        foreach (var co in set.Composition.Objects)
        {
            var hasWindow = set.Windows.TryGetValue(co.WindowId, out var win);
            var dims = set.Objects.TryGetValue(co.ObjectId, out var od) ? $"{od.Width}x{od.Height}" : "(missing)";
            var ink = set.Objects.TryGetValue(co.ObjectId, out var od2) ? InkBounds(od2) : "n/a";
            Console.WriteLine($"     obj {co.ObjectId} {dims} ink={ink} window={co.WindowId} {(hasWindow ? win.ToString() : "(none)")} cropped={co.Cropped} crop={co.Crop}");
        }

        foreach (var crop in crops)
        {
            Console.WriteLine($"     region {crop.Region.RegionIndex} bounds={crop.Region.Bounds} image={crop.Image.Width}x{crop.Image.Height}");
        }
    }
}

int rawRegions = regionsByEvent.Values.Sum(v => v.Count);
Console.WriteLine($"regions     : {rawRegions} in {regionsByEvent.Count} events, {emptySets} sets without visible text ({sw2.ElapsedMilliseconds} ms)");
Console.WriteLine($"warnings    : {doc.Warnings.Count}");
foreach (var w in doc.Warnings.Take(6)) Console.WriteLine("  ! " + w);

// Decided at the end: 0 = subtitles read, 1 = read but empty, 2 = bad usage.
// A tool that exits 0 on a file it could not read is unusable from a script, because every
// batch then looks successful.
bool readNothing = doc.Events.Count == 0;

if (readNothing)
{
    Console.WriteLine();
    Console.WriteLine("no subtitles could be read from this file; see the warnings above.");
}

// --- fade merging -------------------------------------------------------------
var merged = EventMerger.Merge(doc.Events, regionsByEvent, out int mergedAway);
Console.WriteLine($"events      : {merged.Count} after merging {mergedAway} fade frames");

var durations = merged.Select(m => (m.Primary.EndPts - m.Primary.StartPts) / 90000.0).ToList();
if (durations.Count > 0)
{
    var sorted = durations.OrderBy(d => d).ToList();
    Console.WriteLine($"durations   : min {sorted[0]:F2}s  p50 {sorted[sorted.Count / 2]:F2}s  p90 {sorted[(int)(sorted.Count * 0.9)]:F2}s  max {sorted[^1]:F2}s");
    int sub = durations.Count(d => d < 0.30);
    Console.WriteLine($"short cues  : {sub} under 0.30s");
}

// --- pages --------------------------------------------------------------------
var cropsInOrder = new List<RegionCrop>();
foreach (var m in merged.OrderBy(m => m.Primary.StartPts))
{
    if (!cropsByEvent.TryGetValue(m.Primary.EventId, out var list3)) continue;
    foreach (var crop in list3)
    {
        cropsInOrder.Add(new RegionCrop
        {
            Region = new SubtitleRegion
            {
                EventId = m.Primary.EventId,
                RegionIndex = crop.Region.RegionIndex,
                Bounds = crop.Region.Bounds,
                ImageHash = crop.Region.ImageHash,
                Shape = crop.Region.Shape,
                Width = crop.Region.Width,
                Height = crop.Region.Height,
                EstimatedGlyphHeight = crop.Region.EstimatedGlyphHeight,
            },
            Image = crop.Image,
        });
    }
}

Console.WriteLine($"ocr regions : {cropsInOrder.Count}");

if (args.Contains("--list-short"))
{
    Console.WriteLine();
    Console.WriteLine("short events (under 0.30s):");
    for (int i = 0; i < merged.Count; i++)
    {
        var m = merged[i];
        if (m.Primary.Duration.TotalSeconds >= 0.30) continue;

        // Position matters: a short cue at the very start cannot be absorbed into a previous
        // cue the way a mid-film fade step can, so it is reported with its neighbours.
        string prev = i > 0
            ? $"{merged[i - 1].Primary.Start.TotalSeconds:F3}-{merged[i - 1].Primary.End.TotalSeconds:F3}"
            : "(first)";
        string next = i + 1 < merged.Count
            ? $"{merged[i + 1].Primary.Start.TotalSeconds:F3}-{merged[i + 1].Primary.End.TotalSeconds:F3}"
            : "(last)";

        var key = string.Join("|", regionsByEvent.TryGetValue(m.Primary.EventId, out var rs)
            ? rs.Select(r => r.Shape.Key[..Math.Min(10, r.Shape.Key.Length)]) : Array.Empty<string>());

        Console.WriteLine($"  #{i,4} {m.Primary.Start.TotalSeconds,8:F3}-{m.Primary.End.TotalSeconds,8:F3} {m.Primary.Duration.TotalSeconds,5:F2}s {m.Primary.Bounds,-16} sources={m.Sources.Count} prev={prev} next={next}");
        Console.WriteLine($"        shape={key}");
    }
}

if (list)
{
    Console.WriteLine();
    Console.WriteLine("order  start      end        dur   regions  bounds");
    foreach (var m in merged.Take(20))
        Console.WriteLine($"{m.Primary.SourceOrder,5}  {m.Primary.Start.TotalSeconds,8:F3} {m.Primary.End.TotalSeconds,8:F3} {m.Primary.Duration.TotalSeconds,5:F2}  {m.Sources.Count,7}  {m.Primary.Bounds}");
}

if (regionCropsDir != null)
{
    // Writes crops under the names a task uses: <eventId>.png for region 0, <eventId>^N.png
    // above it. This is what backfills the second block of a two-block event in a task
    // composed before per-region crops existed, where the dialogue line had no picture and
    // could only be proofread against the top block.
    Directory.CreateDirectory(regionCropsDir);
    int writtenCrops = 0;

    foreach (var crop in cropsInOrder)
    {
        var name = crop.Region.RegionIndex <= 0
            ? crop.Region.EventId + ".png"
            : crop.Region.EventId + "^" + crop.Region.RegionIndex + ".png";

        PngWriter.Write(Path.Combine(regionCropsDir, name), crop.Image);
        writtenCrops++;
    }

    Console.WriteLine($"region crops: {writtenCrops} into {regionCropsDir}");
}

if (regionDir != null)
{
    Directory.CreateDirectory(regionDir);
    int written = 0;
    foreach (var crop in cropsInOrder)
    {
        PngWriter.Write(Path.Combine(regionDir, $"{written:00000}_{crop.Region.ImageHash[..12]}.png"), crop.Image);
        written++;
    }
    Console.WriteLine($"region pngs : {written}");
}

if (pageDir != null)
{
    // The CLI must compose with the same preset the app and the MCP server use, or a page
    // measured here says nothing about a real task.
    var options = PageLayoutPresets.FromName(pageMode);
    if (options is null)
    {
        Console.Error.WriteLine($"unknown mode: {pageMode}; use agent, document or compact");
        return 2;
    }

    var sw3 = Stopwatch.StartNew();
    IReadOnlyList<ComposedPage> pages;
    IReadOnlyDictionary<string, (string eventId, int regionIndex, string label, int pageNumber)> aliases;

    try
    {
        Directory.CreateDirectory(pageDir);
        pages = PageComposer.Compose(cropsInOrder, options, pageDir, "pages", out aliases);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        // Writing page images is the one step that touches a path the user chose, so it is the
        // most likely place to fail. A stack trace and exit 0 is the worst answer: it looks
        // like a crash to a human and like success to a script.
        Console.Error.WriteLine($"cannot write pages to {Path.GetFullPath(pageDir)}: {ex.Message}");
        return 2;
    }

    sw3.Stop();

    int slots = pages.Sum(p => p.Page.Slots.Count);
    Console.WriteLine($"pages       : {pages.Count} composed, {slots} slots, {aliases.Count} alias events ({sw3.ElapsedMilliseconds} ms)");
    Console.WriteLine($"layout      : {options.CanvasWidth}x{options.CanvasHeight}, glyph {options.GlyphTargetHeight}px, max {options.MaxSlots} slots");
    Console.WriteLine($"slots/page  : {slots / (double)Math.Max(1, pages.Count):F1}");

    var manifest = new
    {
        Source = Path.GetFileName(path),
        LayoutKey = options.CacheKey(),
        VideoWidth = doc.VideoWidth,
        VideoHeight = doc.VideoHeight,
        AliasCount = aliases.Count,
        Pages = pages.Select(p => new
        {
            p.Page.PageNumber,
            p.Page.Width,
            p.Page.Height,
            p.Page.ImageHash,
            p.Page.ImagePath,
            Slots = p.Page.Slots.Select(s => new
            {
                s.Label, s.SlotNumber, s.EventId, s.RegionIndex, s.ImageHash, s.Scale,
                Text = new { s.TextRect.X, s.TextRect.Y, s.TextRect.Width, s.TextRect.Height },
            }),
        }),
    };

    var manifestPath = Path.Combine(pageDir, "manifest.json");
    File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

    var sizes = pages.Select(p => new FileInfo(Path.Combine(pageDir, Path.GetFileName(p.Page.ImagePath))).Length).ToList();
    if (sizes.Count > 0)
        Console.WriteLine($"page bytes  : avg {sizes.Average() / 1024:F0} KiB, max {sizes.Max() / 1024:F0} KiB");
}

// 1 means the file was read but produced no subtitles. A script batching a folder needs to
// tell that apart from success; 0 is reserved for "something was read".
return readNothing ? 1 : 0;
