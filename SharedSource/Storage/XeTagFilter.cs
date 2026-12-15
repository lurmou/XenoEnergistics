using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    public sealed class XeCabinetRuleEntry
    {
        public ushort CabinetId { get; set; }
        public XeBusConfig Config { get; set; } = new XeBusConfig();
    }

    public static class XeCabinetRuleCodec
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public static string Serialize(IReadOnlyDictionary<ushort, XeBusConfig>? rules)
        {
            if (rules == null || rules.Count == 0)
            {
                return string.Empty;
            }

            var orderedIds = new List<ushort>(rules.Keys);
            orderedIds.Sort();

            var list = new List<XeCabinetRuleEntry>(orderedIds.Count);
            for (int i = 0; i < orderedIds.Count; i++)
            {
                ushort cabId = orderedIds[i];
                if (cabId == 0) { continue; }
                var cfg = rules[cabId];
                if (cfg == null || IsDefaultConfig(cfg)) { continue; }
                list.Add(new XeCabinetRuleEntry
                {
                    CabinetId = cabId,
                    Config = cfg.Clone()
                });
            }

            return list.Count == 0 ? string.Empty : JsonSerializer.Serialize(list, JsonOptions);
        }

        public static Dictionary<ushort, XeBusConfig> Deserialize(string? json)
        {
            var result = new Dictionary<ushort, XeBusConfig>();
            if (string.IsNullOrWhiteSpace(json))
            {
                return result;
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<List<XeCabinetRuleEntry>>(json, JsonOptions);
                if (parsed == null)
                {
                    return result;
                }

                for (int i = 0; i < parsed.Count; i++)
                {
                    var entry = parsed[i];
                    if (entry == null || entry.CabinetId == 0 || entry.Config == null)
                    {
                        continue;
                    }
                    result[entry.CabinetId] = entry.Config.Clone();
                }
            }
            catch
            {
                // Ignore corrupt/legacy JSON fragments cleanly
            }

            return result;
        }

        public static string RemapSerializedRules(string? json, Func<int, ushort> remapId)
        {
            if (string.IsNullOrWhiteSpace(json) || remapId == null)
            {
                return string.Empty;
            }

            var parsed = Deserialize(json);
            if (parsed.Count == 0)
            {
                return string.Empty;
            }

            var remapped = new Dictionary<ushort, XeBusConfig>(parsed.Count);
            foreach (var kvp in parsed)
            {
                ushort mapped = remapId(kvp.Key);
                if (mapped != 0)
                {
                    remapped[mapped] = kvp.Value.Clone();
                }
            }

            return Serialize(remapped);
        }

        public static bool IsDefaultConfig(XeBusConfig? cfg)
        {
            if (cfg == null) { return true; }
            return cfg.Priority == 0 &&
                   cfg.Role == XeBusRole.Storage &&
                   cfg.AccessMode == XeAccessMode.ReadWrite &&
                   !cfg.EvictEmptyItems &&
                   !cfg.AutoCraftMissing &&
                   string.IsNullOrWhiteSpace(cfg.AllowTags) &&
                   string.IsNullOrWhiteSpace(cfg.DenyTags) &&
                   string.IsNullOrWhiteSpace(cfg.StockQuota);
        }
    }

    /// <summary>
    /// Shared expression/tag filter and stock quota parser for linked cabinets and ME Drives.
    /// </summary>
    public static class XeTagFilter
    {
        private static readonly char[] TagSeparators = { ',', ';', '\n', '\r' };

        public static (Identifier Identifier, int TargetCount)[] ParseStockQuota(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return Array.Empty<(Identifier, int)>();
            }

            var tokens = raw.Split(TagSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                return Array.Empty<(Identifier, int)>();
            }

            var ordered = new List<string>(tokens.Length);
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tokens.Length; i++)
            {
                string part = tokens[i].Trim();
                int sep = part.IndexOf(':');
                if (sep < 0) { sep = part.IndexOf('='); }
                if (sep <= 0 || sep >= part.Length - 1) { continue; }

                string idRaw = part.Substring(0, sep).Trim();
                string countRaw = part.Substring(sep + 1).Trim();
                if (string.IsNullOrEmpty(idRaw) || !int.TryParse(countRaw, out int count) || count <= 0)
                {
                    continue;
                }

                int clamped = Math.Clamp(count, 1, 999);
                if (!map.ContainsKey(idRaw))
                {
                    ordered.Add(idRaw);
                }
                map[idRaw] = clamped;
            }

            if (ordered.Count == 0)
            {
                return Array.Empty<(Identifier, int)>();
            }

            var result = new (Identifier, int)[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                string key = ordered[i];
                result[i] = (new Identifier(key), map[key]);
            }
            return result;
        }

        public static string BuildQuotaFromContainer(ItemContainer? container)
        {
            var inv = container?.Inventory;
            if (inv == null) { return string.Empty; }

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var fallbackAll = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var it in inv.AllItems)
            {
                if (it == null || it.Removed) { continue; }
                string id = it.Prefab.Identifier.Value;
                fallbackAll.TryGetValue(id, out int totalAll);
                fallbackAll[id] = totalAll + 1;

                if (it.MaxCondition > 0f && it.ConditionPercentage <= 0.01f) { continue; }
                counts.TryGetValue(id, out int totalUsable);
                counts[id] = totalUsable + 1;
            }

            var source = counts.Count > 0 ? counts : fallbackAll;
            if (source.Count == 0) { return string.Empty; }

            var orderedKeys = new List<string>(source.Keys);
            orderedKeys.Sort(StringComparer.OrdinalIgnoreCase);

            var parts = new string[orderedKeys.Count];
            for (int i = 0; i < orderedKeys.Count; i++)
            {
                string key = orderedKeys[i];
                parts[i] = $"{key}:{source[key]}";
            }
            return string.Join(",", parts);
        }

        public static string BuildQuotaFromContainers(IReadOnlyList<ushort>? containerIds)
        {
            if (containerIds == null || containerIds.Count == 0) { return string.Empty; }
            if (containerIds.Count == 1)
            {
                return Entity.FindEntityByID(containerIds[0]) is Item single && !single.Removed
                    ? BuildQuotaFromContainer(single.GetComponent<ItemContainer>())
                    : string.Empty;
            }

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var fallbackAll = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < containerIds.Count; i++)
            {
                if (Entity.FindEntityByID(containerIds[i]) is not Item item || item.Removed) { continue; }
                var inv = item.GetComponent<ItemContainer>()?.Inventory;
                if (inv == null) { continue; }

                foreach (var it in inv.AllItems)
                {
                    if (it == null || it.Removed) { continue; }
                    string id = it.Prefab.Identifier.Value;
                    fallbackAll.TryGetValue(id, out int totalAll);
                    fallbackAll[id] = totalAll + 1;

                    if (it.MaxCondition > 0f && it.ConditionPercentage <= 0.01f) { continue; }
                    counts.TryGetValue(id, out int totalUsable);
                    counts[id] = totalUsable + 1;
                }
            }

            var source = counts.Count > 0 ? counts : fallbackAll;
            if (source.Count == 0) { return string.Empty; }

            var orderedKeys = new List<string>(source.Keys);
            orderedKeys.Sort(StringComparer.OrdinalIgnoreCase);

            var parts = new string[orderedKeys.Count];
            for (int i = 0; i < orderedKeys.Count; i++)
            {
                string key = orderedKeys[i];
                parts[i] = $"{key}:{source[key]}";
            }
            return string.Join(",", parts);
        }

        public static bool MatchesExpressions(
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags,
            string? allowExpr,
            string? denyExpr)
        {
            if (!string.IsNullOrWhiteSpace(denyExpr) &&
                MatchesExpression(denyExpr, itemIdentifier, category, itemTags))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(allowExpr))
            {
                return true;
            }

            return MatchesExpression(allowExpr, itemIdentifier, category, itemTags);
        }

        public static bool MatchesExpression(
            string? rawExpr,
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags)
        {
            if (string.IsNullOrWhiteSpace(rawExpr)) { return true; }
            int pos = 0;
            if (!TryEvalOr(rawExpr, ref pos, itemIdentifier, category, itemTags, out bool result))
            {
                return false;
            }
            SkipExprWhitespace(rawExpr, ref pos);
            return pos >= rawExpr.Length && result;
        }

        private static bool TryEvalOr(
            string expr,
            ref int pos,
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags,
            out bool value)
        {
            value = false;
            bool anyTerm = false;

            while (pos < expr.Length)
            {
                SkipExprWhitespace(expr, ref pos);
                if (pos >= expr.Length || expr[pos] == ')') { break; }

                if (expr[pos] == '|' || expr[pos] == ',' || expr[pos] == ';')
                {
                    pos++;
                    continue;
                }

                if (!TryEvalAnd(expr, ref pos, itemIdentifier, category, itemTags, out bool termVal))
                {
                    return false;
                }

                anyTerm = true;
                value |= termVal;

                SkipExprWhitespace(expr, ref pos);
                if (pos < expr.Length && (expr[pos] == '|' || expr[pos] == ',' || expr[pos] == ';'))
                {
                    pos++;
                    continue;
                }
                break;
            }

            return anyTerm;
        }

        private static bool TryEvalAnd(
            string expr,
            ref int pos,
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags,
            out bool value)
        {
            if (!TryEvalUnary(expr, ref pos, itemIdentifier, category, itemTags, out value))
            {
                return false;
            }

            while (true)
            {
                SkipExprWhitespace(expr, ref pos);
                if (pos >= expr.Length || expr[pos] != '&') { break; }
                pos++;
                if (!TryEvalUnary(expr, ref pos, itemIdentifier, category, itemTags, out bool rhs))
                {
                    return false;
                }
                value &= rhs;
            }
            return true;
        }

        private static bool TryEvalUnary(
            string expr,
            ref int pos,
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags,
            out bool value)
        {
            value = false;
            SkipExprWhitespace(expr, ref pos);
            if (pos >= expr.Length) { return false; }

            if (expr[pos] == '!')
            {
                pos++;
                if (!TryEvalUnary(expr, ref pos, itemIdentifier, category, itemTags, out bool inner))
                {
                    return false;
                }
                value = !inner;
                return true;
            }

            if (expr[pos] == '(')
            {
                pos++;
                if (!TryEvalOr(expr, ref pos, itemIdentifier, category, itemTags, out value))
                {
                    return false;
                }
                SkipExprWhitespace(expr, ref pos);
                if (pos >= expr.Length || expr[pos] != ')') { return false; }
                pos++;
                return true;
            }

            int start = pos;
            while (pos < expr.Length)
            {
                char ch = expr[pos];
                if (ch == '|' || ch == ',' || ch == ';' || ch == '&' || ch == '!' || ch == '(' || ch == ')' || ch == '\r' || ch == '\n')
                {
                    break;
                }
                pos++;
            }

            string token = expr.Substring(start, pos - start).Trim();
            if (token.Length == 0) { return false; }
            value = MatchesSingleToken(itemIdentifier, category, itemTags, token);
            return true;
        }

        private static void SkipExprWhitespace(string expr, ref int pos)
        {
            while (pos < expr.Length && char.IsWhiteSpace(expr[pos]))
            {
                pos++;
            }
        }

        public static bool MatchesTokens(
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags,
            IReadOnlyList<string> allowTokens,
            IReadOnlyList<string> denyTokens)
        {
            if (denyTokens != null && denyTokens.Count > 0)
            {
                for (int i = 0; i < denyTokens.Count; i++)
                {
                    if (MatchesTokenOrExpr(itemIdentifier, category, itemTags, denyTokens[i]))
                    {
                        return false;
                    }
                }
            }

            if (allowTokens == null || allowTokens.Count == 0)
            {
                return true;
            }

            for (int i = 0; i < allowTokens.Count; i++)
            {
                if (MatchesTokenOrExpr(itemIdentifier, category, itemTags, allowTokens[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesTokenOrExpr(
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags,
            string token)
        {
            if (string.IsNullOrWhiteSpace(token)) { return false; }
            if (token.IndexOfAny(new[] { '&', '|', '!', '(', ')' }) >= 0)
            {
                return MatchesExpression(token, itemIdentifier, category, itemTags);
            }
            return MatchesSingleToken(itemIdentifier, category, itemTags, token);
        }

        public static bool MatchesSingleToken(
            string itemIdentifier,
            string category,
            IEnumerable<Identifier>? itemTags,
            string token)
        {
            if (string.IsNullOrWhiteSpace(token)) { return false; }

            if (!string.IsNullOrEmpty(itemIdentifier) &&
                itemIdentifier.Equals(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(category))
            {
                // MapEntityCategory.ToString() can be comma-separated flags like "Medical, Misc"
                var catParts = category.Split(',', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < catParts.Length; i++)
                {
                    if (catParts[i].Trim().Equals(token, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            if (itemTags != null)
            {
                foreach (var tag in itemTags)
                {
                    if (!tag.IsEmpty && tag.Value.Equals(token, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static string[] ParseTokens(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { return Array.Empty<string>(); }

            var parts = raw.Split(TagSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) { return Array.Empty<string>(); }

            var list = new List<string>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    list.Add(trimmed);
                }
            }
            return list.Count == 0 ? Array.Empty<string>() : list.ToArray();
        }
    }
}
