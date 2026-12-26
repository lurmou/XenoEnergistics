using System;
using System.Collections.Generic;
using System.Text;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
#if CLIENT
using Microsoft.Xna.Framework;
#endif

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Portable AE2-style digital storage cell item component storing quantized item counts
    /// and persisting compact state across campaign saves via SerializedPayload.
    /// </summary>
    public sealed class XeStorageCellComponent : ItemComponent
    {
        private readonly XeVirtualCellStore _store = new();

        [Serialize(1024, IsPropertySaveable.No, description: "Maximum storage bytes supported by this cell.")]
        public int MaxBytes { get; set; } = 1024;

        [Serialize(63, IsPropertySaveable.No, description: "Maximum distinct (Identifier, Quality) item types stored in this cell.")]
        public int MaxTypes { get; set; } = 63;

        [Serialize(8, IsPropertySaveable.No, description: "Byte overhead per distinct item type stored in this cell.")]
        public int BytesPerType { get; set; } = 8;

        [Serialize(false, IsPropertySaveable.No, description: "If true, this cell acts as an Armory Cell optimized for stateful equipment and containers.")]
        public bool IsArmoryCell { get; set; }

        private string _serializedPayload = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Compact persisted digital cell payload.", alwaysUseInstanceValues: true)]
        public string SerializedPayload
        {
            get => _serializedPayload;
            set
            {
                _serializedPayload = value ?? string.Empty;
                UpdateSellProtection();
            }
        }

        public XeVirtualCellStore Store => _store;
        public int UsedBytes => _store.UsedBytes;
        public int UsedTypes => _store.UsedTypes;
        public int StoredItemCount => _store.StoredItemCount;
        public bool IsCellEmpty => _store.IsEmpty;
        public bool IsPayloadDirty { get; private set; }

        public XeStorageCellComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            _store.Configure(MaxBytes, MaxTypes, BytesPerType, IsArmoryCell);
            if (!string.IsNullOrEmpty(_serializedPayload))
            {
                _store.Deserialize(_serializedPayload);
            }
            UpdateSellProtection();
        }

        public static event Action<ushort, bool, int, int, int, int, int>? OnCellProtectStateChanged;
        private bool _hasLastProtectNotify;
        private bool _lastNotifyDisallow;
        private int _lastNotifyCount = -1;
        private int _clientSyncedUsedTypes = -1;
        private int _clientSyncedUsedBytes = -1;
        private int _clientSyncedMaxTypes = -1;
        private int _clientSyncedMaxBytes = -1;
        private int _clientSyncedStoredCount = -1;

        public void ApplyClientCellSummary(bool disallowSelling, int usedTypes, int usedBytes, int maxTypes, int maxBytes, int storedItemCount)
        {
            _clientSyncedUsedTypes = usedTypes;
            _clientSyncedUsedBytes = usedBytes;
            _clientSyncedMaxTypes = maxTypes;
            _clientSyncedMaxBytes = maxBytes;
            _clientSyncedStoredCount = storedItemCount;
            if (item != null)
            {
                item.DisallowSelling = disallowSelling;
            }
        }

        public static bool ShouldDisallowCellSelling(bool storeIsEmpty, bool isPayloadDirty, string? serializedPayload)
        {
            return isPayloadDirty
                ? !storeIsEmpty
                : (!storeIsEmpty || !string.IsNullOrEmpty(serializedPayload));
        }

        public void UpdateSellProtection()
        {
            if (item == null) { return; }
            bool disallow = Authority.IsClientOnly && _clientSyncedStoredCount >= 0
                ? (_clientSyncedStoredCount > 0 || ShouldDisallowCellSelling(_store.IsEmpty, IsPayloadDirty, _serializedPayload))
                : ShouldDisallowCellSelling(_store.IsEmpty, IsPayloadDirty, _serializedPayload);
            item.DisallowSelling = disallow;
            item.AllowDeconstruct = !disallow;
            if (Authority.IsServerAuthority &&
                item.ID != 0 &&
                (!_hasLastProtectNotify || _lastNotifyDisallow != disallow || _lastNotifyCount != _store.StoredItemCount))
            {
                _hasLastProtectNotify = true;
                _lastNotifyDisallow = disallow;
                _lastNotifyCount = _store.StoredItemCount;
                OnCellProtectStateChanged?.Invoke(
                    item.ID,
                    disallow,
                    _store.UsedTypes,
                    _store.UsedBytes,
                    _store.MaxTypes,
                    _store.MaxBytes,
                    _store.StoredItemCount);
            }
        }

        public void MarkPayloadDirty()
        {
            IsPayloadDirty = true;
            UpdateSellProtection();
        }

        public void SyncPayloadFromStore(bool force = false)
        {
            if (!force && !IsPayloadDirty)
            {
                UpdateSellProtection();
                return;
            }
            _serializedPayload = _store.Serialize();
            IsPayloadDirty = false;
            UpdateSellProtection();
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            _store.Configure(MaxBytes, MaxTypes, BytesPerType, IsArmoryCell);
            _store.Deserialize(_serializedPayload);
            IsPayloadDirty = false;
            UpdateSellProtection();
        }

        public override void Load(ContentXElement componentElement, bool usePrefabValues, IdRemap idRemap, bool isItemSwap)
        {
            base.Load(componentElement, usePrefabValues, idRemap, isItemSwap);
            _store.Configure(MaxBytes, MaxTypes, BytesPerType, IsArmoryCell);
            _store.Deserialize(_serializedPayload);
            IsPayloadDirty = false;
            UpdateSellProtection();
        }

        public override XElement Save(XElement parentElement)
        {
            SyncPayloadFromStore(force: true);
            return base.Save(parentElement);
        }

#if CLIENT
        public override void AddTooltipInfo(ref LocalizedString name, ref LocalizedString description)
        {
            if (_store.IsEmpty && !string.IsNullOrEmpty(_serializedPayload))
            {
                _store.Configure(MaxBytes, MaxTypes, BytesPerType, IsArmoryCell);
                _store.Deserialize(_serializedPayload);
                UpdateSellProtection();
            }

            string dimHex = XMLExtensions.ToStringHex(GUIStyle.TextColorDim);
            if (_store.IsEmpty && _clientSyncedStoredCount > 0)
            {
                int cMaxB = _clientSyncedMaxBytes > 0 ? _clientSyncedMaxBytes : _store.MaxBytes;
                int cMaxT = _clientSyncedMaxTypes > 0 ? _clientSyncedMaxTypes : _store.MaxTypes;
                int cPct = cMaxB > 0 ? Math.Clamp((int)MathF.Round(_clientSyncedUsedBytes * 100f / cMaxB), 0, 100) : 0;
                Color cClr = cPct >= 95 ? GUIStyle.Red : (cPct >= 75 ? GUIStyle.Orange : GUIStyle.Green);
                string cHex = XMLExtensions.ToStringHex(cClr);
                string cBadge = TextManager.GetWithVariables(
                    "xe.cell.tooltip.badge",
                    ("%1", _clientSyncedUsedTypes.ToString()),
                    ("%2", _clientSyncedUsedBytes.ToString()),
                    ("%3", cMaxB.ToString()))
                    .Fallback($"{_clientSyncedUsedTypes} types / {_clientSyncedUsedBytes}/{cMaxB}B").Value;
                name = $"{name} ‖color:{cHex}‖[{cBadge}]‖color:end‖";
                string cSummary = TextManager.GetWithVariables(
                    "xe.cell.tooltip.summary",
                    ("%1", _clientSyncedUsedTypes.ToString()),
                    ("%2", cMaxT.ToString()),
                    ("%3", _clientSyncedUsedBytes.ToString()),
                    ("%4", cMaxB.ToString()),
                    ("%5", cPct.ToString()),
                    ("%6", _clientSyncedStoredCount.ToString()))
                    .Fallback($"Stored: {_clientSyncedUsedTypes}/{cMaxT} types / {_clientSyncedUsedBytes}/{cMaxB} B ({cPct}%) / {_clientSyncedStoredCount} items").Value;
                description = string.IsNullOrEmpty(description?.Value)
                    ? $"‖color:{cHex}‖{cSummary}‖color:end‖"
                    : $"‖color:{cHex}‖{cSummary}‖color:end‖\n{description}";
                return;
            }
            if (_store.IsEmpty)
            {
                string emptyBadge = TextManager.Get("xe.cell.tooltip.empty").Fallback("Empty").Value;
                name = $"{name} ‖color:{dimHex}‖[{emptyBadge}]‖color:end‖";

                string capLine = TextManager.GetWithVariables(
                    "xe.cell.tooltip.capacity",
                    ("%1", _store.MaxTypes.ToString()),
                    ("%2", _store.MaxBytes.ToString()))
                    .Fallback($"Stored: 0/{_store.MaxTypes} types / 0/{_store.MaxBytes} B").Value;

                description = string.IsNullOrEmpty(description?.Value)
                    ? $"‖color:{dimHex}‖{capLine}‖color:end‖"
                    : $"‖color:{dimHex}‖{capLine}‖color:end‖\n{description}";
                return;
            }

            int bytePct = _store.MaxBytes > 0
                ? Math.Clamp((int)MathF.Round(_store.UsedBytes * 100f / _store.MaxBytes), 0, 100)
                : 0;
            Color usageColor = bytePct >= 95
                ? GUIStyle.Red
                : (bytePct >= 75 ? GUIStyle.Orange : GUIStyle.Green);
            string usageHex = XMLExtensions.ToStringHex(usageColor);

            string badge = TextManager.GetWithVariables(
                "xe.cell.tooltip.badge",
                ("%1", _store.UsedTypes.ToString()),
                ("%2", _store.UsedBytes.ToString()),
                ("%3", _store.MaxBytes.ToString()))
                .Fallback($"{_store.UsedTypes} types / {_store.UsedBytes}/{_store.MaxBytes}B").Value;
            name = $"{name} ‖color:{usageHex}‖[{badge}]‖color:end‖";

            var sb = new StringBuilder(256);
            string summaryLine = TextManager.GetWithVariables(
                "xe.cell.tooltip.summary",
                ("%1", _store.UsedTypes.ToString()),
                ("%2", _store.MaxTypes.ToString()),
                ("%3", _store.UsedBytes.ToString()),
                ("%4", _store.MaxBytes.ToString()),
                ("%5", bytePct.ToString()),
                ("%6", _store.StoredItemCount.ToString()))
                .Fallback($"Stored: {_store.UsedTypes}/{_store.MaxTypes} types / {_store.UsedBytes}/{_store.MaxBytes} B ({bytePct}%) / {_store.StoredItemCount} items").Value;
            sb.Append("‖color:").Append(usageHex).Append('‖').Append(summaryLine).Append("‖color:end‖");

            var snapshots = _store.BuildItemSnapshots(static id =>
                ItemPrefab.Prefabs.TryGet(id, out var p) && p != null ? Math.Max(1, p.MaxStackSize) : 1);

            if (snapshots.Count > 0)
            {
                var grouped = new Dictionary<(Identifier Id, int Quality), int>(snapshots.Count);
                for (int i = 0; i < snapshots.Count; i++)
                {
                    var snap = snapshots[i];
                    var gk = (snap.Key.Identifier, snap.Key.Quality);
                    grouped[gk] = grouped.GetValueOrDefault(gk) + snap.Count;
                }

                var sorted = new List<(string DisplayName, int Quality, int Count)>(grouped.Count);
                foreach (var kv in grouped)
                {
                    string displayName = ItemPrefab.Prefabs.TryGet(kv.Key.Id, out var prefab) && prefab != null
                        ? (prefab.Name?.Value ?? kv.Key.Id.Value)
                        : kv.Key.Id.Value;
                    sorted.Add((displayName, kv.Key.Quality, kv.Value));
                }

                sorted.Sort(static (a, b) =>
                {
                    int cntCmp = b.Count.CompareTo(a.Count);
                    if (cntCmp != 0) { return cntCmp; }
                    int nameCmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                    if (nameCmp != 0) { return nameCmp; }
                    return b.Quality.CompareTo(a.Quality);
                });

                bool expanded = PlayerInput.KeyDown(InputType.ContextualCommand) || PlayerInput.IsShiftDown();
                int limit = expanded ? 18 : 5;
                int shown = Math.Min(limit, sorted.Count);
                string nameHex = XMLExtensions.ToStringHex(GUIStyle.TextColorBright);
                string countHex = XMLExtensions.ToStringHex(Color.LightCyan);

                for (int i = 0; i < shown; i++)
                {
                    var row = sorted[i];
                    string qSuffix = row.Quality > 0
                        ? $" ‖color:{GetQualityHex(row.Quality)}‖Q{row.Quality}‖color:end‖"
                        : string.Empty;
                    sb.Append("\n  • ‖color:").Append(nameHex).Append('‖')
                      .Append(row.DisplayName).Append("‖color:end‖")
                      .Append(qSuffix)
                      .Append(" ‖color:").Append(countHex).Append("‖×").Append(row.Count).Append("‖color:end‖");
                }

                int remaining = sorted.Count - shown;
                if (remaining > 0)
                {
                    string moreText = expanded
                        ? TextManager.GetWithVariable("xe.cell.tooltip.moreexpanded", "%1", remaining.ToString())
                            .Fallback($"  ... +{remaining} more types").Value
                        : TextManager.GetWithVariable("xe.cell.tooltip.more", "%1", remaining.ToString())
                            .Fallback($"  ... +{remaining} more types (hold ‖color:gui.blue‖[Shift]‖color:end‖ to expand)").Value;
                    sb.Append("\n‖color:").Append(dimHex).Append('‖').Append(moreText).Append("‖color:end‖");
                }
            }

            string headerBlock = sb.ToString();
            description = string.IsNullOrEmpty(description?.Value)
                ? headerBlock
                : $"{headerBlock}\n{description}";
        }

        private static string GetQualityHex(int quality) => quality switch
        {
            1 => "#78E08F",
            2 => "#64B5F6",
            _ => "#FFD54F"
        };
#endif
    }
}
