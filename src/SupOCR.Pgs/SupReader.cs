using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>
/// Streams SUP segments out of a .sup file. The format is a flat record stream:
/// "PG" | PTS u32be | DTS u32be | type u8 | size u16be | payload[size].
/// </summary>
public sealed class SupReader : IDisposable
{
    public const int HeaderSize = 13;
    private const int MaxSegmentSize = 8 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly byte[] _header = new byte[HeaderSize];
    private readonly List<string> _warnings = new();

    public SupReader(Stream stream) => _stream = stream;

    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Backward jumps smaller than this are the normal small drift inside a display set.</summary>
    private const long BackwardTolerance = 90_000;

    public IEnumerable<SupSegment> ReadSegments()
    {
        long offset = 0;
        long previousPts = -1;
        int backwardJumps = 0;

        while (true)
        {
            int read = ReadFully(_header, 0, HeaderSize);
            if (read == 0) yield break;

            if (read < HeaderSize)
            {
                _warnings.Add($"Truncated segment header at offset {offset} ({read} bytes).");
                yield break;
            }

            if (_header[0] != (byte)'P' || _header[1] != (byte)'G')
            {
                long resync = Resync(offset);

                if (resync < 0)
                {
                    _warnings.Add(offset == 0
                        ? "This file does not start with a SUP header and contains no segment marker anywhere."
                        : $"Lost sync at offset {offset} and could not find another segment marker; stopping.");
                    yield break;
                }

                _warnings.Add(offset == 0
                    ? $"Skipped {resync} bytes of leading data before the first SUP segment."
                    : $"Lost sync at offset {offset}; resumed {resync - offset} bytes later.");

                offset = resync;
                _stream.Seek(resync, SeekOrigin.Begin);
                continue;
            }

            long pts = ((long)_header[2] << 24) | ((long)_header[3] << 16) | ((long)_header[4] << 8) | _header[5];
            long dts = ((long)_header[6] << 24) | ((long)_header[7] << 16) | ((long)_header[8] << 8) | _header[9];
            var type = (SegmentType)_header[10];
            int size = (_header[11] << 8) | _header[12];

            if (size > MaxSegmentSize)
            {
                _warnings.Add($"Segment at offset {offset} declares {size} bytes, which is not a plausible "
                            + "segment size; looking for the next segment.");
                long resync2 = Resync(offset + 1);
                if (resync2 < 0) yield break;
                offset = resync2;
                _stream.Seek(resync2, SeekOrigin.Begin);
                continue;
            }

            // Normalise to a signed delta: both are 32-bit counters, so a jump of 54 M is
            // simply "backwards", not a wrap.
            if (previousPts >= 0 && pts < previousPts - BackwardTolerance)
            {
                backwardJumps++;

                if (backwardJumps <= 3)
                {
                    _warnings.Add($"Timestamps go backwards at offset {offset}: "
                                + $"{previousPts / 90000.0:F3}s to {pts / 90000.0:F3}s. "
                                + "The stream was probably cut and spliced; check the first cues "
                                + "of the export against the picture.");
                }
                else if (backwardJumps == 4)
                {
                    // One note that there are more, rather than a hundred near-identical lines.
                    _warnings.Add("More backward timestamp jumps follow; only the first three are listed.");
                }
            }

            previousPts = pts;

            var data = new byte[size];
            int got = ReadFully(data, 0, size);
            if (got != size)
            {
                _warnings.Add($"The file ends mid-segment at offset {offset}: "
                            + $"{got} of {size} payload bytes are present.");
            }

            // Size-0 segments are legitimate: the End segment carries an empty payload.
            if (got == size)
            {
                yield return new SupSegment
                {
                    RawPts = pts,
                    RawDts = dts,
                    Type = type,
                    DeclaredSize = size,
                    Data = data,
                    FileOffset = offset,
                };
            }

            offset += HeaderSize + got;
            if (got != size) yield break;
        }

    }

    private int ReadFully(byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = _stream.Read(buffer, offset + total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    /// <summary>Find the next "PG" magic at or after <paramref name="from"/>; -1 if none.</summary>
    private long Resync(long from)
    {
        if (!_stream.CanSeek) return -1;
        long start = from;
        if (from > 0) start = from;
        long len = _stream.Length;
        if (start >= len) return -1;

        _stream.Seek(start, SeekOrigin.Begin);
        const int chunk = 64 * 1024;
        var buf = new byte[chunk + 1];
        long pos = start;
        int prev = -1;

        while (pos < len)
        {
            int n = _stream.Read(buf, 0, chunk);
            if (n <= 0) return -1;
            for (int i = 0; i < n; i++)
            {
                int cur = buf[i];
                if (prev == 'P' && cur == 'G') return pos + i - 1;
                prev = cur;
            }
            pos += n;
        }
        return -1;
    }

    public void Dispose() => _stream.Dispose();
}
