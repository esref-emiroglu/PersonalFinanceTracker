namespace PersonalFinanceTracker.Core;

internal interface IBankStatementParser
{
    string BankName { get; }
    int Priority { get; }
    bool CanParse(IReadOnlyList<PdfTextWord> allWords);
    BankStatementParseResult Parse(IReadOnlyList<PdfTextWord> allWords);
}

internal sealed record CoordinateLine(int PageNumber, double CenterY, IReadOnlyList<PdfTextWord> Words)
{
    public string Text => string.Join(" ", Words.Select(w => w.Text));
    public string NormalizedText => StatementTextNormalizer.NormalizeHomoglyphs(Text);
    public string MatchText => StatementTextNormalizer.NormalizeForMatching(Text);
}

internal static class CoordinateLineClusterer
{
    internal static IReadOnlyList<CoordinateLine> ClusterPageLines(
        IEnumerable<PdfTextWord> pageWords,
        double yTolerance = 3.5d)
    {
        var ordered = pageWords
            .Where(w => !string.IsNullOrWhiteSpace(w.Text))
            .OrderByDescending(w => w.CenterY)
            .ThenBy(w => w.Left)
            .ToList();

        if (ordered.Count == 0)
            return [];

        var buckets = new List<(int Page, double SumY, int Count, List<PdfTextWord> Words)>();
        foreach (var word in ordered)
        {
            var matchedIndex = -1;
            var bestDelta = double.MaxValue;
            for (var i = 0; i < buckets.Count; i++)
            {
                var avgY = buckets[i].SumY / buckets[i].Count;
                var delta = Math.Abs(word.CenterY - avgY);
                if (delta <= yTolerance && delta < bestDelta)
                {
                    bestDelta = delta;
                    matchedIndex = i;
                }
            }

            if (matchedIndex >= 0)
            {
                var b = buckets[matchedIndex];
                b.Words.Add(word);
                buckets[matchedIndex] = (b.Page, b.SumY + word.CenterY, b.Count + 1, b.Words);
            }
            else
            {
                buckets.Add((word.PageNumber, word.CenterY, 1, [word]));
            }
        }

        return buckets
            .OrderByDescending(b => b.SumY / b.Count)
            .Select(b => new CoordinateLine(
                b.Page,
                b.SumY / b.Count,
                b.Words.OrderBy(w => w.Left).ToList()))
            .ToList();
    }
}
