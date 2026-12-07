# Architecture

## Pipeline

```
.sup file
  -> SupReader          flat 13-byte-header record stream, resyncs on corruption
  -> PgsDecoder         display sets; epoch boundaries reset palette and objects
  -> TimelineBuilder    SubtitleEvent per visible composition
  -> RegionExtractor    visual text blocks inside one event
  -> EventMerger        fade frames and cross-fade transients collapse
  -> PageComposer       N regions per labelled page image
  -> MCP get_page       page image returned as ImageContent
  -> agent vision       one line per label
  -> submit_ocr         label -> EventId lookup, unknown labels rejected
  -> review             OCR text, AI suggestion and human decision kept apart
  -> SrtWriter          confirmed text + original timestamps
```

## Two front ends, one core

`SupOCR.Application` owns every decision: task creation, page leasing, result storage,
review state, export. `SupOCR.Mcp` maps JSON-RPC onto it; `SupOCR.App` binds XAML onto it.
Neither holds business rules.

## Why pages instead of one image per cue

A feature film yields 1000-3000 cues. One tool call per cue costs a round trip and a
metadata block each. A 1920x1280 page holds 12 slots at 60 px glyph height and costs
roughly 2600 vision tokens, about 220 per cue. The real gain is that the agent answers
with plain lines instead of structured JSON, turning a structural failure into a
transcription slip that review can fix.

## Why the label column

Each slot carries a printed `#NNN`; the agent echoes it. Event mapping is a table
lookup. Without it, mapping depends on the agent not skipping or merging rows, which
fails the moment a page has an empty slot.

## Why merging is by similarity, not hash

A fade-in emits one display set per step, each with its own palette. Anti-aliased edges
move by a pixel between steps, so an exact mask hash still yields one event per frame.
The signature downsamples to a 6 px block grid and compares by Jaccard overlap (0.82
threshold). Short events under 0.30 s are then absorbed as cross-fade transients.

## Module boundaries

| Module | Owns | Must not |
|---|---|---|
| Domain | events, regions, signatures, merge rules, review model | touch IO or images |
| Pgs | container, segments, RLE, palette, timing | know about OCR |
| Rendering | compositing, cropping, page layout, PNG | change timestamps |
| Subtitles | SRT formatting and export checks | call a model |
| Application | task lifecycle, storage, review state | know about XAML or JSON-RPC |
| Mcp | tool schema, argument validation | hold business logic |
| App | windows, binding, keyboard flow | hold business logic |

## Storage

```
<data>/tasks/<taskId>/task.json      document: pages, events, ocr, suggestions, manual
<data>/tasks/<taskId>/pages/*.png    composed OCR pages
<data>/tasks/<taskId>/regions/*.png  per-event crop for the review pane
```

Writes go through a temp file and a replace. Every mutation runs inside
`TaskStore.Update`, which takes a per-task lock, so two writers cannot read the same
snapshot and overwrite each other.

Pages carry a lease. An expired lease is reclaimable, so a dead agent cannot wedge a
task. Submission is keyed by event id, so a repeated submit overwrites rather than
duplicates.

## Open items

- Direct API OCR and proofreading are implemented; neither has been run against a live
  endpoint. See `docs/DIRECT_API_VERIFICATION.md` for what a mock can and cannot prove.
- Page size is fixed by the layout key; automatic downshift on label loss is designed
  but not written.
- Export gate warns but does not block on unconfirmed rows.
