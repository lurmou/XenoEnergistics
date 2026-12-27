using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// AE2 RepoSearch-inspired item query matcher supporting OR ('|'), space-delimited AND terms,
    /// '#tag', '$description', and '*identifier' prefixes. Pure C# with zero client GUI types.
    /// </summary>
    public static class XeSearchMatcher
    {
        public static bool Matches(
            string? query,
            string? displayName,
            string? identifier,
            string? description = null,
            IEnumerable<Identifier>? tags = null)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return true;
            }

            string trimmed = query.Trim();
            string[] orBranches = trimmed.Split('|');
            bool hasNonEmptyBranch = false;

            for (int b = 0; b < orBranches.Length; b++)
            {
                string branch = orBranches[b].Trim();
                if (branch.Length == 0)
                {
                    continue;
                }

                hasNonEmptyBranch = true;
                if (MatchesAndBranch(branch, displayName ?? string.Empty, identifier ?? string.Empty, description ?? string.Empty, tags))
                {
                    return true;
                }
            }

            return !hasNonEmptyBranch;
        }

        private static bool MatchesAndBranch(
            string branch,
            string displayName,
            string identifier,
            string description,
            IEnumerable<Identifier>? tags)
        {
            string[] terms = branch.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int t = 0; t < terms.Length; t++)
            {
                string term = terms[t];
                if (!MatchesSingleTerm(term, displayName, identifier, description, tags))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool MatchesSingleTerm(
            string term,
            string displayName,
            string identifier,
            string description,
            IEnumerable<Identifier>? tags)
        {
            if (term.Length == 0) { return true; }

            char prefix = term[0];
            if (prefix == '#')
            {
                string sub = term.Substring(1);
                if (sub.Length == 0) { return true; }
                if (tags == null) { return false; }
                foreach (var tag in tags)
                {
                    if (!tag.IsEmpty && tag.Value.Contains(sub, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }

            if (prefix == '$')
            {
                string sub = term.Substring(1);
                if (sub.Length == 0) { return true; }
                return description.Contains(sub, StringComparison.OrdinalIgnoreCase);
            }

            if (prefix == '*')
            {
                string sub = term.Substring(1);
                if (sub.Length == 0) { return true; }
                return identifier.Contains(sub, StringComparison.OrdinalIgnoreCase);
            }

            return displayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                   identifier.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                   XePinyinHelper.Matches(displayName, term);
        }
    }

    /// <summary>
    /// PinIn / JEI-style Simplified Chinese Pinyin matcher supporting full pinyin ("yandou"),
    /// initials ("yd"), syllable prefixes ("yand", "diancidyx"), mixed Hanzi+pinyin ("电磁dyx"),
    /// and polyphones (via XePinyinTable). Zero runtime reflection or codepage dependencies.
    /// </summary>
    public static class XePinyinHelper
    {
        private static bool IsIgnorableSeparator(char ch)
            => ch == ' ' || ch == '\t' || ch == '_' || ch == '-' || ch == '.' || ch == '/' || ch == ':' || ch == '·';

        public static string GetInitials(string? text)
        {
            if (string.IsNullOrEmpty(text)) { return string.Empty; }
            Span<char> buf = text.Length <= 128 ? stackalloc char[text.Length] : new char[text.Length];
            int len = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                {
                    buf[len++] = ch;
                }
                else if (ch >= 'A' && ch <= 'Z')
                {
                    buf[len++] = (char)(ch + ('a' - 'A'));
                }
                else
                {
                    string[]? syls = XePinyinTable.GetSyllables(ch);
                    if (syls != null && syls.Length > 0 && syls[0].Length > 0)
                    {
                        buf[len++] = syls[0][0];
                    }
                }
            }
            return len == 0 ? string.Empty : new string(buf.Slice(0, len));
        }

        public static bool MatchesInitials(string? text, string? query)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) { return false; }
            string q = query.Trim();
            if (q.Length == 0) { return false; }
            for (int i = 0; i < q.Length; i++)
            {
                char c = q[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')))
                {
                    return false;
                }
            }
            return Matches(text, q);
        }

        public static bool Matches(string? text, string? query)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) { return false; }
            string qRaw = query.Trim();
            if (qRaw.Length == 0 || qRaw.Length > 64) { return false; }

            Span<char> qBuf = stackalloc char[qRaw.Length];
            int qLen = 0;
            for (int i = 0; i < qRaw.Length; i++)
            {
                char ch = qRaw[i];
                if (ch == ' ' || ch == '\t') { continue; }
                qBuf[qLen++] = (ch >= 'A' && ch <= 'Z') ? (char)(ch + ('a' - 'A')) : ch;
            }
            if (qLen == 0) { return false; }

            var q = qBuf.Slice(0, qLen);
            int tLen = text.Length;
            int stride = qLen + 1;
            int totalStates = (tLen + 1) * stride;
            byte[] visited = totalStates <= 4096 ? new byte[totalStates] : Array.Empty<byte>();

            for (int start = 0; start < tLen; start++)
            {
                if (IsIgnorableSeparator(text[start]) && q[0] != text[start])
                {
                    continue;
                }
                if (MatchAt(text, start, q, 0, visited, stride))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool MatchAt(string text, int ti, ReadOnlySpan<char> q, int qi, byte[] visited, int stride)
        {
            if (qi >= q.Length) { return true; }
            if (ti >= text.Length) { return false; }

            int stateIdx = ti * stride + qi;
            if (visited.Length > 0)
            {
                if (visited[stateIdx] != 0) { return false; }
                visited[stateIdx] = 1;
            }

            char tch = text[ti];
            char qch = q[qi];

            if (qi > 0 && IsIgnorableSeparator(tch) && tch != qch)
            {
                return MatchAt(text, ti + 1, q, qi, visited, stride);
            }

            char lowerT = (tch >= 'A' && tch <= 'Z') ? (char)(tch + ('a' - 'A')) : tch;
            if (lowerT == qch)
            {
                if (MatchAt(text, ti + 1, q, qi + 1, visited, stride))
                {
                    return true;
                }
            }

            string[]? syls = XePinyinTable.GetSyllables(tch);
            if (syls != null)
            {
                for (int si = 0; si < syls.Length; si++)
                {
                    string syl = syls[si];
                    int maxMatch = Math.Min(syl.Length, q.Length - qi);
                    int matched = 0;
                    while (matched < maxMatch && syl[matched] == q[qi + matched])
                    {
                        matched++;
                    }

                    for (int len = matched; len >= 1; len--)
                    {
                        if (MatchAt(text, ti + 1, q, qi + len, visited, stride))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }
    }

    /// <summary>
    /// AE2 NumberEntryWidget-inspired quantity expression parser and stepper helper:
    /// supports arithmetic expressions (+, -, *, /, parentheses), '=N' target-stock prefix,
    /// and AE2-style '1 + 10 => 10' stepping.
    /// </summary>
    public static class XeQuantityParser
    {
        public static bool TryEvaluate(string? raw, out int evaluatedValue, out bool isTargetEquals)
        {
            evaluatedValue = 0;
            isTargetEquals = false;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string expr = raw.Trim();
            if (expr.Length > 64)
            {
                return false;
            }

            if (expr[0] == '=')
            {
                isTargetEquals = true;
                expr = expr.Substring(1).Trim();
                if (expr.Length == 0)
                {
                    return false;
                }
            }

            int pos = 0;
            if (!TryParseExpression(expr, ref pos, out double result))
            {
                return false;
            }

            SkipWhitespace(expr, ref pos);
            if (pos != expr.Length)
            {
                return false;
            }

            if (double.IsNaN(result) || double.IsInfinity(result) || result < 0d)
            {
                return false;
            }

            double clamped = Math.Clamp(Math.Round(result, MidpointRounding.AwayFromZero), 0d, 999999d);
            evaluatedValue = (int)clamped;
            return true;
        }

        public static int ResolveOrderQuantity(
            int evaluatedValue,
            bool isTargetEquals,
            int currentUsableStock,
            int stepUnit,
            int minQty,
            int maxQty)
        {
            int unit = Math.Max(1, stepUnit);
            int low = Math.Max(0, minQty);
            int high = Math.Max(low, maxQty);

            if (isTargetEquals)
            {
                int deficit = evaluatedValue - Math.Max(0, currentUsableStock);
                if (deficit <= 0)
                {
                    return 0;
                }

                int aligned = unit > 1
                    ? ((deficit + unit - 1) / unit) * unit
                    : deficit;
                return Math.Clamp(aligned, low, high);
            }

            int direct = Math.Clamp(evaluatedValue, low, high);
            if (unit > 1)
            {
                int maxAligned = (high / unit) * unit;
                if (maxAligned < unit) { maxAligned = high; }
                int cycles = (direct + unit - 1) / unit;
                return Math.Clamp(cycles * unit, Math.Min(low, maxAligned), maxAligned);
            }

            return direct;
        }

        public static int ComputeStepAdd(int currentValue, int deltaCycles, int stepUnit)
        {
            int unit = Math.Max(1, stepUnit);
            if (deltaCycles > 1 && currentValue == unit)
            {
                return deltaCycles * unit;
            }
            long next = (long)currentValue + (long)deltaCycles * unit;
            return (int)Math.Clamp(next, 0L, 999999L);
        }

        private static void SkipWhitespace(string s, ref int pos)
        {
            while (pos < s.Length && char.IsWhiteSpace(s[pos]))
            {
                pos++;
            }
        }

        private static bool TryParseExpression(string s, ref int pos, out double value)
        {
            if (!TryParseTerm(s, ref pos, out value))
            {
                return false;
            }

            while (true)
            {
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length) { break; }
                char op = s[pos];
                if (op != '+' && op != '-') { break; }
                pos++;
                if (!TryParseTerm(s, ref pos, out double rhs))
                {
                    return false;
                }
                value = op == '+' ? value + rhs : value - rhs;
            }
            return true;
        }

        private static bool TryParseTerm(string s, ref int pos, out double value)
        {
            if (!TryParseFactor(s, ref pos, out value))
            {
                return false;
            }

            while (true)
            {
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length) { break; }
                char op = s[pos];
                if (op != '*' && op != '/') { break; }
                pos++;
                if (!TryParseFactor(s, ref pos, out double rhs))
                {
                    return false;
                }
                if (op == '/')
                {
                    if (Math.Abs(rhs) < 1e-9)
                    {
                        return false;
                    }
                    value /= rhs;
                }
                else
                {
                    value *= rhs;
                }
            }
            return true;
        }

        private static bool TryParseFactor(string s, ref int pos, out double value)
        {
            value = 0d;
            SkipWhitespace(s, ref pos);
            if (pos >= s.Length) { return false; }

            if (s[pos] == '+')
            {
                pos++;
                return TryParseFactor(s, ref pos, out value);
            }
            if (s[pos] == '-')
            {
                pos++;
                if (!TryParseFactor(s, ref pos, out double inner)) { return false; }
                value = -inner;
                return true;
            }
            if (s[pos] == '(')
            {
                pos++;
                if (!TryParseExpression(s, ref pos, out value)) { return false; }
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length || s[pos] != ')') { return false; }
                pos++;
                return true;
            }

            int start = pos;
            bool sawDigit = false;
            bool sawDot = false;
            while (pos < s.Length)
            {
                char ch = s[pos];
                if (char.IsDigit(ch))
                {
                    sawDigit = true;
                    pos++;
                }
                else if (ch == '.' && !sawDot)
                {
                    sawDot = true;
                    pos++;
                }
                else
                {
                    break;
                }
            }

            if (!sawDigit)
            {
                return false;
            }

            return double.TryParse(
                s.Substring(start, pos - start),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
        }
    }

    public static class XeMath
    {
        public static int SafeClamp(int value, int min, int max) =>
            max <= min ? min : Math.Clamp(value, min, max);

        public static float SafeClamp(float value, float min, float max) =>
            !float.IsFinite(value) ? min : (max <= min ? min : Math.Clamp(value, min, max));

        public static float UpdateEma(float current, float sample, float deltaTimeSeconds, float tauSeconds, bool seeded)
        {
            if (!seeded || tauSeconds <= 0.01f)
            {
                return sample;
            }
            float dt = Math.Max(0f, deltaTimeSeconds);
            if (dt <= 0f) { return current; }
            float alpha = 1f - MathF.Exp(-dt / tauSeconds);
            return current + (sample - current) * Math.Clamp(alpha, 0f, 1f);
        }

        public static string GetQualityHex(int quality) => quality switch
        {
            1 => "#78E08F",
            2 => "#64B5F6",
            _ => "#FFD54F"
        };
    }
}
