using System.Globalization;

namespace QuickFileSearch;

internal sealed record SearchQuery(string Expression, DateTime? ModifiedDate)
{
    private const string EnglishKeys = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.";
    private const string RussianKeys = "ёйцукенгшщзхъфывапролджэячсмитьбю";

    private static readonly HashSet<string> YesterdayWords = new(StringComparer.Ordinal)
    {
        "вчера", "вчерашний", "вчерашняя", "вчерашнее", "вчерашние", "вчерашнего",
        "вчерашней", "вчерашних", "вчерашнюю", "вчерашним", "вчерашними"
    };

    private static readonly HashSet<string> Extensions = new(StringComparer.Ordinal)
    {
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "csv", "md",
        "png", "jpg", "jpeg", "webp", "zip", "7z", "rar", "mp3", "mp4"
    };

    internal static SearchQuery? Parse(string input, DateTime today)
    {
        var words = input.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var terms = new List<string> { "file:" };
        var yesterday = words.Any(word => YesterdayWords.Contains(word) || YesterdayWords.Contains(SwapLayout(word)));
        var extensions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in words)
        {
            var swapped = SwapLayout(word);
            if (YesterdayWords.Contains(word) || YesterdayWords.Contains(swapped))
                continue;

            if (yesterday && (TryExtension(word, out var extension) || TryExtension(swapped, out extension)))
                extensions.Add(extension);
            else if (LiteralAlternatives(word, swapped) is { } term)
                terms.Add(term);
        }

        if (extensions.Count > 0)
            terms.Add("ext:" + string.Join(';', extensions));

        DateTime? modifiedDate = yesterday ? today.Date.AddDays(-1) : null;
        if (modifiedDate is { } date)
            terms.Add("dm:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        return terms.Count == 1 ? null : new SearchQuery(string.Join(' ', terms), modifiedDate);
    }

    private static bool TryExtension(string word, out string extension)
    {
        extension = word.TrimStart('.');
        if (extension == "пдф")
            extension = "pdf";
        return Extensions.Contains(extension);
    }

    private static string? LiteralAlternatives(string word, string swapped)
    {
        // Double quotes cannot appear in Windows filenames and would end an Everything literal.
        var variants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in new[] { word.Replace("\"", ""), swapped.Replace("\"", "") })
        {
            if (text.Length == 0)
                continue;

            variants.Add(text);
            variants.Add(text.Replace('ё', 'е'));
            if (text.Contains("отчет", StringComparison.Ordinal))
                variants.Add(text.Replace("отчет", "отчёт", StringComparison.Ordinal));
        }

        var literals = variants.Select(value => $"\"{value}\"");
        return variants.Count switch
        {
            0 => null,
            1 => literals.Single(),
            _ => "<" + string.Join('|', literals) + ">"
        };
    }

    private static string SwapLayout(string word)
    {
        var hasEnglish = word.Any(ch => ch is >= 'a' and <= 'z');
        var hasRussian = word.Any(ch => ch is >= 'а' and <= 'я' or 'ё');
        if (hasEnglish == hasRussian)
            return word;

        var source = hasEnglish ? EnglishKeys : RussianKeys;
        var target = hasEnglish ? RussianKeys : EnglishKeys;
        return string.Create(word.Length, (word, source, target), static (buffer, state) =>
        {
            for (var i = 0; i < buffer.Length; i++)
            {
                var ch = state.word[i];
                var index = state.source.IndexOf(ch);
                buffer[i] = index >= 0 ? state.target[index] : ch;
            }
        });
    }
}
