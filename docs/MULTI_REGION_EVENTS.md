# One event, several visual blocks

A subtitle event is one composition, but a composition can hold more than one text block: a
top note above a dialogue line, or a sign beside a speaker's line. `RegionExtractor` splits
them so OCR sees two pictures instead of one stretched rectangle, and from that point on
every layer has to carry a region index.

Most of them did not, and the failure was silent.

## What was wrong

| Layer | Before | Symptom |
|---|---|---|
| `TaskDocument.Ocr` | keyed by event id | the second block overwrote the first: a line of the subtitle vanished with no error |
| review rows | one per event | the second block was unreachable in the UI |
| review decisions | keyed by event id | confirming the bottom line confirmed the top one |
| export | one row per review row | two cues at the same timestamp, in the preview as well |
| page coverage | counted events | a two-block event looked fully read when only one block had text |
| proofreading | indexed `Ocr` by event id | threw on the second block; only one block was ever sent |
| alias fill | copied from region 0 | a duplicate of the bottom block inherited the top block's text |

Measured on 怒火救援: 2917 regions across 2692 events, so roughly 225 events carry two blocks
and every one of them lost a line.

## The fix

`OcrRecord.Key(eventId, regionIndex)` returns the plain event id for region 0 and
`eventId^N` above it, so a task written before this change still loads and its single-block
rows still match. Everything else follows that key:

- `SubmitPageOcr` keys by `slot.RegionIndex`
- `BuildReviewItemsFor` emits one row per region, read from the page rather than from the OCR
  rows, so the row count is right before anything has been recognised
- decisions, suggestions and the alias fill use the same key

The alias fill needed a second fix. Its target string was `label|page|event`, and the fill
copied from region 0 of that event. For a two-block source that copied the *top* block's text
onto a duplicate of the *bottom* block: not a missing line but a wrong one, which is worse.
The target now carries the source region (`label|page|event|region`), the alias side reads
its own region from its key, and a three-part target from an older task still resolves.
- `BuildFinalLines` groups rows by event and joins them top block first into one cue
- coverage counts slots, not events

## Verified

```bash
python -u tools/probe_multi_region.py
```

Finds a real two-block event in 怒火救援, submits both labels, then checks the stored rows,
the review rows and the exported cue:

```
page 1: event e9d3c7b30abb52f7 has 2 regions
ocr rows for that event: 2 -> ["区域0的文字", "区域1的文字"]
review rows for that event: 2
exported cue: "1\n00:02:38,617 --> 00:02:44,289\n区域0的文字\n区域1的文字"
```

`MultiRegionEventTests` pins each layer, including that the preview and the export agree —
they did not, because the preview built its own cue list and emitted one cue per region.

## What was still wrong after that

Three gaps survived the region keying, and each one loses text silently.

| Gap | Symptom |
|---|---|
| one crop per event | a two-block subtitle could only be checked against its top block; the block carrying the dialogue had no picture to proofread against |
| alias fill skipped existing rows | an aliased event kept the text written before its source was read, and no later pass could correct it |
| review rows came from page slots only | an aliased event has no slot of its own, so a read row was reported as missing |

A fourth followed from the second: the alias fill is the only place where a *wrong* line could
survive a complete run. Its old rule was "never touch a row that already has text", which is
safe against double-writing and unsafe against the truth arriving late. The fill now rewrites a
row when the source disagrees and never touches a human decision.

### Crops are per region

`TaskDocument.RegionCropPath` names `regions/<eventId>.png` for region 0 and
`regions/<eventId>^N.png` above it, and `rows.tsv` carries the path in its own column. Region 0
keeps the old file name so older tasks and the review pane still resolve.

### An alias is not an orphan

`TaskDocument.EventsWithoutAnyRegion` counts events with neither a page slot nor an alias.
Those have no picture anywhere: nothing can read them, and the export still writes their row.
Aliased events are excluded on purpose — they have no slot by design, and reporting them sent a
reviewer looking for 43 holes that were not there.

## Verified

`RegionCoverageTests` pins the four behaviours: an alias is corrected once its source is read, a
human decision survives that correction, an aliased event is not reported as unreadable, and a
region above zero gets its own crop file.

Measured on the real tasks: 43 aliases in Lenny, 12 in The Killers, 9 in 鳗鱼, every one of them
identical to the set of events without a page slot — and none of them an orphan.
