# Blank window: what was ruled out

The desktop app launched, logged every lifecycle step, and showed an empty white client area
while working correctly underneath. Recorded because a blank window looks like a crash and
the difference matters for anyone debugging this later.

## Evidence

| Probe | Result |
|---|---|
| Construction log | `ctor` → `icon-done` → `done` → `activated` → `loaded` → `launched ok` |
| UI Automation element count | 285 descendants, 14 buttons, correct names |
| UI Automation rectangles | window 1750x1025 at 375,208; buttons at real coordinates |
| Runtime layout sizes | root 1485x806, list 288x680, image pane 556x636, detail 580x88 |
| Buttons invoked through UIA | `确认原文` wrote a decision to `task.json` |
| Screen capture | uniform white below the title bar |
| `PrintWindow` capture | also white |
| Force resize + `RedrawWindow` | still white |
| `git stash` of the app code on the same machine | still white |

## What that rules out

The element tree exists, has correct sizes, and responds to clicks, so this is not a layout
collapse, not a missing XAML resource, and not a handler that throws during construction. The
app is functional; only the composed frame is never presented.

It is also not a regression from this repository's changes: an earlier commit, built and run
on the same machine, shows the same behaviour.

## Consequence

Every app-side behaviour is verified through UI Automation against the live process
(`docs/UI_VERIFICATION.md`), which exercises the real handlers and reads the real task file.
Screenshots are not used as evidence for anything but geometry, because on this machine they
cannot see the UI.

The one change kept from the investigation is real regardless: `FitToScreen` now runs on a
low-priority dispatcher turn instead of inside `Loaded`. Resizing a window before its first
frame has been produced is a known way to disturb composition, so the app no longer does it.
