using System;
using System.Collections.Generic;
using XenoEnergistics;
using XenoEnergistics.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Shared/server logic for the XE All-in-One Logistics Host Terminal, Wall Access Panel, or handheld Wireless Terminal.
    /// </summary>
    public partial class XeTerminalComponent : ItemComponent
    {
        public static readonly string[] DefaultFilterCycle =
        {
            "",          // Remember / no forced override
            "all",       // Always reset to All
            "whitelist", // Terminal-specific pinned whitelist
            "Diving",
            "Medical",
            "Weapon",
            "Material",
            "Equipment",
            "Fuel",
            "Electrical",
            "Misc"
        };

        private static readonly char[] PinnedSeparators = { ',', ';', '\n', '\r' };

        [Serialize(false, IsPropertySaveable.No, description: "If true, this terminal acts as a handheld wireless terminal connecting via Host AP modules.")]
        public bool IsWireless { get; set; }

        [Serialize(false, IsPropertySaveable.No, description: "If true, this terminal is a compact wall-mounted access panel without host management tabs.")]
        public bool IsAccessPanel { get; set; }

        [Serialize("", IsPropertySaveable.Yes, description: "Default filter applied whenever this terminal is opened (empty=remember, all, whitelist, or category name).", alwaysUseInstanceValues: true), Editable]
        public string DefaultOpenFilter { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated item identifiers pinned to this terminal's personal whitelist.", alwaysUseInstanceValues: true), Editable]
        public string PinnedFilterIds { get; set; } = string.Empty;

        public XeTerminalComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            OnClientInit();
        }

        partial void OnClientInit();
        partial void OnClientRemoved();

        public static string NormalizeDefaultOpenFilter(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { return string.Empty; }
            string trimmed = raw.Trim();
            for (int i = 0; i < DefaultFilterCycle.Length; i++)
            {
                if (string.Equals(DefaultFilterCycle[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return DefaultFilterCycle[i];
                }
            }
            return string.Empty;
        }

        public static string CycleDefaultOpenFilter(string? current)
        {
            string norm = NormalizeDefaultOpenFilter(current);
            for (int i = 0; i < DefaultFilterCycle.Length; i++)
            {
                if (string.Equals(DefaultFilterCycle[i], norm, StringComparison.OrdinalIgnoreCase))
                {
                    return DefaultFilterCycle[(i + 1) % DefaultFilterCycle.Length];
                }
            }
            return DefaultFilterCycle[0];
        }

        public const int MaxPinnedFilterIds = 128;
        public const int MaxPinnedFilterRawLength = 2048;

        public static string NormalizePinnedFilterIds(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { return string.Empty; }
            if (raw.Length > MaxPinnedFilterRawLength)
            {
                raw = raw[..MaxPinnedFilterRawLength];
            }

            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = raw.Split(PinnedSeparators, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length && list.Count < MaxPinnedFilterIds; i++)
            {
                string t = parts[i].Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(t) && t.Length <= 64 && seen.Add(t))
                {
                    list.Add(t);
                }
            }
            return list.Count == 0 ? string.Empty : string.Join(",", list);
        }

        public static HashSet<Identifier> ParsePinnedFilterIds(string? raw)
        {
            var result = new HashSet<Identifier>();
            if (string.IsNullOrWhiteSpace(raw)) { return result; }
            var parts = raw.Split(PinnedSeparators, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    result.Add(new Identifier(trimmed.ToLowerInvariant()));
                }
            }
            return result;
        }

        public static string TogglePinnedFilterId(string? raw, Identifier itemId, out bool added)
        {
            added = false;
            if (itemId.IsEmpty) { return raw ?? string.Empty; }
            string norm = itemId.Value.Trim().ToLowerInvariant();
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var parts = raw.Split(PinnedSeparators, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string t = parts[i].Trim().ToLowerInvariant();
                    if (!string.IsNullOrEmpty(t) && seen.Add(t))
                    {
                        list.Add(t);
                    }
                }
            }

            int existingIdx = list.FindIndex(s => string.Equals(s, norm, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                list.RemoveAt(existingIdx);
                added = false;
            }
            else
            {
                list.Add(norm);
                added = true;
            }
            return string.Join(",", list);
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            if (IsAccessPanel && item.GetComponent<Powered>() is { } panelPower) { panelPower.IsActive = true; }

            if (Authority.IsServerAuthority && !item.Removed && !IsWireless)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            if (IsAccessPanel && item.GetComponent<Powered>() is { } panelPower) { panelPower.IsActive = true; }
        }

        public XeGridSnapshot? GetGridSnapshot()
        {
            return XeServices.Network?.ResolveGridForTerminal(item.ID);
        }

        protected override void RemoveComponentSpecific()
        {
            if (item != null)
            {
                XenoEnergistics.Network.XeNodeRegistry.Unregister(item.ID);
            }
            if (Authority.IsServerAuthority && item != null && !IsWireless)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            OnClientRemoved();
            base.RemoveComponentSpecific();
        }
    }
}
