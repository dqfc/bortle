using System.Globalization;
using System.Text;

namespace Bortle.Core;

/// <summary>Turns tag text into file names that Windows and portable players accept.</summary>
public static class Names
{
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <param name="simple">Also strips accents, typographic punctuation and symbols such as emoji.</param>
    public static string Clean(string text, int maxLength = 80, bool simple = false)
    {
        if (simple) text = Simplify(text);
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c);

        var result = Truncate(sb.ToString().Trim(), maxLength).TrimEnd(' ', '.');
        if (result.Length == 0) return "_";
        // Windows reserves these even when an extension follows.
        if (Reserved.Contains(result.Split('.')[0].TrimEnd())) result = "_" + result;
        return result;
    }

    static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        return char.IsHighSurrogate(s[max - 1]) ? s[..(max - 1)] : s[..max];
    }

    static string Simplify(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case 0x2018 or 0x2019 or 0x02BC: sb.Append('\''); continue;
                case 0x201C or 0x201D: sb.Append('\''); continue;
                case >= 0x2010 and <= 0x2015: sb.Append('-'); continue;
                case 0x2026: sb.Append("..."); continue;
                case 0xDF: sb.Append("ss"); continue;
                case 0xC6: sb.Append("AE"); continue;
                case 0xE6: sb.Append("ae"); continue;
                case 0xD8: sb.Append('O'); continue;
                case 0xF8: sb.Append('o'); continue;
                case 0x141: sb.Append('L'); continue;
                case 0x142: sb.Append('l'); continue;
            }
            if (rune.IsAscii) { sb.Append((char)rune.Value); continue; }

            // Only Latin letters lose their marks: in other scripts the marks change the letter.
            if (rune.Value is >= 0xC0 and < 0x250 or >= 0x1E00 and < 0x1F00)
            {
                foreach (var c in rune.ToString().Normalize(NormalizationForm.FormD))
                    if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
                continue;
            }
            // Outside the 16-bit range means emoji and rare characters, which many players cannot open.
            if (rune.IsBmp && (Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is
                    UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
                sb.Append((char)rune.Value);
            else sb.Append('_');
        }
        return sb.ToString();
    }

    /// <summary>Orders "2" before "10".</summary>
    public static readonly IComparer<string> Natural = Comparer<string>.Create(CompareNatural);

    static int CompareNatural(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0');
                var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                var c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : na.SequenceCompareTo(nb);
                if (c != 0) return c;
            }
            else
            {
                var c = char.ToUpperInvariant(a[i++]).CompareTo(char.ToUpperInvariant(b[j++]));
                if (c != 0) return c;
            }
        }
        var rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }
}
