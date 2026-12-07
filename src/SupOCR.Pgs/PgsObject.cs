namespace SupOCR.Pgs;

/// <summary>A fully decoded ODS object: indexed pixels plus its palette lookup.</summary>
public sealed class PgsObject
{
    public required int ObjectId { get; init; }
    public required int Version { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>One palette entry id per pixel, row-major.</summary>
    public required byte[] Pixels { get; init; }
}
