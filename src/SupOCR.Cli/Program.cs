using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SupOCR.Domain;
using SupOCR.Pgs;
using SupOCR.Rendering;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: supocr <file.sup> [--pages <dir>] [--region-images <dir>] [--max <n>] [--list]");
    return 2;
}

string path = args[0];
string? pageDir = null;
string? regionDir = null;
int maxEvents = int.MaxValue;
bool list = false;

for (int i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--pages": pageDir = args[++i]; break;
        case "--region-images": regionDir = args[++i]; break;
        case "--max": maxEvents = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--list": list = true; break;
    }
}

if (!File.Exists(path)) { Console.Error.WriteLine($"not found: {path}"); return 2; }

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

int rawRegions = regionsByEvent.Values.Sum(v => v.Count);
Console.WriteLine($"regions     : {rawRegions} in {regionsByEvent.Count} events, {emptySets} sets without visible text ({sw2.ElapsedMilliseconds} ms)");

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
    foreach (var m in merged.Where(m => m.Primary.Duration.TotalSeconds < 0.30).Take(25))
    {
        var key = string.Join("|", regionsByEvent.TryGetValue(m.Primary.EventId, out var rs)
            ? rs.Select(r => r.Shape.Key[..Math.Min(10, r.Shape.Key.Length)]) : Array.Empty<string>());
        Console.WriteLine($"  {m.Primary.Start.TotalSeconds,8:F3}-{m.Primary.End.TotalSeconds,8:F3} {m.Primary.Duration.TotalSeconds,5:F2}s {m.Primary.Bounds,-16} shape={key}");
    }
}

if (list)
{
    Console.WriteLine();
    Console.WriteLine("order  start      end        dur   regions  bounds");
    foreach (var m in merged.Take(20))
        Console.WriteLine($"{m.Primary.SourceOrder,5}  {m.Primary.Start.TotalSeconds,8:F3} {m.Primary.End.TotalSeconds,8:F3} {m.Primary.Duration.TotalSeconds,5:F2}  {m.Sources.Count,7}  {m.Primary.Bounds}");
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
    var options = new PageLayoutOptions();
    var sw3 = Stopwatch.StartNew();
    var pages = PageComposer.Compose(cropsInOrder, options, pageDir, "pages", out var aliases);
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

return 0;
