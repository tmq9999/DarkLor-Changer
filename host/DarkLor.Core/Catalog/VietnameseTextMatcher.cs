using System.Globalization;
using System.Text;

namespace DarkLor.Core.Catalog;

/// <summary>
/// Diacritic- and Vietnamese-IME (Unikey / EVKey Telex &amp; VNI) tolerant text matcher.
/// Handles both true Vietnamese names ("việt nam" &lt;-&gt; "Viet Nam") and accidental Telex
/// composition on English identifiers ("sámung" -&gt; "samsung", "gôgle" -&gt; "google",
/// "pĩel" -&gt; "pixel", "ôpp" -&gt; "oppo", "oneplú" -&gt; "oneplus", "mổtola" -&gt; "motorola").
/// </summary>
public static class VietnameseTextMatcher
{
    public static string FoldAscii(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var norm = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (var ch in norm)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            var mapped = ch switch
            {
                'đ' => 'd',
                'Đ' => 'd',
                _ => char.ToLowerInvariant(ch),
            };
            sb.Append(mapped);
        }
        return sb.ToString();
    }

    public static bool MatchesEquals(string? candidate, string? query)
    {
        if (string.IsNullOrEmpty(query)) return string.IsNullOrEmpty(candidate);
        if (string.IsNullOrEmpty(candidate)) return false;

        if (candidate.Equals(query, StringComparison.OrdinalIgnoreCase))
            return true;

        var foldedCand = FoldAscii(candidate);
        var foldedQuery = FoldAscii(query);
        if (foldedCand.Equals(foldedQuery, StringComparison.Ordinal))
            return true;

        if (TryDecomposeTelex(query, out var skeleton, out var mods) &&
            foldedCand.Length == skeleton.Length + mods.Count &&
            MatchesTelexWindow(foldedCand.AsSpan(), skeleton, mods, 0, 0, 0))
        {
            return true;
        }
        return false;
    }

    public static bool MatchesStartsWith(string? candidate, string? query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        if (string.IsNullOrEmpty(candidate)) return false;

        if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return true;

        var foldedCand = FoldAscii(candidate);
        var foldedQuery = FoldAscii(query);
        if (foldedCand.StartsWith(foldedQuery, StringComparison.Ordinal))
            return true;

        if (TryDecomposeTelex(query, out var skeleton, out var mods))
        {
            int winLen = skeleton.Length + mods.Count;
            if (foldedCand.Length >= winLen &&
                MatchesTelexWindow(foldedCand.AsSpan(0, winLen), skeleton, mods, 0, 0, 0))
            {
                return true;
            }
        }
        return false;
    }

    public static bool MatchesContains(string? candidate, string? query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        if (string.IsNullOrEmpty(candidate)) return false;

        if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        var foldedCand = FoldAscii(candidate);
        var foldedQuery = FoldAscii(query);
        if (foldedCand.Contains(foldedQuery, StringComparison.Ordinal))
            return true;

        if (TryDecomposeTelex(query, out var skeleton, out var mods))
        {
            int winLen = skeleton.Length + mods.Count;
            if (winLen > 0 && foldedCand.Length >= winLen)
            {
                var span = foldedCand.AsSpan();
                for (int start = 0; start <= span.Length - winLen; start++)
                {
                    if (MatchesTelexWindow(span.Slice(start, winLen), skeleton, mods, 0, 0, 0))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool TryDecomposeTelex(
        string raw,
        out string skeleton,
        out List<(char Mod, int MinSkeletonPos)> modifiers)
    {
        var skel = new StringBuilder(raw.Length);
        modifiers = new List<(char Mod, int MinSkeletonPos)>(4);
        bool sawVietnameseMark = false;

        // First normalize to FormC so base Vietnamese letters (ă, â, ê, ô, ơ, ư, đ) are identified,
        // while decomposing tone marks via FormD per grapheme.
        var formC = raw.Normalize(NormalizationForm.FormC);
        foreach (var rawCh in formC)
        {
            var lower = char.ToLowerInvariant(rawCh);
            if (lower == 'đ')
            {
                sawVietnameseMark = true;
                skel.Append('d');
                modifiers.Add(('d', skel.Length));
                continue;
            }

            var decomposed = lower.ToString().Normalize(NormalizationForm.FormD);
            char baseChar = decomposed[0];
            int anchorAfterBase = skel.Length + 1;

            // Check if base + first combining mark forms a Vietnamese modified vowel (ă, â, ê, ô, ơ, ư).
            for (int i = 1; i < decomposed.Length; i++)
            {
                char mark = decomposed[i];
                switch (mark)
                {
                    case '\u0306': // breve (ă -> aw)
                        if (baseChar == 'a') { sawVietnameseMark = true; modifiers.Add(('w', anchorAfterBase)); }
                        break;
                    case '\u0302': // circumflex (â -> aa, ê -> ee, ô -> oo)
                        if (baseChar is 'a' or 'e' or 'o') { sawVietnameseMark = true; modifiers.Add((baseChar, anchorAfterBase)); }
                        break;
                    case '\u031B': // horn (ơ -> ow, ư -> uw)
                        if (baseChar is 'o' or 'u') { sawVietnameseMark = true; modifiers.Add(('w', anchorAfterBase)); }
                        break;
                    case '\u0301': // acute (sắc -> s)
                        sawVietnameseMark = true;
                        modifiers.Add(('s', anchorAfterBase));
                        break;
                    case '\u0300': // grave (huyền -> f)
                        sawVietnameseMark = true;
                        modifiers.Add(('f', anchorAfterBase));
                        break;
                    case '\u0309': // hook above (hỏi -> r)
                        sawVietnameseMark = true;
                        modifiers.Add(('r', anchorAfterBase));
                        break;
                    case '\u0303': // tilde (ngã -> x)
                        sawVietnameseMark = true;
                        modifiers.Add(('x', anchorAfterBase));
                        break;
                    case '\u0323': // dot below (nặng -> j)
                        sawVietnameseMark = true;
                        modifiers.Add(('j', anchorAfterBase));
                        break;
                }
            }

            skel.Append(baseChar);
        }

        skeleton = skel.ToString();
        return sawVietnameseMark && modifiers.Count is >= 1 and <= 6;
    }

    private static bool MatchesTelexWindow(
        ReadOnlySpan<char> window,
        string skeleton,
        List<(char Mod, int MinSkeletonPos)> mods,
        int wi,
        int si,
        int usedMask)
    {
        if (wi == window.Length)
            return si == skeleton.Length && usedMask == ((1 << mods.Count) - 1);

        char c = window[wi];
        if (si < skeleton.Length && c == skeleton[si])
        {
            if (MatchesTelexWindow(window, skeleton, mods, wi + 1, si + 1, usedMask))
                return true;
        }

        for (int m = 0; m < mods.Count; m++)
        {
            if ((usedMask & (1 << m)) != 0) continue;
            if (c == mods[m].Mod && si >= mods[m].MinSkeletonPos)
            {
                if (MatchesTelexWindow(window, skeleton, mods, wi + 1, si, usedMask | (1 << m)))
                    return true;
            }
        }

        return false;
    }
}
