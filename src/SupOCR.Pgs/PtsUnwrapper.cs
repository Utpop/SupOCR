namespace SupOCR.Pgs;

/// <summary>
/// PGS timestamps are 32-bit at 90 kHz, wrapping every ~13.25 hours. Blu-ray features
/// are shorter than that, but malformed or concatenated streams are not, so every
/// timestamp is unwrapped to a monotonic 64-bit value before it reaches the timeline.
/// </summary>
public sealed class PtsUnwrapper
{
    private const long Wrap = 1L << 32;

    private long _lastRaw = -1;
    private long _wrapCount;

    /// <summary>
    /// How many times the 32-bit timestamp counter has wrapped.
    ///
    /// Not an error: the format wraps every ~13.25 hours and a long stream legitimately
    /// crosses it. It is worth reporting, though, because anyone reading a timestamp from
    /// this file needs to know the clock went round.
    /// </summary>
    public long WrapCount => _wrapCount;

    public long Unwrap(long raw)
    {
        if (raw is < 0 or >= Wrap)
        {
            raw %= Wrap;
        }

        if (_lastRaw >= 0 && raw < _lastRaw - (Wrap / 2))
        {
            _wrapCount++;
        }

        _lastRaw = raw;
        return raw + _wrapCount * Wrap;
    }
}
