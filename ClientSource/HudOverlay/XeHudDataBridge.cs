#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Display;

namespace XenoEnergistics.HudOverlay
{
    /// <summary>
    /// Decoupled telemetry provider interface for player-screen HUD cards.
    /// Extracting HudOverlay into a standalone mod only requires swapping this bridge.
    /// </summary>
    public interface IXeHudDataProvider
    {
        XeDisplayTelemetrySnapshot? GetSnapshot(Character? character, XeHudLayoutConfig layout, bool forceRefresh = false);
        string ResolveItemName(string itemId);
        void SyncSubscription(XeHudLayoutConfig layout, Character? character, bool isEditing);
        void ResetRound();
    }

    public sealed class XeDefaultHudDataProvider : IXeHudDataProvider
    {
        private readonly Dictionary<string, string> _itemNameCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _watchedScratch = new();
        private readonly HashSet<string> _watchedSeen = new(StringComparer.OrdinalIgnoreCase);

        private XeDisplayTelemetrySnapshot? _spSnapshot;
        private double _nextSpRefreshTime;
        private int _lastSpSubId;
        private string _lastSpWatchedCsv = string.Empty;

        private bool _lastMpSubscribed;
        private string _lastMpWatchedCsv = string.Empty;
        private double _nextMpResyncTime;

        public XeDisplayTelemetrySnapshot? GetSnapshot(Character? character, XeHudLayoutConfig layout, bool forceRefresh = false)
        {
            if (Authority.IsServerAuthority)
            {
                if (!XeRuntime.IsActiveGameplayContext()) { return _spSnapshot; }
                Submarine? sub = character?.Submarine;
                string csv = CollectWatchedItemsCsv(layout, _watchedScratch, _watchedSeen);
                int subId = sub?.ID ?? 0;
                double now = Timing.TotalTime;

                if (forceRefresh ||
                    _spSnapshot == null ||
                    subId != _lastSpSubId ||
                    !string.Equals(csv, _lastSpWatchedCsv, StringComparison.Ordinal) ||
                    now >= _nextSpRefreshTime)
                {
                    _spSnapshot = XeDisplayTelemetryService.BuildSnapshotForSubmarine(sub, _watchedScratch);
                    _lastSpSubId = subId;
                    _lastSpWatchedCsv = csv;
                    _nextSpRefreshTime = now + 0.85;
                }

                return _spSnapshot;
            }

            return XeDisplayTelemetryService.GetCachedHudTelemetry();
        }

        public void SyncSubscription(XeHudLayoutConfig layout, Character? character, bool isEditing)
        {
            if (!Authority.IsClientOnly) { return; }

            bool wantSub = character != null && (layout.Enabled || isEditing) && layout.Cards.Count > 0;
            string csv = wantSub ? CollectWatchedItemsCsv(layout, _watchedScratch, _watchedSeen) : string.Empty;
            double now = Timing.TotalTime;

            bool changed = wantSub != _lastMpSubscribed || !string.Equals(csv, _lastMpWatchedCsv, StringComparison.Ordinal);
            bool heartbeat = wantSub && now >= _nextMpResyncTime;

            if (changed || heartbeat)
            {
                _lastMpSubscribed = wantSub;
                _lastMpWatchedCsv = csv;
                _nextMpResyncTime = now + 6.0;
                XeCommandBus.RequestHudTelemetrySubscribe(wantSub, csv);
            }
        }

        public string ResolveItemName(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) { return "-"; }
            string key = itemId.Trim();
            if (_itemNameCache.TryGetValue(key, out string? cached))
            {
                return cached;
            }

            string resolved = ItemPrefab.Prefabs != null &&
                              ItemPrefab.Prefabs.TryGet(new Identifier(key), out ItemPrefab? prefab) &&
                              !string.IsNullOrWhiteSpace(prefab.Name?.Value)
                ? prefab.Name.Value
                : key;

            if (_itemNameCache.Count < 512)
            {
                _itemNameCache[key] = resolved;
            }
            return resolved;
        }

        public void ResetRound()
        {
            _itemNameCache.Clear();
            _spSnapshot = null;
            _nextSpRefreshTime = 0;
            _lastSpSubId = 0;
            _lastSpWatchedCsv = string.Empty;
            _lastMpSubscribed = false;
            _lastMpWatchedCsv = string.Empty;
            _nextMpResyncTime = 0;
        }

        private static string CollectWatchedItemsCsv(XeHudLayoutConfig layout, List<string> itemsOut, HashSet<string> seen)
        {
            itemsOut.Clear();
            seen.Clear();
            for (int i = 0; i < layout.Cards.Count && itemsOut.Count < 24; i++)
            {
                var card = layout.Cards[i];
                if (card == null || card.Kind != XeHudCardKind.StockList || card.StockItems == null) { continue; }
                for (int k = 0; k < card.StockItems.Count && itemsOut.Count < 24; k++)
                {
                    string id = (card.StockItems[k]?.ItemId ?? string.Empty).Trim();
                    if (id.Length > 0 && seen.Add(id))
                    {
                        itemsOut.Add(id);
                    }
                }
            }
            itemsOut.Sort(StringComparer.OrdinalIgnoreCase);
            return itemsOut.Count > 0 ? string.Join(",", itemsOut) : string.Empty;
        }
    }
}
#endif
