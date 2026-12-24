using System.Text;

namespace NebulaLauncher.Core.Search;

public static class InitialMatcher
{
    public const char SymbolInitial = ';';
    private static readonly Lazy<Dictionary<int, uint>> Initials = new(Load);

    public static bool IsSupportedInitial(char initial) => initial == SymbolInitial || initial is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    public static bool Matches(string name, char initial)
    {
        if (!IsSupportedInitial(initial)) return false;
        if (initial == SymbolInitial)
        {
            // Classify the original leading character before compatibility normalization.
            // Roman/circled numbers and full-width punctuation retain their Unicode category.
            foreach (var rune in name.EnumerateRunes())
            {
                if (Rune.IsWhiteSpace(rune)) continue;
                return Rune.IsNumber(rune) || Rune.IsPunctuation(rune) || Rune.IsSymbol(rune);
            }
            return false;
        }
        initial = char.ToUpperInvariant(initial);
        // Leading whitespace and punctuation are decoration, not a searchable name character.
        foreach (var rune in name.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsPunctuation(rune) || Rune.IsSymbol(rune)) continue;
            if (rune.IsAscii) return char.ToUpperInvariant((char)rune.Value) == initial;
            return Initials.Value.TryGetValue(rune.Value, out var mask) && (mask & (1u << (initial - 'A'))) != 0;
        }
        return false;
    }

    private static Dictionary<int, uint> Load()
    {
        using var stream = typeof(InitialMatcher).Assembly.GetManifestResourceStream("NebulaLauncher.PinyinInitials")
            ?? throw new InvalidOperationException("Missing embedded pinyin initials.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var result = new Dictionary<int, uint>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 3 || line[0] is < 'A' or > 'Z' || line[1] != ':') continue;
            var bit = 1u << (line[0] - 'A');
            foreach (var rune in line.AsSpan(2).EnumerateRunes()) result[rune.Value] = result.GetValueOrDefault(rune.Value) | bit;
        }
        return result;
    }
}
