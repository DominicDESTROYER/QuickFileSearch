namespace QuickFileSearch;

internal sealed record SearchQuery(List<(string Literal, string Alternate)> Terms, HashSet<string> Extensions, DateTime? ModifiedDate)
{
    private const string EnglishKeys = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.";
    private const string RussianKeys = "ёйцукенгшщзхъфывапролджэячсмитьбю";

    private static readonly HashSet<string> YesterdayWords = new(StringComparer.Ordinal)
    {
        "вчера", "вчерашний", "вчерашняя", "вчерашнее", "вчерашние", "вчерашнего",
        "вчерашней", "вчерашних", "вчерашнюю", "вчерашним", "вчерашними"
    };

    private static readonly HashSet<string> KnownExtensions = new(StringComparer.Ordinal)
    {
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "csv", "md",
        "png", "jpg", "jpeg", "webp", "zip", "7z", "rar", "mp3", "mp4"
    };

    internal static SearchQuery? Parse(string input, DateTime today)
    {
        var words = input.Replace("\"", "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var terms = new List<(string, string)>();
        var yesterday = words.Any(word => YesterdayWords.Contains(word) || YesterdayWords.Contains(SwapLayout(word)));
        var extensions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in words)
        {
            var swapped = SwapLayout(word);
            if (YesterdayWords.Contains(word) || YesterdayWords.Contains(swapped))
                continue;

            if (yesterday && (TryExtension(word, out var extension) || TryExtension(swapped, out extension)))
                extensions.Add(extension);
            else
                terms.Add((NormalizeName(word), NormalizeName(swapped)));
        }

        DateTime? modifiedDate = yesterday ? today.Date.AddDays(-1) : null;
        return terms.Count == 0 && !yesterday ? null : new SearchQuery(terms, extensions, modifiedDate);
    }

    private static bool TryExtension(string word, out string extension)
    {
        extension = word.TrimStart('.');
        if (extension == "пдф")
            extension = "pdf";
        return KnownExtensions.Contains(extension);
    }

    internal static string NormalizeName(string value) => value.ToLowerInvariant().Replace('ё', 'е');

    internal bool Matches(SearchResult file)
    {
        if (Extensions.Count > 0 && !Extensions.Contains(file.Extension))
            return false;

        foreach (var (literal, alternate) in Terms)
        {
            if (!file.SearchName.Contains(literal, StringComparison.Ordinal) &&
                (literal == alternate || !file.SearchName.Contains(alternate, StringComparison.Ordinal)))
                return false;
        }

        return true;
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
