using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    public readonly record struct XeCabinetRuleAnchor(
        string PrefabId,
        string SubName,
        float LocalX,
        float LocalY);

    public sealed class XeCabinetRuleEntry
    {
        public ushort CabinetId { get; set; }
        public XeBusConfig Config { get; set; } = new XeBusConfig();
        public string? PrefabId { get; set; }
        public string? SubName { get; set; }
        public float? LocalX { get; set; }
        public float? LocalY { get; set; }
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
            return SerializeWithAnchors(rules, null, null);
        }

        public static string SerializeWithAnchors(
            IReadOnlyDictionary<ushort, XeBusConfig>? rules,
            IReadOnlyDictionary<ushort, XeCabinetRuleAnchor>? anchors,
            IReadOnlyList<XeCabinetRuleEntry>? pendingExternal)
        {
            bool hasRules = rules != null && rules.Count > 0;
            bool hasPending = pendingExternal != null && pendingExternal.Count > 0;
            if (!hasRules && !hasPending)
            {
                return string.Empty;
            }

            var list = new List<XeCabinetRuleEntry>((rules?.Count ?? 0) + (pendingExternal?.Count ?? 0));
            if (rules != null && rules.Count > 0)
            {
                var orderedIds = new List<ushort>(rules.Keys);
                orderedIds.Sort();
                for (int i = 0; i < orderedIds.Count; i++)
                {
                    ushort cabId = orderedIds[i];
                    if (cabId == 0) { continue; }
                    var cfg = rules[cabId];
                    if (cfg == null || IsDefaultConfig(cfg)) { continue; }
                    var entry = new XeCabinetRuleEntry
                    {
                        CabinetId = cabId,
                        Config = cfg.Clone()
                    };
                    if (anchors != null && anchors.TryGetValue(cabId, out var a) && !string.IsNullOrEmpty(a.PrefabId))
                    {
                        entry.PrefabId = a.PrefabId;
                        entry.SubName = string.IsNullOrEmpty(a.SubName) ? null : a.SubName;
                        entry.LocalX = a.LocalX;
                        entry.LocalY = a.LocalY;
                    }
                    list.Add(entry);
                }
            }

            if (pendingExternal != null)
            {
                for (int i = 0; i < pendingExternal.Count; i++)
                {
                    var p = pendingExternal[i];
                    if (p?.Config == null || IsDefaultConfig(p.Config) || string.IsNullOrEmpty(p.PrefabId)) { continue; }
                    list.Add(new XeCabinetRuleEntry
                    {
                        CabinetId = 0,
                        Config = p.Config.Clone(),
                        PrefabId = p.PrefabId,
                        SubName = string.IsNullOrEmpty(p.SubName) ? null : p.SubName,
                        LocalX = p.LocalX,
                        LocalY = p.LocalY
                    });
                }
            }

            return list.Count == 0 ? string.Empty : JsonSerializer.Serialize(list, JsonOptions);
        }

        public const int MaxSerializedLength = 64 * 1024;

        public static bool TryDeserializeEntries(string? json, out List<XeCabinetRuleEntry> entries)
        {
            return XePersistentJson.TryDeserializeArray(
                json,
                MaxSerializedLength,
                out entries,
                validateAndNormalize: entry =>
                {
                    if (entry.Config == null) { return false; }
                    if (entry.LocalX.HasValue && !float.IsFinite(entry.LocalX.Value)) { entry.LocalX = null; }
                    if (entry.LocalY.HasValue && !float.IsFinite(entry.LocalY.Value)) { entry.LocalY = null; }
                    if (entry.CabinetId == 0 && string.IsNullOrWhiteSpace(entry.PrefabId)) { return false; }
                    entry.Config.Priority = Math.Clamp(entry.Config.Priority, -999, 999);
                    return true;
                },
                options: JsonOptions);
        }

        public static List<XeCabinetRuleEntry> DeserializeEntries(string? json)
        {
            TryDeserializeEntries(json, out var result);
            return result;
        }

        public static Dictionary<ushort, XeBusConfig> Deserialize(string? json)
        {
            var result = new Dictionary<ushort, XeBusConfig>();
            var entries = DeserializeEntries(json);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.CabinetId != 0)
                {
                    result[entry.CabinetId] = entry.Config.Clone();
                }
            }
            return result;
        }

        public static string RemapSerializedRules(string? json, Func<int, ushort> remapId)
        {
            return RemapSerializedRulesWithAnchors(json, remapId, out _, out _, out _);
        }

        public static string RemapSerializedRulesWithAnchors(
            string? json,
            Func<int, ushort> remapId,
            out Dictionary<ushort, XeBusConfig> remappedRules,
            out Dictionary<ushort, XeCabinetRuleAnchor> remappedAnchors,
            out List<XeCabinetRuleEntry> pendingExternal)
        {
            remappedRules = new Dictionary<ushort, XeBusConfig>();
            remappedAnchors = new Dictionary<ushort, XeCabinetRuleAnchor>();
            pendingExternal = new List<XeCabinetRuleEntry>();

            if (string.IsNullOrWhiteSpace(json) || remapId == null)
            {
                return string.Empty;
            }

            var entries = DeserializeEntries(json);
            if (entries.Count == 0)
            {
                return string.Empty;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.Config == null || IsDefaultConfig(entry.Config)) { continue; }

                ushort mapped = entry.CabinetId != 0 ? remapId(entry.CabinetId) : (ushort)0;
                if (mapped != 0)
                {
                    remappedRules[mapped] = entry.Config.Clone();
                    if (!string.IsNullOrWhiteSpace(entry.PrefabId))
                    {
                        remappedAnchors[mapped] = new XeCabinetRuleAnchor(
                            entry.PrefabId,
                            entry.SubName ?? string.Empty,
                            entry.LocalX ?? 0f,
                            entry.LocalY ?? 0f);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(entry.PrefabId))
                {
                    // Cross-sub container (e.g., docked shuttle or unloaded outpost module) whose ID
                    // was absent from this submarine's IdRemap. Preserve strictly by spatial anchor so
                    // it can never collide with a recycled ushort ID, and re-bind once linkedTo resolves.
                    pendingExternal.Add(new XeCabinetRuleEntry
                    {
                        CabinetId = 0,
                        Config = entry.Config.Clone(),
                        PrefabId = entry.PrefabId,
                        SubName = string.IsNullOrWhiteSpace(entry.SubName) ? null : entry.SubName,
                        LocalX = entry.LocalX,
                        LocalY = entry.LocalY
                    });
                }
            }

            return SerializeWithAnchors(remappedRules, remappedAnchors, pendingExternal);
        }

        public static bool IsDefaultConfig(XeBusConfig? cfg)
        {
            if (cfg == null) { return true; }
            return cfg.Priority == 0 &&
                   cfg.Role == XeBusRole.Storage &&
                   cfg.AccessMode == XeAccessMode.ReadWrite &&
                   !cfg.AutoCraftMissing &&
                   string.IsNullOrWhiteSpace(cfg.AllowTags) &&
                   string.IsNullOrWhiteSpace(cfg.DenyTags) &&
                   string.IsNullOrWhiteSpace(cfg.StockQuota) &&
                   string.IsNullOrWhiteSpace(cfg.KeepList) &&
                   !cfg.InvertKeepList &&
                   !cfg.AutoReclaimExcess &&
                   !cfg.ReclaimUnlisted &&
                   !cfg.RestockFromCellsOnly &&
                   !cfg.AllowLockedAutomation;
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
                if (string.IsNullOrEmpty(idRaw) || !int.TryParse(countRaw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int count) || count <= 0)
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
            if (container == null) { return string.Empty; }

            var countsId = new Dictionary<Identifier, int>();
            var fallbackAllId = new Dictionary<Identifier, int>();
            XenoEnergistics.Compat.XeContainerLogicalStock.AccumulateLogicalCounts(container.Item, container.Inventory, countsId, fallbackAllId);

            var source = countsId.Count > 0 ? countsId : fallbackAllId;
            if (source.Count == 0) { return string.Empty; }

            var orderedKeys = new List<string>(source.Count);
            var countsByName = new Dictionary<string, int>(source.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in source)
            {
                string key = kv.Key.Value;
                if (string.IsNullOrEmpty(key)) { continue; }
                countsByName.TryGetValue(key, out int prev);
                countsByName[key] = prev + kv.Value;
            }
            orderedKeys.AddRange(countsByName.Keys);
            orderedKeys.Sort(StringComparer.OrdinalIgnoreCase);

            var parts = new string[orderedKeys.Count];
            for (int i = 0; i < orderedKeys.Count; i++)
            {
                string key = orderedKeys[i];
                parts[i] = $"{key}:{countsByName[key]}";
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

            var countsId = new Dictionary<Identifier, int>();
            var fallbackAllId = new Dictionary<Identifier, int>();

            for (int i = 0; i < containerIds.Count; i++)
            {
                if (Entity.FindEntityByID(containerIds[i]) is not Item item || item.Removed) { continue; }
                var inv = item.GetComponent<ItemContainer>()?.Inventory;
                XenoEnergistics.Compat.XeContainerLogicalStock.AccumulateLogicalCounts(item, inv, countsId, fallbackAllId);
            }

            var source = countsId.Count > 0 ? countsId : fallbackAllId;
            if (source.Count == 0) { return string.Empty; }

            var countsByName = new Dictionary<string, int>(source.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in source)
            {
                string key = kv.Key.Value;
                if (string.IsNullOrEmpty(key)) { continue; }
                countsByName.TryGetValue(key, out int prev);
                countsByName[key] = prev + kv.Value;
            }

            var orderedKeys = new List<string>(countsByName.Keys);
            orderedKeys.Sort(StringComparer.OrdinalIgnoreCase);

            var parts = new string[orderedKeys.Count];
            for (int i = 0; i < orderedKeys.Count; i++)
            {
                string key = orderedKeys[i];
                parts[i] = $"{key}:{countsByName[key]}";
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

        public readonly struct XeKeepRule
        {
            public readonly string Token;
            public readonly int MaxCount; // int.MaxValue means keep/exclude all matching items

            public XeKeepRule(string token, int maxCount)
            {
                Token = token;
                MaxCount = maxCount;
            }
        }

        public static XeKeepRule[] ParseKeepList(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { return Array.Empty<XeKeepRule>(); }
            var tokens = raw.Split(TagSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) { return Array.Empty<XeKeepRule>(); }

            var list = new List<XeKeepRule>(tokens.Length);
            for (int i = 0; i < tokens.Length; i++)
            {
                string part = tokens[i].Trim();
                if (string.IsNullOrEmpty(part)) { continue; }
                int sep = part.IndexOf(':');
                if (sep < 0) { sep = part.IndexOf('='); }
                if (sep > 0 && sep < part.Length - 1)
                {
                    string tokenRaw = part.Substring(0, sep).Trim();
                    string countRaw = part.Substring(sep + 1).Trim();
                    if (!string.IsNullOrEmpty(tokenRaw) && int.TryParse(countRaw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int count) && count > 0)
                    {
                        list.Add(new XeKeepRule(tokenRaw, count));
                        continue;
                    }
                }
                list.Add(new XeKeepRule(part, int.MaxValue));
            }
            return list.Count == 0 ? Array.Empty<XeKeepRule>() : list.ToArray();
        }

        /// <summary>
        /// Evaluates whether an item inside a cabinet should stay in place during Import/Sort.
        /// Empty KeepList is always a no-op (returns false) regardless of invertKeepList.
        /// - Keep mode (invertKeepList = false): items matching KeepList (up to MaxCount per id) STAY in the cabinet.
        /// - Invert mode (invertKeepList = true): items matching KeepList (up to MaxCount per id) MAY leave; all others STAY.
        /// </summary>
        public static bool ShouldKeepInCabinet(
            XeKeepRule[] rules,
            bool invertKeepList,
            Identifier itemId,
            MapEntityCategory itemCategory,
            IEnumerable<Identifier>? itemTags,
            Dictionary<Identifier, int> matchedCountsById)
        {
            if (rules == null || rules.Length == 0) { return false; }

            bool matchedExact = false;
            int exactMax = 0;
            bool matchedBroad = false;
            int broadMax = 0;
            for (int i = 0; i < rules.Length; i++)
            {
                var r = rules[i];
                if (string.Equals(r.Token, itemId.Value, StringComparison.OrdinalIgnoreCase))
                {
                    matchedExact = true;
                    if (r.MaxCount == int.MaxValue) { exactMax = int.MaxValue; }
                    else if (exactMax != int.MaxValue && r.MaxCount > exactMax) { exactMax = r.MaxCount; }
                }
                else if (MatchesSingleToken(itemId.Value, itemCategory.ToString(), itemTags, r.Token))
                {
                    matchedBroad = true;
                    if (r.MaxCount == int.MaxValue) { broadMax = int.MaxValue; }
                    else if (broadMax != int.MaxValue && r.MaxCount > broadMax) { broadMax = r.MaxCount; }
                }
            }

            if (!matchedExact && !matchedBroad)
            {
                return invertKeepList;
            }

            int maxAllowed = matchedExact ? exactMax : broadMax;

            if (maxAllowed == int.MaxValue)
            {
                return !invertKeepList;
            }

            matchedCountsById.TryGetValue(itemId, out int seen);
            bool withinQuota = seen < maxAllowed;
            if (withinQuota)
            {
                matchedCountsById[itemId] = seen + 1;
            }
            return invertKeepList ? !withinQuota : withinQuota;
        }

        /// <summary>
        /// Evaluates whether an item currently inside a restock cabinet should be reclaimed back into the grid.
        /// Callers must pass usable items sorted descending by condition so the fullest items stay within quota.
        /// Empty depletable items are left to EvictEmptyItems (returns false here).
        /// Option A: unlisted items are left untouched unless reclaimUnlisted is explicitly enabled.
        /// </summary>
        public static bool ShouldReclaimExcess(
            IReadOnlyDictionary<Identifier, int> quotaTargets,
            bool reclaimUnlisted,
            Identifier itemId,
            bool isEmptyDepletable,
            Dictionary<Identifier, int> keptUsableById)
        {
            if (isEmptyDepletable)
            {
                return false;
            }

            if (quotaTargets != null && quotaTargets.TryGetValue(itemId, out int target) && target > 0)
            {
                keptUsableById.TryGetValue(itemId, out int kept);
                if (kept < target)
                {
                    keptUsableById[itemId] = kept + 1;
                    return false;
                }
                return true;
            }

            return reclaimUnlisted;
        }

        /// <summary>
        /// Cycles a filter token through 3 states: None -> Allow -> Deny -> None.
        /// </summary>
        public static void CycleTokenThreeState(
            string? allowRaw,
            string? denyRaw,
            string token,
            out string newAllow,
            out string newDeny)
        {
            var allowList = new List<string>(ParseTokens(allowRaw));
            var denyList = new List<string>(ParseTokens(denyRaw));
            if (string.IsNullOrWhiteSpace(token))
            {
                newAllow = string.Join(", ", allowList);
                newDeny = string.Join(", ", denyList);
                return;
            }

            int allowIdx = FindTokenIndexInList(allowList, token);
            int denyIdx = FindTokenIndexInList(denyList, token);

            if (allowIdx >= 0)
            {
                allowList.RemoveAt(allowIdx);
                if (denyIdx < 0) { denyList.Add(token); }
            }
            else if (denyIdx >= 0)
            {
                denyList.RemoveAt(denyIdx);
            }
            else
            {
                allowList.Add(token);
            }

            newAllow = string.Join(", ", allowList);
            newDeny = string.Join(", ", denyList);
        }

        public static string ToggleTokenInList(string? raw, string token)
        {
            var list = new List<string>(ParseTokens(raw));
            if (string.IsNullOrWhiteSpace(token)) { return string.Join(", ", list); }
            int idx = FindTokenIndexInList(list, token);
            if (idx >= 0) { list.RemoveAt(idx); }
            else { list.Add(token); }
            return string.Join(", ", list);
        }

        public static string SetQuotaCount(string? raw, string itemId, int count)
        {
            var parsed = ParseStockQuota(raw);
            var ordered = new List<string>(parsed.Length + 1);
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < parsed.Length; i++)
            {
                string key = parsed[i].Identifier.Value;
                if (!map.ContainsKey(key)) { ordered.Add(key); }
                map[key] = parsed[i].TargetCount;
            }

            if (!string.IsNullOrWhiteSpace(itemId))
            {
                string clean = itemId.Trim();
                if (count <= 0)
                {
                    if (map.Remove(clean))
                    {
                        int idx = FindTokenIndexInList(ordered, clean);
                        if (idx >= 0) { ordered.RemoveAt(idx); }
                    }
                }
                else
                {
                    int clamped = Math.Clamp(count, 1, 999);
                    if (!map.ContainsKey(clean)) { ordered.Add(clean); }
                    map[clean] = clamped;
                }
            }

            if (ordered.Count == 0) { return string.Empty; }
            var parts = new string[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                string k = ordered[i];
                parts[i] = $"{k}:{map[k]}";
            }
            return string.Join(", ", parts);
        }

        public static string SetKeepRuleCount(string? raw, string token, int maxCount)
        {
            var parsed = ParseKeepList(raw);
            var ordered = new List<string>(parsed.Length + 1);
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < parsed.Length; i++)
            {
                string key = parsed[i].Token;
                if (!map.ContainsKey(key)) { ordered.Add(key); }
                map[key] = parsed[i].MaxCount;
            }

            if (!string.IsNullOrWhiteSpace(token))
            {
                string clean = token.Trim();
                if (maxCount <= 0)
                {
                    if (map.Remove(clean))
                    {
                        int idx = FindTokenIndexInList(ordered, clean);
                        if (idx >= 0) { ordered.RemoveAt(idx); }
                    }
                }
                else
                {
                    if (!map.ContainsKey(clean)) { ordered.Add(clean); }
                    map[clean] = maxCount == int.MaxValue ? int.MaxValue : Math.Clamp(maxCount, 1, 999);
                }
            }

            if (ordered.Count == 0) { return string.Empty; }
            var parts = new string[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                string k = ordered[i];
                int v = map[k];
                parts[i] = v == int.MaxValue ? k : $"{k}:{v}";
            }
            return string.Join(", ", parts);
        }

        private static int FindTokenIndexInList(List<string> tokens, string candidate)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                if (string.Equals(tokens[i], candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }
    }
}
