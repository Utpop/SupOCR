# Two writers, one task

The MCP server and the desktop app share one task store. Each opens its own
`TaskStore`, each holds its own per-task monitor, and each does read-modify-write on the same
`task.json`. The monitor is per process, so it serialises nothing across them.

## What was measured

```bash
python -u tools/e2e_race.py
```

Two MCP servers, both submitting different pages of one task at the same time:

| State | Submitted pages | Rows stored | Rows lost |
|---|---|---|---|
| fixed temp name `task.json.tmp` | 10 | 351 of 390 | 39, plus a `FileNotFound` on the temp file |
| unique temp name per write | 10 | 195 of 390 | 195, no error at all |
| unique temp name + cross-process lock | 10 | 390 of 390 | none |

The middle row is the dangerous one. Making the publish atomic stopped the crash but left a
lost update that reported success: both processes loaded the same snapshot, each applied its
own changes, and the second write replaced the first's document. Every row in the loser's
page was gone, and neither side saw an error.

## The fix

`TaskStore.Update` now takes an exclusive handle on `.update.lock` beside the task document
before reading, and releases it after saving. Unique temp names are kept, because they make
the publish itself safe; the lock is what makes the whole sequence safe.

The wait is bounded at roughly six seconds of 10 ms retries, so a crashed writer whose handle
the OS has already released cannot wedge the tool.

`ConcurrentWriteTests` stands in for two processes with two store instances over one root,
runs 20 interleaved updates from two threads, and asserts that all 20 rows survive. Two more
tests cover the two ways a lock can be worse than no lock: a leftover temp file, and a lock
that is not released when the mutation throws.

## What the lock does not cover

A lock makes two writers to one task safe. It says nothing about two writers to two tasks whose
page sets look identical, which is how one film's dialogue reached another film's subtitle when
three were read at once. That is a different problem with a different fix: a composition token
plus an ink-band check. See `docs/RUN_ISOLATION.md`.
