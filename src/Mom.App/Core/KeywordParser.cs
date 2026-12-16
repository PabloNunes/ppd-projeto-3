using System.Text;

namespace Mom.App.Core;

internal static class KeywordParser
{
    public static string[] Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var keywords = input.Split(',', StringSplitOptions.TrimEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < keywords.Length; index++)
        {
            var keyword = keywords[index].Normalize(NormalizationForm.FormC);
            if (string.IsNullOrWhiteSpace(keyword) || keyword.Any(char.IsControl))
            {
                throw new ArgumentException("Informe palavras válidas, separadas por vírgula.");
            }

            if (!seen.Add(keyword))
            {
                throw new ArgumentException($"A palavra-chave \"{keyword}\" foi informada mais de uma vez.");
            }

            keywords[index] = keyword;
        }

        return keywords;
    }
}
