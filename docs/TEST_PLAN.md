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

54 tests, all green.

## Not covered yet

- Full-file decode assertions (event counts per sample) — currently measured by the CLI,
  not asserted, and the sample media is not in the repository.
- MCP tool behaviour. Verified by scripted JSON-RPC runs; no automated test.
- Real agent OCR accuracy: page size, glyph height and label coverage have not been
  measured against a live vision model yet.
- Direct API OCR and proofreading paths do not exist.

## Regression corpus

All nine files in `SUPaa/` must parse with zero warnings and no cue under 0.30 s. The
CLI prints `events(raw)`, `events`, `durations` and `short cues` for that check.
