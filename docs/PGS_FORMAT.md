# PGS format notes

## Container

```
"PG" | PTS u32be | DTS u32be | type u8 | size u16be | payload[size]
```

13 bytes of header, then the payload. A size of zero is legal and is what the End
segment carries.

| type | segment |
|---|---|
| 0x14 | Palette Definition |
| 0x15 | Object Definition |
| 0x16 | Presentation Composition |
| 0x17 | Window Definition |
| 0x80 | End of Display Set |

## Composition state

`0x80` Epoch Start and `0xC0` Epoch Continue reset the object and window stores.
`0x40` Acquisition Point and `0x00` Normal continue the current epoch.

## Object RLE (US 7912305 B1)

| code | meaning |
|---|---|
| `C` (C != 0) | one pixel of colour C |
| `00 00` | end of line |
| `00 00LLLLLL` | L pixels of colour 0, L = 1..63 |
| `00 01LLLLLL LLLLLLLL` | L pixels of colour 0, L = 64..16383 |
| `00 10LLLLLL C` | L pixels of colour C, L = 3..63 |
| `00 11LLLLLL LLLLLLLL C` | L pixels of colour C, L = 64..16383 |

The decoder clips a run that overruns the row instead of aborting, because some encoders
pad the final run of a row.

## Palette

PDS payload: `paletteId u8`, `version u8`, then entries of
`entryId u8, Y u8, Cr u8, Cb u8, alpha u8`. Colours are BT.601 studio range and are
expanded to full range on read, otherwise white text composites as grey.

## Timing

PTS is 90 kHz and 32-bit, wrapping every ~13.25 h. Values are unwrapped to 64-bit before
they reach the timeline.

An event ends when the next display set that changes the screen appears. An empty
composition is an explicit clear.

## What a subtitle event is not

A subtitle event is not a PGS object. Several objects (and several windows) compose one
screen, and the same object can back many events. Events are never merged on the basis of
sharing a bitmap.
