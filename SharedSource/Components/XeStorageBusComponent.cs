using System;
using System.Collections.Generic;
using XenoEnergistics;
using XenoEnergistics.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Shared/server logic and persistent [Serialize] configuration for XE Storage Bus.
    /// Bridges linked physical ItemContainers into the XE grid with priority, role, access mode, and tag filters.
    /// </summary>
    public partial class XeStorageBusComponent : ItemComponent
    {
        private static readonly char[] TagSeparators = { ',', ';', '\n', '\r' };

        private string _allowTags = string.Empty;
        private string _denyTags = string.Empty;
        private string _stockQuota = string.Empty;
        private string[]? _parsedAllowTags;
        private string[]? _parsedDenyTags;
        private (Identifier Identifier, int TargetCount)[]? _parsedStockQuota;

        [Serialize(0, IsPropertySaveable.Yes, description: "Routing priority. Higher priority receives inserts first; lower priority is extracted first.")]
        public int Priority { get; set; }

        [Serialize(XeBusRole.Storage, IsPropertySaveable.Yes, description: "Bus role: Storage, BufferIn, or PickupOut.")]
        public XeBusRole Role { get; set; } = XeBusRole.Storage;

        [Serialize(XeAccessMode.ReadWrite, IsPropertySaveable.Yes, description: "Access mode: ReadWrite, ReadOnly, or WriteOnly.")]
        public XeAccessMode AccessMode { get; set; } = XeAccessMode.ReadWrite;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated allowed item identifiers, tags, or categories.")]
        public string AllowTags
        {
            get => _allowTags;
            set
            {
                string normalized = value ?? string.Empty;
                if (!string.Equals(_allowTags, normalized, StringComparison.Ordinal))
                {
                    _allowTags = normalized;
                    _parsedAllowTags = null;
                }
            }
        }

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated denied item identifiers, tags, or categories.")]
        public string DenyTags
        {
            get => _denyTags;
            set
            {
                string normalized = value ?? string.Empty;
                if (!string.Equals(_denyTags, normalized, StringComparison.Ordinal))
                {
                    _denyTags = normalized;
                    _parsedDenyTags = null;
                }
            }
        }

        [Serialize(false, IsPropertySaveable.Yes, description: "When enabled on PICKUP_OUT, evicts 0% empty depletable items back to main grid storage.")]
        public bool EvictEmptyItems { get; set; }

        [Serialize(false, IsPropertySaveable.Yes, description: "When enabled on PICKUP_OUT with Supply Quota, automatically queues crafting for missing quota items.")]
        public bool AutoCraftMissing { get; set; }

        [Serialize("", IsPropertySaveable.Yes, description: "Optional per-item stock quota for PICKUP_OUT (e.g. oxygentank:4, weldingfueltank:2).")]
        public string StockQuota
        {
            get => _stockQuota;
            set
            {
                string normalized = value ?? string.Empty;
                if (!string.Equals(_stockQuota, normalized, StringComparison.Ordinal))
                {
                    _stockQuota = normalized;
                    _parsedStockQuota = null;
                }
            }
        }

        public XeStorageBusComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            OnClientInit();
        }

        partial void OnClientInit();
        partial void OnClientRemoved();

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            if (Authority.IsServerAuthority && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
        }

        protected override void RemoveComponentSpecific()
        {
            if (item != null)
            {
                XenoEnergistics.Network.XeNodeRegistry.Unregister(item.ID);
            }
            OnClientRemoved();
            if (Authority.IsServerAuthority && item != null)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            base.RemoveComponentSpecific();
        }

        public XeBusConfig GetConfig()
        {
            return new XeBusConfig
            {
                Priority = Priority,
                Role = Role,
                AccessMode = AccessMode,
                AllowTags = _allowTags,
                DenyTags = _denyTags,
                EvictEmptyItems = EvictEmptyItems,
                AutoCraftMissing = AutoCraftMissing,
                StockQuota = _stockQuota
            };
        }

        public void ApplyConfig(XeBusConfig config)
        {
            if (config == null) { throw new ArgumentNullException(nameof(config)); }
            Priority = config.Priority;
            Role = config.Role;
            AccessMode = config.AccessMode;
            AllowTags = config.AllowTags ?? string.Empty;
            DenyTags = config.DenyTags ?? string.Empty;
            EvictEmptyItems = config.EvictEmptyItems;
            AutoCraftMissing = config.AutoCraftMissing;
            StockQuota = config.StockQuota ?? string.Empty;
        }

        public IReadOnlyList<(Identifier Identifier, int TargetCount)> GetParsedStockQuota()
        {
            return _parsedStockQuota ??= ParseStockQuota(_stockQuota);
        }

        public bool HasExplicitStockQuota => GetParsedStockQuota().Count > 0;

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

        public IReadOnlyList<string> GetParsedAllowTags()
        {
            return _parsedAllowTags ??= ParseTokens(_allowTags);
        }

        public IReadOnlyList<string> GetParsedDenyTags()
        {
            return _parsedDenyTags ??= ParseTokens(_denyTags);
        }

        public bool HasExplicitAllowTags => GetParsedAllowTags().Count > 0;

        public bool MatchesItem(Item candidate)
        {
            if (candidate == null || candidate.Removed) { return false; }

            if (string.IsNullOrWhiteSpace(_allowTags) && string.IsNullOrWhiteSpace(_denyTags))
            {
                return true;
            }

            return MatchesExpressions(
                candidate.Prefab.Identifier.Value,
                candidate.Prefab.Category.ToString(),
                candidate.GetTags(),
                _allowTags,
                _denyTags);
        }

        public bool MatchesPrefab(ItemPrefab? prefab)
        {
            if (prefab == null) { return false; }

            if (string.IsNullOrWhiteSpace(_allowTags) && string.IsNullOrWhiteSpace(_denyTags))
            {
                return true;
            }

            return MatchesExpressions(
                prefab.Identifier.Value,
                prefab.Category.ToString(),
                prefab.Tags,
                _allowTags,
                _denyTags);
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
