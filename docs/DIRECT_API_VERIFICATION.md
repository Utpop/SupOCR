# Verifying the Direct API channel without spending money

The channel bills per page, so it cannot be exercised against the live endpoint casually.
Everything except the endpoint itself is still testable, and the part that matters most --
whether a returned box lands on the right subtitle -- is testable exactly.

```bash
# terminal 1
python -u tools/mock_deepseek.py 8811

# terminal 2
python -u tools/e2e_direct.py 8811
```

## Why the mock is told the slot geometry

A stub that answers with invented boxes proves the HTTP plumbing and nothing else: any
mapping bug passes, because the boxes were never tied to the page. `tools/mock_deepseek.py`
instead accepts the target page's slot bands on `POST /page` and answers with one
`<|ref|>text<|/ref|><|box|>[[x1,y1,x2,y2]]<|/box|>` whose y-range sits inside each band.

The driver reads those bands straight out of `task.json` and then checks that every label
ended up with the text the mock emitted for *that* label. A shifted pairing puts
`#002 文本` on `#001`'s event and the check fails.

## What the run proves

| Assertion | Observed |
|---|---|
| no API key means no request | `direct API needs an apiKey; nothing was called` |
| multipart upload with `purpose` and `file` | mock rejects anything else with 400 |
| leading keepalive newlines tolerated | the body starts with `\n\n` |
| box mapped to the slot that contains it | 39 labels, 40 filled (one alias), **0 mismatched** |
| a submitted page is not re-read | second call processed page 2, not page 1 |
| per-page request shape | 537 KB multipart, 39 slot labels echoed back |

## A defect this found

The first version released a failed page back to pending *inside* the same run. The lease
then handed that same page out again, so one systematically broken page consumed the whole
page budget and every page after it never got a turn. The run reported
`pagesProcessed: 1, pagesFailed: 2` on a two-page budget, which is what exposed it.

Fixed by passing the set of already-attempted page numbers into
`TaskService.LeaseNextPage`, which now skips them. `OcrRunnerFailureTests` pins both the
failure count and the engine call count so a regression cannot hide behind retries.

## A second defect this found

`OcrRunOptions.Concurrency` was declared, documented as "pages processed in parallel", and
never read. Every run was serial, which for a 98-page film means 98 round trips one after
another.

Implemented as a lease window: pages are leased `Concurrency` at a time (leasing mutates the
task document, so it stays sequential) and the network calls overlap. Two consequences had
to be handled and are now pinned by tests:

- A page that fails inside a window is released and the rest of the window is still stored.
  A whole-window exception would have thrown away pages that had already been read.
- A cancellation releases only the cancelled page. Releasing the entire window lost the
  pages that had come back successfully before the stop.

`OcrRunnerConcurrencyTests` asserts the peak in-flight count, that `Concurrency = 1` stays
serial, and that ten pages under a window of four are each submitted exactly once.

## Scale run

```bash
python -u tools/e2e_scale.py
```

Walks an entire 98-page task through MCP, labels every page, then validates the exported SRT
independently of the writer that produced it:

| Assertion | Observed |
|---|---|
| pages submitted | 98 / 98 |
| labels accepted | 1176, plus 23 aliases resolved to identical bitmaps |
| events touched | 1176 distinct, no event seen twice |
| coverage holes | 0 |
| SRT cues | 1199, in PTS order, every cue numbered consecutively |
| cues carrying their source page | 1199 |

## What remains unverified

The live endpoint's own behaviour: real box coordinates, real page limits, real billing
units. Nothing in the code needs to change for that to be tested -- point `endpoint` at
`https://api.deepseek.com/v1/tools/ocr` with a real key and run `supocr_run_direct_api`
with `limitPages: 1`.
