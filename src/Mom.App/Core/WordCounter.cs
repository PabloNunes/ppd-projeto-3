using System.Text;
using System.Text.RegularExpressions;

namespace Mom.App.Core;

internal sealed class WordCounter
{
    private readonly (string Keyword, Regex Pattern)[] _patterns;

    public WordCounter(IEnumerable<string> keywords)
    {
        ArgumentNullException.ThrowIfNull(keywords);

        _patterns = keywords.Select(keyword =>
        {
            var normalized = keyword.Normalize(NormalizationForm.FormC);
            var pattern = $@"(?<![\p{{L}}\p{{M}}\p{{Nd}}]){Regex.Escape(normalized)}(?![\p{{L}}\p{{M}}\p{{Nd}}])";
            return (normalized, new Regex(pattern,
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }).ToArray();
    }

    public Dictionary<string, long> Count(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var normalizedLine = line.Normalize(NormalizationForm.FormC);
        var counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        foreach (var (keyword, pattern) in _patterns)
        {
            counts.Add(keyword, pattern.Matches(normalizedLine).Count);
        }

        return counts;
    }
}
