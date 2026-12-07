# A spliced stream that looked healthy

`伦尼的故事` reported **zero warnings** and parsed into a plausible 1832 cues. Scanning its raw
segment headers showed 7420 backward timestamp jumps, one of which is not drift at all:

```
offset=      32 kind=0x17 pts 0        -> 53999999   delta=+53999999
offset=     116 kind=0x16 pts 53994168 -> 3753       delta=-53990415
```

A stray segment sits at 600 s before the first real one, and the stream then starts over. The
file is spliced, and the parser said nothing.

## Why the small jumps are not the problem

Most of the 7420 are microseconds: segments inside one display set share a timestamp but drift
by a tick or two (`-1`, `-46`, `-5832`). Warning on those would fire on every healthy file.
The rule is therefore a jump of more than one second backwards, which is not drift by any
reading of the format.

## What is reported now

```
warnings    : 1
  ! Timestamps go backwards at offset 116: 600.000s to 0.042s. The stream was probably
    cut and spliced; check the first cues of the export against the picture.
```

The first three jumps are named, then one line says more follow, so a badly damaged file does
not produce a hundred near-identical warnings.

## What it costs

Nothing in the output changed: the stray segment carries no composition and produces no cue, so
the export still starts at 54.033 s and the corpus still has one event fewer than 1900. The
value is that the user is told which file to look at when a subtitle appears at the wrong time.

`tools/verify.sh` now expects exactly this one warning from this one film, so a regression in
either direction — losing the warning or warning on the other eight — fails the run.

## Also worth noting

The unwrapper has always handled wraps correctly (the timeline stays monotonic and the film's
duration is 6613 s). `WrapCount` is exposed and reported when it is non-zero, but this
particular file is not a wrap case: the counter went *down*, it did not go round.
