namespace SupOCR.Domain;

/// <summary>Segment types as carried in the 1-byte type field of a SUP segment.</summary>
public enum SegmentType : byte
{
    PaletteDefinition = 0x14,
    ObjectDefinition = 0x15,
    PresentationComposition = 0x16,
    WindowDefinition = 0x17,
    EndOfDisplaySet = 0x80,
}

/// <summary>
/// Composition state byte of a PCS. Blu-ray PGS uses the high-nibble encoding,
/// identical in shape to the ODS "last in sequence" flags.
/// </summary>
public enum CompositionState : byte
{
    Normal = 0x00,
    AcquisitionPoint = 0x40,
    EpochStart = 0x80,
    EpochContinue = 0xC0,
}

/// <summary>Why an event's end timestamp is what it is.</summary>
public enum EndTimeSource
{
    /// <summary>A later display set superseded this composition at that PTS.</summary>
    SupersededByPts,

    /// <summary>An explicit empty composition (clear screen) closed it.</summary>
    ClearedByEmptyComposition,

    /// <summary>No successor existed; end was inferred.</summary>
    Inferred,
}

/// <summary>Parse outcome for one subtitle event; failures are surfaced, never swallowed.</summary>
public enum EventParseStatus
{
    Ok,
    ZeroDuration,
    MissingObject,
    DecodeFailed,
    OutOfBounds,
}
