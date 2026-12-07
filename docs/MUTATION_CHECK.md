# Proving the tests can fail

Seventeen invariants, each broken on purpose, each required to fail the suite.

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

It is wired into `tools/verify.sh` as a full-run-only check, because it rewrites the tree and
takes about two minutes.
