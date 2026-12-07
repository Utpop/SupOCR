namespace SupOCR.Domain;

/// <summary>
/// A tolerant identity for a piece of rendered text.
///
/// An exact hash of the ink mask fails on fades: anti-aliased edges shift by a pixel every
/// frame, so five frames of one subtitle produce five different hashes. This signature
/// downsamples the mask into blocks and compares by overlap instead of equality, which
/// survives sub-pixel edge drift while still separating genuinely different lines.
/// </summary>
public sealed class ShapeSignature
{
    /// <summary>Block grid width.</summary>
    public required int GridWidth { get; init; }

    /// <summary>Block grid height.</summary>
    public required int GridHeight { get; init; }

    /// <summary>One bit per block, row-major, 1 = block contains ink.</summary>
    public required byte[] Bits { get; init; }

    /// <summary>Stable text form of the bit grid, used as a dictionary key.</summary>
    public required string Key { get; init; }

    public int InkBlocks
    {
        get
        {
            int n = 0;
            foreach (var b in Bits) n += System.Numerics.BitOperations.PopCount(b);
            return n;
        }
    }

    /// <summary>Jaccard-style overlap of the ink blocks, 0..1.</summary>
    public double Similarity(ShapeSignature other)
    {
        int shared = 0, union = 0;
        int len = Math.Min(Bits.Length, other.Bits.Length);

        for (int i = 0; i < len; i++)
        {
            shared += System.Numerics.BitOperations.PopCount((uint)(Bits[i] & other.Bits[i]));
            union += System.Numerics.BitOperations.PopCount((uint)(Bits[i] | other.Bits[i]));
        }

        if (union == 0) return 0;
        return (double)shared / union;
    }
}
