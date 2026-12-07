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

94 tests, all green.

## Not covered yet

- Full-file decode assertions (event counts per sample) — currently measured by the CLI,
  not asserted, and the sample media is not in the repository.
- MCP tool behaviour. Verified by `tools/e2e_mcp.py`, which drives 14 tools over stdio and
  asserts the observable results; it is a script, not part of `dotnet run` on the tests.
- Real agent OCR accuracy: page size, glyph height and label coverage have not been
  measured against a live vision model yet.
- Direct API OCR against the live endpoint: exercised against a geometry-accurate mock
  instead, see `docs/DIRECT_API_VERIFICATION.md`.

## Regression corpus

All nine files in `SUPaa/` must parse with zero warnings and no cue under 0.30 s. The
CLI prints `events(raw)`, `events`, `durations` and `short cues` for that check.
