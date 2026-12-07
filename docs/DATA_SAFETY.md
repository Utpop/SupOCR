# Operations that used to destroy work

Two operations replaced files without asking. Both are normal user actions, and both were
silent about what they discarded.

## Re-importing a file over its own task

The task id is derived from the source path, so opening the same SUP twice lands on the same
task. `CreateTask` wrote a fresh document over the old one.

Measured with `tools/probe_reimport.py`:

```
before second import: {"pages": 15, "ocrResults": 40, "confirmed": 1, "manualDecisions": 1}
second import:        {"pages": 47, "ocrResults": 0,  "confirmed": 0, "manualDecisions": 0}
```

Forty recognised rows and a human decision, gone, with no prompt anywhere. The file picker
does not know what is already in the store, so nothing warned the user either.

`TaskBuildOptions.AllowOverwrite` is now off by default and the refusal names what would be
lost:

```
task imp already holds 40 recognised rows and 1 human decisions; re-importing would discard
them. Use supocr_rebuild_pages to change the page layout, or pass allowOverwrite to start over.
```

`RebuildPages` passes the flag, because it is the one caller that snapshots the document and
restores every row afterwards — that is the entire point of the call.

## Exporting onto an existing file

`SrtWriter.Write` replaced whatever was at the path. A save picker chooses where a file goes;
that is not permission to destroy what is already there, and a user pointing at the wrong
folder loses a file they may not have another copy of.

`ExportSrt` now refuses a non-empty destination unless `allowOverwrite` is set. A zero-byte
file is still writable, because that is what a picker sometimes pre-creates and there is
nothing to lose.

Both guards are covered by tests (`ReimportGuardTests`, `ExportOverwriteTests`), including the
case that matters most: after a refusal, the original data is still intact.

## A page that came back empty

A reader that returns nothing usable is the most common real failure: prose instead of the
requested rows, an output limit, or a page it simply could not read. Two things were wrong.

**Whitespace was accepted as text.** A row of spaces counted as a transcription, so
`accepted` reported success while the export had nothing to write. Rejected now.

**A page with no usable rows was still marked Submitted.** That is the worse one: the task
then reported `pendingPages: 0` and dropped out of the work queue with every row on it still
empty. Measured before the fix:

```
no rows at all        accepted=0 rejected=[]                 pendingPages=14 ocrResults=0
rows with blank text  accepted=3 rejected=[]                 pendingPages=14 ocrResults=3
unknown labels only   accepted=0 rejected=['#900']           pendingPages=14 ocrResults=3
```

A page now stays Pending unless at least one of its slots carries non-blank text, so an
unreadable page keeps coming back until it is actually read. After the fix all three cases
leave `pendingPages=15` and `ocrResults=0`: nothing was consumed.

## A file that no player can show

`ExportSrt` counted issues and wrote the file anyway. Measured with `tools/probe_edges.py`
on a document built to be awkward:

```
1  00:00:00,000 --> 00:00:01,000
2  00:00:01,000 --> 00:00:02,000
3  00:00:01,500 --> 00:00:03,000     <- starts inside cue 2
4  00:00:03,333 --> 00:00:03,333     <- zero length
```

Cue 3 overlaps cue 2, and cue 4 has no duration at all. Players flicker, drop a line, or draw
the next line over the current one.

Timestamps belong to the container and no model may change them — but a cue that runs into
the next one is a defect in the file being written, not a fact worth preserving. The export
now clips an end to the next start, gives a zero-length cue the shortest span the format can
express (1 ms), and sorts by start. The same document now produces:

```
1  00:00:00,000 --> 00:00:01,000
2  00:00:01,000 --> 00:00:01,500
3  00:00:01,500 --> 00:00:03,000
4  00:00:03,333 --> 00:00:03,334
```

`tools/validate_srt.py` reads the produced file independently of the writer and applies the
rules a player relies on: consecutive numbering, no zero-length cue, no overlap, no blank
text, no literal backslash-n. It reports 0 problems on both the awkward document and the
1199-cue full film.

## A wrong argument answered with a default

A model calling these tools can easily send `"1"` where `1` is expected. `ArgString` and
`ArgInt` used to swallow a type mismatch and return null, which every caller read as "not
supplied" and replaced with a default. Measured with `tools/probe_args.py`:

| Call | Before | After |
|---|---|---|
| `pageMode: 40` | accepted, ran in agent mode | `argument 'pageMode' must be a string, got a number` |
| `taskId: 12345` | accepted, derived an id from the path | `argument 'taskId' must be a string, got a number` |
| `pageNumber: "1"` | `page not found: 0` | `argument 'pageNumber' must be an integer, got a string` |
| `pageNumber: true` | `page not found: 0` | `argument 'pageNumber' must be an integer, got a boolean` |
| `pageNumber: 1.0` | worked | still works: a whole-number double is an integer |

The first two are the dangerous ones: they *succeeded*, so nothing told the caller its request
had been reinterpreted. The page-number cases at least failed, but with a message about a page
that was never asked for.

An empty preview is now explained instead of returning `{"srt":""}`, which read as a broken
tool rather than "nothing has been recognised yet":

```json
{"srt":"","cues":0,"recognised":0,"missingText":573,"note":"no row has text yet; nothing was recognised for this task"}
```

## One damaged directory hiding every task

`TaskStore.Load` threw on invalid JSON, and `ListTasks` called it for every id, so a single
corrupt `task.json` made the whole list fail:

```
list_tasks  ERROR -32603: Expected start of a property name or value...
```

Every healthy task became unreachable through both front ends. Measured with
`tools/probe_damaged.py`, which plants an invalid document, an empty one, and a directory whose
document is missing:

| Call | Before | After |
|---|---|---|
| `list_tasks` | error, nothing listed | the healthy task |
| `list_damaged_tasks` | did not exist | 3 entries with a reason each |
| `status broken` | JSON parser error | "exists but its document cannot be read (not valid JSON …)" |
| `status missing` | "task not found" | unchanged: it really is absent |

`Load` no longer throws; `TryLoad` reports why. `GetTask` distinguishes "not found" from
"found but unreadable", because one needs a re-import and the other needs a repair. Damage is
its own tool rather than a changed shape for `list_tasks`, so no existing caller breaks.

A directory whose document is gone is also reported: it is invisible to `ListTaskIds`, which
only lists openable tasks, so nothing would ever have offered to clean it up.

## A page stranded at the budget boundary

`OcrRunOptions.LimitPages` is a hard cap, and the lease window has to respect it. It added
pages to its "already attempted" set as soon as the lease succeeded, so a page leased just
past the boundary was released and then permanently excluded — one page short, silently, and
only sometimes, which is why a flaky test rather than a report found it.

The set now means "handled in this run": added on success and on failure, never on a lease
that is given back, and never on cancellation. Two tests pin it: a window of 5 against a budget
of 7 processes exactly 7, and six capped runs of 4 over 12 pages drain every page exactly once
with a seventh run finding nothing left.

## Errors that did not say what to do

Two failures were correct and useless.

**A missing page image** reported the path and stopped. The page was already leased, so the
caller was left with a stuck page and no recovery. It now names the page and the repair, and
`supocr_get_status` lists every affected page so the decision can be made in one call:

```json
{"pagesMissingImages": [1]}
```

```
page 1 image is missing: ...\pages\page_00001_....png. Recompose this task with
supocr_rebuild_pages, which recreates every page image and keeps the text already recognised.
```

The page itself stays `Pending` throughout, so restoring the file and retrying works — verified
by deleting the image, calling `get_page`, putting the file back, and calling again.

**The CLI exited 0 on a file it could not read.** `supocr empty.sup` printed
"no subtitles could be read from this file" and returned success, so a script batching a folder
could not tell a good file from a broken one. The codes are now:

| Code | Meaning |
|---|---|
| 0 | subtitles were read |
| 1 | the file was read but produced no subtitles |
| 2 | bad usage, missing file, unknown page mode |

The first attempt at this was wrong in an instructive way: `return 1` sat inside the analysis
section of a top-level-statements program, so it only skipped the rest of that section and the
final `return 0` still won. The exit code is now decided once, at the end.

## A rebuild that dies halfway

Rebuild is the riskiest operation here: it replaces the task document with a fresh one and
then restores every OCR row, proposal and decision into it. Between those two steps the
document on disk is empty of text. If anything throws in that window the user sees a task
that has lost all its work.

Three things were wrong and are now fixed:

| Problem | Consequence | Fix |
|---|---|---|
| the snapshot had a fixed name | two concurrent rebuilds overwrote each other's backup, and the failing one restored the other's document | unique name per call |
| a throw from composition left the fresh document in place | the task looked empty | the snapshot is copied back before the error propagates |
| a failed attempt left its snapshot behind | one stray file per failure, forever | removed in both the success and the failure path |

Measured with `tools/probe_rebuild_die.py`, which makes the page directory unwritable so
composition throws:

```
before: ocr=40 pages=15
rebuild: Cannot create '...\pages' because a file or directory with the same name already exists
after:  ocr=40 pages=15
text preserved: True
leftover backups: []
```

A successful rebuild leaves no snapshot either, and the full-film rebuild still preserves
both blocks of a two-block event, the human decision and its per-block confirmed state.

## The CLI printing a stack trace and exiting 0

`--pages /unwritable/path` produced an unhandled exception: a stack trace on stderr, and exit
code 0. That is the worst possible combination — it looks like a crash to a human and like
success to a script.

Writing page images is the one CLI step that touches a path the user chose, so it is the most
likely place to fail. It is now caught and reported:

```
cannot write pages to C:\nonexistent-root\pages: Access to the path is denied.
```

with exit code 2. A writable path still exits 0.
