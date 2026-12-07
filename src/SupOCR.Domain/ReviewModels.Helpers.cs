namespace SupOCR.Domain;

public static class ReviewSummariser
{
    public static ReviewSummary Summarise(IEnumerable<ReviewItem> items)
    {
        int total = 0, confirmed = 0, pending = 0, failed = 0, uncertain = 0, suggested = 0, missing = 0;

        foreach (var item in items)
        {
            total++;
            if (item.IsConfirmed) confirmed++;
            else pending++;

            if (item.State == ReviewState.OcrFailed) failed++;
            if (item.State == ReviewState.OcrUncertain) uncertain++;
            if (item.ProposedText.Length > 0) suggested++;
            if (string.IsNullOrWhiteSpace(item.EffectiveText)) missing++;
        }

        return new ReviewSummary(total, confirmed, pending, failed, uncertain, suggested, missing);
    }
}
