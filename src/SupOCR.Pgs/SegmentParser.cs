using System.Buffers.Binary;
using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>Payload parsers for the individual display-set segments.</summary>
internal static class SegmentParser
{
    public static PgsComposition ParsePcs(ReadOnlySpan<byte> d, long pts, long sourceOrder)
    {
        if (d.Length < 11) throw new InvalidDataException($"PCS payload too short ({d.Length} bytes)");

        int videoWidth = BinaryPrimitives.ReadUInt16BigEndian(d);
        int videoHeight = BinaryPrimitives.ReadUInt16BigEndian(d[2..]);
        int frameRateCode = d[4];
        int compositionNumber = BinaryPrimitives.ReadUInt16BigEndian(d[5..]);
        var state = (CompositionState)d[7];
        bool paletteUpdateOnly = (d[8] & 0x80) != 0;
        int paletteId = d[9];
        int objectCount = d[10];

        var objects = new List<CompositionObject>(objectCount);
        int offset = 11;
        for (int i = 0; i < objectCount; i++)
        {
            if (offset + 8 > d.Length)
            {
                throw new InvalidDataException($"PCS truncated at object {i}/{objectCount}");
            }

            int objectId = BinaryPrimitives.ReadUInt16BigEndian(d[offset..]);
            int windowId = d[offset + 2];
            bool cropped = (d[offset + 3] & 0x80) != 0;
            int x = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 4)..]);
            int y = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 6)..]);

            int w = 0, h = 0;
            if (cropped)
            {
                if (offset + 12 > d.Length) throw new InvalidDataException("PCS crop truncated");
                w = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 8)..]);
                h = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 10)..]);
                offset += 12;
            }
            else
            {
                offset += 8;
            }

            objects.Add(new CompositionObject(objectId, windowId, cropped, new Rect(x, y, w, h)));
        }

        return new PgsComposition
        {
            Pts = pts,
            CompositionNumber = compositionNumber,
            State = state,
            VideoWidth = videoWidth,
            VideoHeight = videoHeight,
            FrameRate = FrameRateFromCode(frameRateCode),
            PaletteUpdateOnly = paletteUpdateOnly,
            PaletteId = paletteId,
            Objects = objects,
            Windows = new Dictionary<int, Rect>(),
            SourceOrder = sourceOrder,
        };
    }

    public static Dictionary<int, Rect> ParseWds(ReadOnlySpan<byte> d)
    {
        var result = new Dictionary<int, Rect>();
        if (d.Length < 1) return result;

        int count = d[0];
        int offset = 1;
        for (int i = 0; i < count; i++)
        {
            if (offset + 9 > d.Length) break;
            int id = d[offset];
            int x = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 1)..]);
            int y = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 3)..]);
            int w = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 5)..]);
            int h = BinaryPrimitives.ReadUInt16BigEndian(d[(offset + 7)..]);
            result[id] = new Rect(x, y, w, h);
            offset += 9;
        }
        return result;
    }

    /// <summary>Parses one ODS. Returns the fragment plus whether it opens/closes a sequence.</summary>
    public static OdsFragment ParseOds(ReadOnlySpan<byte> d)
    {
        if (d.Length < 11) throw new InvalidDataException($"ODS payload too short ({d.Length} bytes)");

        int objectId = BinaryPrimitives.ReadUInt16BigEndian(d);
        int version = d[2];
        byte flags = d[3];
        int dataLength = (d[4] << 16) | (d[5] << 8) | d[6];
        int width = BinaryPrimitives.ReadUInt16BigEndian(d[7..]);
        int height = BinaryPrimitives.ReadUInt16BigEndian(d[9..]);

        int available = d.Length - 11;
        if (dataLength > available) dataLength = available;

        return new OdsFragment
        {
            ObjectId = objectId,
            Version = version,
            IsFirst = (flags & 0x80) != 0,
            IsLast = (flags & 0x40) != 0,
            Width = width,
            Height = height,
            Data = d.Slice(11, dataLength).ToArray(),
        };
    }

    private static double FrameRateFromCode(int code) => code switch
    {
        0x10 => 23.976,
        0x20 => 24.0,
        0x30 => 25.0,
        0x40 => 29.97,
        0x50 => 30.0,
        0x60 => 50.0,
        0x70 => 59.94,
        0x80 => 60.0,
        _ => 24.0,
    };
}

internal sealed class OdsFragment
{
    public required int ObjectId { get; init; }
    public required int Version { get; init; }
    public required bool IsFirst { get; init; }
    public required bool IsLast { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] Data { get; init; }
}
