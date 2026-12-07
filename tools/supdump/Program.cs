using System.Globalization;
using System.Text;
using SupOCR.Domain;
using SupOCR.Pgs;
using SupOCR.Rendering;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: supdump <file.sup> <out.json>");
    return 2;
}

var decoder = new PgsDecoder();
var doc = decoder.DecodeFile(args[0]);

var byComposition = new Dictionary<int, string>();
foreach (var e in doc.Events) byComposition[e.CompositionNumber] = e.EventId;

var regionsByEvent = new Dictionary<string, List<SubtitleRegion>>(StringComparer.Ordinal);
foreach (var set in doc.DisplaySets)
{
    if (set.IsEmpty) continue;
    if (!byComposition.TryGetValue(set.Composition.CompositionNumber, out var id)) continue;
    var crops = RegionExtractor.Extract(set, out _);
    if (crops.Count == 0) continue;
    if (!regionsByEvent.TryGetValue(id, out var list))
    {
        list = new List<SubtitleRegion>();
        regionsByEvent[id] = list;
    }
    foreach (var c in crops) list.Add(c.Region);
}

var merged = EventMerger.Merge(doc.Events, regionsByEvent, out int mergedAway);
var inv = CultureInfo.InvariantCulture;
var sb = new StringBuilder();
sb.Append("{").Append(Quote("mergedAway")).Append(":").Append(mergedAway).Append(",").Append(Quote("events")).Append(":[");
for (int i = 0; i < merged.Count; i++)
{
    var m = merged[i];
    if (i > 0) sb.Append(",");
    sb.Append("{");
    sb.Append(Quote("id")).Append(":").Append(Quote(m.Primary.EventId)).Append(",");
    sb.Append(Quote("start")).Append(":").Append((m.Primary.StartPts / 90000.0).ToString("F6", inv)).Append(",");
    sb.Append(Quote("end")).Append(":").Append((m.Primary.EndPts / 90000.0).ToString("F6", inv)).Append(",");
    sb.Append(Quote("sources")).Append(":").Append(m.Sources.Count).Append(",");
    sb.Append(Quote("regions")).Append(":").Append(m.Shapes.Count);
    sb.Append("}");
}
sb.Append("]}");
File.WriteAllText(args[1], sb.ToString());
Console.WriteLine("events: " + merged.Count + " mergedAway: " + mergedAway + " raw: " + doc.Events.Count);
return 0;

static string Quote(string s) => "\"" + s + "\"";