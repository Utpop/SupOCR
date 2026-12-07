# Test plan

## Running

```bash
dotnet run --project tests/SupOCR.Pgs.Tests
```

`dotnet test` and `dotnet vstest` both abort on this host: the test host cannot open a
handle on its parent process (Win32 error 5, access denied). The project is an
`xunit.v3` in-process runner executed through `dotnet run`, which avoids the separate
test host entirely.

## Covered

| Area | Tests |
|---|---|
| RLE | single pixel, short and long zero runs, short and long colour runs, multi-row, truncation, zero-size object |
| Palette | entry parse, studio-range expansion, alpha, unknown entry, short payload |
| PTS | monotonic pass-through, single and repeated wrap |
| Merger | consecutive identical frames merge, different text stays apart, repeated text across a gap stays apart, transients are absorbed, similarity tolerance |
| SRT | timestamp format, sort by time not input order, empty text skipped without consuming a cue number, inverted time, unconfirmed flag, line breaks preserved |

| Page layout | label never overlaps text, label stays inside its column, sequential labels, text origin past the column, duplicate bitmaps share a slot, layout key and page hash change with the settings |
| Box mapping | ref paired with the following box, a box-less ref cannot shift later lines, a box outside every slot is dropped, inverted boxes normalised, order fallback refuses uneven counts |
| DeepSeek engine | leading-newline body parsed, multipart shape, `finish_reason=length` marks truncation, 4xx not retried, 5xx retried then reported |
| Proofreading prompt | no-change token, unchanged text dropped, unknown id dropped, escaped line break, fenced output, prompt carries ids |
| OCR runner | engine receives slot geometry, a task without geometry sends no slots |
| Export gate | strict export refuses unreviewed rows, strict export succeeds after confirming, permissive export still writes, delete removes the tree |
| Rebuild | refuses without a source file, a fresh document loses stored text until restored |

| Coverage | unread pages are not low coverage, holes are reported per page, empty text counts as missing |
| Cancellation | a cancelled page returns to pending, cancelling before start leases nothing |
| Proofreading runner | proposals never become final text, decided rows are skipped, a failed batch keeps the rest, MaxEvents caps spend |
| Presets | name resolves to the right slot count, unknown names resolve to nothing, every preset fits its canvas |
| Input diagnosis | an empty file says it is empty, a non-SUP says so, a truncated stream says where it ended, segments without a complete display set are named |
| Concurrency | the window actually overlaps requests, `Concurrency = 1` stays serial, every page submitted exactly once |
| Multi-region events | both blocks survive submission, one review row each, one joined cue on export, preview matches export, decisions are per block, coverage counts slots |
| Alias fill | a duplicate inherits the matching block, not the first one; a three-part legacy target still resolves |
| Proofreading regions | both blocks are sent and stored separately, OCR text is never rewritten |
| Concurrent writes | two stores updating one task keep every write, no temp files are left behind, a throwing update still releases the lock |
| Data safety | re-import is refused and names what would be lost, explicit overwrite still works, export will not replace a non-empty file, an empty one is fine, a blank reply is rejected and leaves the page pending |
| Export timing | an overlapping cue is trimmed to the next start, a zero-length cue gets 1 ms, cues are written in start order, the trimmed file passes strict validation |
| MCP arguments | a string for an integer and a number for a string are both refused, a whole-number double is accepted, a missing argument is named, an unknown tool is rejected |
| Damaged tasks | one broken document does not hide healthy tasks, damage is reported with a reason, "unreadable" is distinguished from "not found", a damaged directory can be deleted |
| Page budget | a window larger than the budget processes exactly the budget, repeated capped runs drain every page exactly once |
| Recovery | a missing image is listed rather than discovered per page, a damaged page stays available, an expired lease can be taken again, a deleted task disappears from every listing |
| Page geometry | every slot stays inside the canvas, slots do not overlap vertically, an oversized region is shrunk not dropped, a region taller than the canvas gets its own page, composition is deterministic |
| Leasing | two owners never get the same page, an expired lease is reclaimable, release clears the owner, submit clears the lease, excluded pages are skipped |
| Backward timestamps | small drift is silent, a jump of seconds is reported with its offset, forward gaps stay silent, many jumps are summarised rather than flooding |
| Palette selection | the composition gets the palette it names, not the last parsed one; an unnamed palette falls back rather than rendering nothing |
| Palette updates | a palette update is not a new event, an ordinary composition still is, the surviving event keeps its span |
| Cropped objects | a cropped object is offset from its window, an uncropped one sits at the window origin, a zero-offset crop behaves like the corpus |
| Palette colour | red stays red and blue stays blue against known BT.601 values, neutral chroma is grey, full-range luma is not expanded twice, studio ends are black and white, a trailing fragment is ignored, a later duplicate id wins, a full 256-entry table parses |
| RLE boundaries | a run ending exactly on the last pixel decodes, a payload without a trailing end-of-line keeps what it has, an over-long run is clipped, a short object keeps the rows it has, a padded final run stays silent |
| Rebuild failure | a rebuild without a source fails before touching anything, and a failed rebuild leaves no snapshot behind |
| Transport | a garbage frame gets -32700, a batch array gets -32600, blank lines are skipped, reading continues after a bad frame, closed input ends the session, undecodable bytes are refused while valid Chinese passes through |

230 tests, all green.

`tools/mutation_check.sh` breaks twelve invariants one at a time and requires each to fail the
suite; see `docs/MUTATION_CHECK.md`.

## Not covered yet

- Full-file decode assertions (event counts per sample) — currently measured by the CLI,
  not asserted, and the sample media is not in the repository.
- MCP tool behaviour. Verified by `tools/e2e_mcp.py`, which drives 14 tools over stdio and
  asserts the observable results; it is a script, not part of `dotnet run` on the tests.
- Real agent OCR accuracy is measured by hand on three pages
  (`docs/OCR_WORKFLOW.md`: 36/36 labels, 0 misreads), not asserted in the suite, because
  only a vision model can read them.
- Desktop UI actions are verified by `tools/ui_click_test.ps1`, not by the suite
  (`docs/UI_VERIFICATION.md`).
- Direct API OCR against the live endpoint: exercised against a geometry-accurate mock
  instead, see `docs/DIRECT_API_VERIFICATION.md`.

## Current state

`tools/verify.sh` full run: **21 passed, 0 failed, 0 skipped**.

| Layer | Evidence |
|---|---|
| unit | 215 tests |
| mutation | 19 invariants broken on purpose, all caught |
| corpus | 9 real films, zero warnings, zero short cues |
| MCP | 15 tools end to end, plus 7 defect probes |
| transport | malformed frames, 2 MB frame, invalid UTF-8, stdin close |
| concurrency | two processes on one task, two owners on one page |
| Direct API | geometry-accurate mock, 39 labels, 0 mismatches |
| output | 1199 cues, strict SRT validation, 0 problems |

## Regression corpus

All nine files in `SUPaa/` must parse with zero warnings and no cue under 0.30 s. The
CLI prints `events(raw)`, `events`, `durations` and `short cues` for that check.
