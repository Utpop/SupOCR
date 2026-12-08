# Two runs, one task

Several films are read at once, one agent per film. That is the normal way to use this tool, and
it is also the way text from one film ended up in another's subtitle.

## What was measured

Three films were read concurrently through three MCP servers, each with its own task id. Lenny
(1974) then came out with pages 2–12 — 113 rows — carrying dialogue from *The Killers* (1964),
108 of them byte-identical. All three tasks shared one `LayoutKey` and one label scheme,
`#001`..`#012`.

The mechanism is not a shared store; each task is its own directory. It is that a page number and
a label are only meaningful relative to the page set they were composed from, and three
concurrent runs produce three page sets that look exactly alike: same 1920x1280 canvas, same
twelve labels, same slot geometry. A batch built for one of them is indistinguishable, field by
field, from a batch built for another. What makes a wrong one *visible* is only the picture.

## The fix

`TaskDocument.CompositionToken` is generated once per composition. `supocr_get_page` returns it,
`supocr_submit_ocr` accepts it, and a submission naming a different token is refused:

```
page 28 was composed by a different run of this task (token deadbeefdeadbeef, current
b65e625502be436a); its labels no longer describe the picture that was read. Fetch the page again.
```

The token is optional, because tasks written before it existed have none and a caller that omits
it is doing what every earlier version did. It travels through `OcrRunner` too, so a page set
replaced mid-run stops the direct-API channel instead of mislabelling its output.

## The second guard: ink bands

A token catches a batch built against another *composition of the same task*. It cannot catch a
batch that carries no token, and it says nothing about a row whose text simply does not fit its
picture.

`PageSlot.InkBands` records, at composition time, how many separate lines of text the crop
actually holds. A submission whose text has more lines than the crop has bands did not come from
that crop. Those rows come back as `suspectRows`:

```json
{"page": 28, "accepted": 11, "suspectRows": ["#003: 2 lines for a 1-band picture"]}
```

They are stored, not rejected: a dense bilingual line can merge into two characters' worth of gap
and read as one band, so the count is evidence for a human, not a verdict. Zero bands means the
geometry was never recorded, which is how an older task looks, and no judgement is made.

## Verified

`RegionCoverageTests` pins the refusal and the flag, and confirms that a submission without a
token still succeeds so old tasks keep working.

Live check on a real task: a submit carrying `deadbeefdeadbeef` was refused with the message
above; the same page with its own token stored eleven rows. Page 28 of *The Killers* reports
`#003` and `#006` as two-band slots, which is what makes a two-line reading for them correct
rather than suspect.

## What this does not cover

The guard makes a mismatched submission *refusable*, not impossible to attempt. A caller that
drops the token and ignores `suspectRows` can still store a wrong row, and nothing downstream can
tell it apart from a right one. The pipeline script carries both fields; a caller writing its own
submit path has to do the same.
