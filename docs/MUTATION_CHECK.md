# Proving the tests can fail

Twenty-five invariants, each broken on purpose, each required to fail the suite.

A test that passes when the behaviour it describes is broken is worse than no test: it buys
false confidence and hides the regression it was written for. `tools/mutation_check.sh`
breaks each invariant on purpose, runs the suite, and requires a failure.

```bash
bash tools/mutation_check.sh
```

## What it breaks

| Mutation | Rule it violates |
|---|---|
| accept an unknown label | a page label must map to an event or be rejected |
| accept blank text | whitespace is not a transcription |
| mark an empty page Submitted | a page with nothing readable stays pending |
| allow re-import | a task holding text is not replaced silently |
| export over an existing file | a save path is not permission to destroy |
| leave overlapping cues | the exported file must be playable |
| keep a leading fade frame | the first cue must not be 80 ms |
| key OCR by event only | two blocks of one event must not overwrite each other |
| accept a wrong int type | `"1"` is not `1` |
| accept a wrong string type | `40` is not `"document"` |
| retry a failed page inside one run | one broken page must not consume the budget |
| export regions separately | two blocks are one cue |
| do not shrink an oversized slot | a wide region must be scaled to fit |
| allow a slot past the canvas bottom | nothing may leave the canvas |
| hand one lease to two owners | a page is held by one channel at a time |
| leave a submitted page leased | a done page must not look busy |
| let an RLE run overflow its row | decoded pixels must stay inside the object |
| swap Cr and Cb | red text must stay red |
| skip the studio-range expansion | white text must not composite as grey |
| place a cropped object absolutely | the window origin must still apply |
| turn a palette update into an event | a re-colour is not a subtitle |
| ignore the palette id | the colours the stream names must be the colours shown |
| accept a spliced timestamp stream | a backwards jump is a broken file, not a subtitle |
| drop an undecodable object | a missing subtitle must be reported, not hidden |
| write the API key in the clear | a credential must not sit on disk as text |

## The colour pair is the instructive one

Swapping `Cr` and `Cb` turns saturated red into blue. A test written by transcribing the
conversion formula cannot catch it, because the formula would be transcribed the same way in
both places. `PaletteColourTests` therefore asserts against known BT.601 values — Y=81,
Cr=240, Cb=90 is red — rather than against the implementation.

The same applies to the studio-range expansion: the check is that Y=16 is black and Y=235 is
white, which is what a viewer sees, not what the arithmetic says.

## What it found

The first run reported one blind spot: **"mark an empty page Submitted" was not caught.**
`EmptyPageStateTests` did not exist; the blank-reply test checked the rejected labels and
never looked at the resulting page state. The rule was implemented and the observable
consequence — the page leaving the work queue — was untested.

Two more mutations could not be run for mechanical reasons and are fixed:

- mutating the `Key` helper's whole expression broke its signature and the tree stopped
  compiling, so nothing was tested
- the grouping line had gained a comment since the pattern was written

## Running it safely

The script rewrites source files. Two copies running at once restore each other's files
mid-mutation, which is how the first attempt produced nonsense results — so it takes a lock
and refuses to start if one exists, and restores `src/` from git on exit, including on a
crash.

## It deleted a fix once

The script restores `src/` with `git checkout` on exit. That is correct for its own mutations
and wrong for anything uncommitted: it silently reverted a fix that was in progress, and the
next test run failed on code that had nothing to do with the mutation.

It now refuses to start when `src/` is dirty, so the only thing git can undo is the script's own
work. The failure it caused was a useful reminder that a tool with write access to the source
tree has to be explicit about what it owns.

It is wired into `tools/verify.sh` as a full-run-only check, because it rewrites the tree and
takes about four minutes.
