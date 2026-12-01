using System.Globalization;
using System.Text;

namespace YoursTruly.Core.Domain;

/// <summary>A name reduced to what a person would call the same name: no capitals, no
/// accents, one kind of apostrophe, one kind of dash, single spaces.
///
/// "O'Brien" and "O’Brien" are the same person typed on two different keyboards, and
/// so are "Zoë" and "Zoe", and a name with a double space in it. Matching an import,
/// sorting the list and searching it all use this one fold, so a person the importer
/// thinks is the same one is also the one the search box finds.</summary>
public static class TextFold
{
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var decomposed = text.Normalize(NormalizationForm.FormKC).Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);

        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.Format)
                continue;

            if (char.IsWhiteSpace(c))
            {
                if (folded.Length > 0 && folded[^1] != ' ') folded.Append(' ');
                continue;
            }

            switch (c)
            {
                case '‘' or '’' or '‛' or 'ʼ' or 'ʻ' or '`' or '´' or '′':
                    folded.Append('\'');
                    break;
                case >= '‐' and <= '―' or '−' or '﹘' or '﹣' or '－':
                    folded.Append('-');
                    break;
                case 'ø' or 'Ø': folded.Append('o'); break;
                case 'ł' or 'Ł': folded.Append('l'); break;
                case 'đ' or 'Đ': folded.Append('d'); break;
                case 'æ' or 'Æ': folded.Append("ae"); break;
                case 'œ' or 'Œ': folded.Append("oe"); break;
                case 'ß': folded.Append("ss"); break;
                default: folded.Append(char.ToLowerInvariant(c)); break;
            }
        }

        if (folded.Length > 0 && folded[^1] == ' ') folded.Length--;
        return folded.ToString();
    }

    /// <summary>Whether <paramref name="term"/> appears anywhere in <paramref name="value"/>,
    /// folded.</summary>
    public static bool Contains(string? value, string term) =>
        value is not null && Fold(value).Contains(Fold(term), StringComparison.Ordinal);
}
