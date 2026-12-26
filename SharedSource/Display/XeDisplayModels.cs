using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Display
{
    public enum XeDisplayWidgetType
    {
        ItemStock = 0,
        ProgressBar = 1,
        StockChart = 2,
        MachineStatus = 3,
        FaultList = 4,
        RemoteSwitch = 5,
        TextLabel = 6,
        NetworkPerf = 7,
        EnergyPool = 8
    }

    public enum XeDisplayTheme
    {
        DeepSea = 0,
        Midnight = 1,
        AmberTac = 2
    }

    public enum XeChartMode
    {
        StockHistory = 0,
        ThroughputPerMin = 1
    }

    public enum XeProgressMode
    {
        ItemTarget = 0,
        GridSlotUsage = 1,
        VirtualDriveUsage = 2
    }

    public enum XeVanillaDisplayFormat
    {
        CountOnly = 0,
        NameAndCount = 1,
        CompactAlert = 2
    }

    public sealed class XeDisplayWidgetConfig
    {
        public string Id { get; set; } = string.Empty;
        public XeDisplayWidgetType Type { get; set; } = XeDisplayWidgetType.ItemStock;
        public int Col { get; set; }
        public int Row { get; set; }
        public int ColSpan { get; set; } = 1;
        public int RowSpan { get; set; } = 1;
        public bool Staged { get; set; }
        public string TargetItemId { get; set; } = string.Empty;
        public bool OnlyCountUsable { get; set; } = true;
        public int Threshold { get; set; } = 0;
        public int TargetCount { get; set; } = 12;
        public XeChartMode ChartMode { get; set; } = XeChartMode.StockHistory;
        public XeProgressMode ProgressMode { get; set; } = XeProgressMode.ItemTarget;
        public ushort TargetMachineId { get; set; }
        public int SwitchChannel { get; set; } = 1;
        public bool SwitchState { get; set; }
        public int SignalOutputChannel { get; set; } = 0;
        public XeEmitterOutputMode SignalOutputMode { get; set; } = XeEmitterOutputMode.BelowThreshold;
        public string Text { get; set; } = string.Empty;
        public int ColorPreset { get; set; }
        public int TextSize { get; set; } = 1;

        public XeDisplayWidgetConfig Clone(bool preserveId = true)
        {
            return new XeDisplayWidgetConfig
            {
                Id = preserveId ? (Id ?? string.Empty) : Guid.NewGuid().ToString("N")[..8],
                Type = Type,
                Col = Col,
                Row = Row,
                ColSpan = Math.Clamp(ColSpan, 1, 16),
                RowSpan = Math.Clamp(RowSpan, 1, 16),
                Staged = Staged,
                TargetItemId = TargetItemId ?? string.Empty,
                OnlyCountUsable = OnlyCountUsable,
                Threshold = Math.Clamp(Threshold, 0, 999999),
                TargetCount = Math.Clamp(TargetCount, 1, 999999),
                ChartMode = ChartMode,
                ProgressMode = ProgressMode,
                TargetMachineId = TargetMachineId,
                SwitchChannel = SwitchChannel == 2 ? 2 : 1,
                SwitchState = SwitchState,
                SignalOutputChannel = Math.Clamp(SignalOutputChannel, 0, 2),
                SignalOutputMode = Enum.IsDefined(typeof(XeEmitterOutputMode), SignalOutputMode) ? SignalOutputMode : XeEmitterOutputMode.BelowThreshold,
                Text = Text ?? string.Empty,
                ColorPreset = Math.Clamp(ColorPreset, 0, 4),
                TextSize = Math.Clamp(TextSize, 0, 2)
            };
        }
    }

    public sealed class XeDisplayConfig
    {
        public string DisplayName { get; set; } = string.Empty;
        public bool Standalone { get; set; }
        public int MergeGroup { get; set; }
        public XeDisplayTheme Theme { get; set; } = XeDisplayTheme.DeepSea;
        public List<XeDisplayWidgetConfig> Widgets { get; set; } = new();

        public XeDisplayConfig Clone()
        {
            var copy = new XeDisplayConfig
            {
                DisplayName = DisplayName ?? string.Empty,
                Standalone = Standalone,
                MergeGroup = Math.Clamp(MergeGroup, 0, 3),
                Theme = Theme,
                Widgets = new List<XeDisplayWidgetConfig>(Widgets.Count)
            };
            for (int i = 0; i < Widgets.Count; i++)
            {
                if (Widgets[i] != null)
                {
                    copy.Widgets.Add(Widgets[i].Clone());
                }
            }
            return copy;
        }
    }

    public static class XeDisplayConfigCodec
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public static string Serialize(XeDisplayConfig? config)
        {
            var safe = Normalize(config);
            return JsonSerializer.Serialize(safe, JsonOptions);
        }

        public const int MaxSerializedLength = 32 * 1024;

        public static bool TryDeserialize(string? json, out XeDisplayConfig config)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                config = new XeDisplayConfig();
                return true;
            }
            if (json.Length > MaxSerializedLength)
            {
                config = new XeDisplayConfig();
                return false;
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<XeDisplayConfig>(json, JsonOptions);
                if (parsed == null)
                {
                    config = new XeDisplayConfig();
                    return false;
                }
                config = Normalize(parsed);
                return true;
            }
            catch
            {
                config = new XeDisplayConfig();
                return false;
            }
        }

        public static XeDisplayConfig Deserialize(string? json)
        {
            TryDeserialize(json, out var cfg);
            return cfg;
        }

        public static XeDisplayConfig Normalize(XeDisplayConfig? config)
        {
            if (config == null)
            {
                return new XeDisplayConfig();
            }

            var result = new XeDisplayConfig
            {
                DisplayName = (config.DisplayName ?? string.Empty).Trim(),
                Standalone = config.Standalone,
                MergeGroup = Math.Clamp(config.MergeGroup, 0, 3),
                Theme = Enum.IsDefined(typeof(XeDisplayTheme), config.Theme) ? config.Theme : XeDisplayTheme.DeepSea,
                Widgets = new List<XeDisplayWidgetConfig>()
            };

            if (result.DisplayName.Length > 40)
            {
                result.DisplayName = result.DisplayName[..40];
            }

            if (config.Widgets != null)
            {
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                int maxCount = Math.Min(config.Widgets.Count, 64);
                for (int i = 0; i < maxCount; i++)
                {
                    var w = config.Widgets[i];
                    if (w == null) { continue; }
                    var normalized = w.Clone(preserveId: true);
                    normalized.Type = Enum.IsDefined(typeof(XeDisplayWidgetType), normalized.Type)
                        ? normalized.Type
                        : XeDisplayWidgetType.ItemStock;
                    normalized.ChartMode = Enum.IsDefined(typeof(XeChartMode), normalized.ChartMode)
                        ? normalized.ChartMode
                        : XeChartMode.StockHistory;
                    normalized.ProgressMode = Enum.IsDefined(typeof(XeProgressMode), normalized.ProgressMode)
                        ? normalized.ProgressMode
                        : XeProgressMode.ItemTarget;
                    normalized.SignalOutputChannel = Math.Clamp(normalized.SignalOutputChannel, 0, 2);
                    normalized.SignalOutputMode = Enum.IsDefined(typeof(XeEmitterOutputMode), normalized.SignalOutputMode)
                        ? normalized.SignalOutputMode
                        : XeEmitterOutputMode.BelowThreshold;
                    normalized.Col = Math.Max(0, normalized.Col);
                    normalized.Row = Math.Max(0, normalized.Row);
                    normalized.TargetItemId = (normalized.TargetItemId ?? string.Empty).Trim();
                    if (normalized.Text.Length > 64)
                    {
                        normalized.Text = normalized.Text[..64];
                    }
                    if (string.IsNullOrWhiteSpace(normalized.Id) || !seenIds.Add(normalized.Id))
                    {
                        do
                        {
                            normalized.Id = Guid.NewGuid().ToString("N")[..8];
                        }
                        while (!seenIds.Add(normalized.Id));
                    }
                    result.Widgets.Add(normalized);
                }
            }

            return result;
        }
    }

    public static class XeDisplayLayoutHelper
    {
        public static bool CanPlace(
            XeDisplayConfig cfg,
            int gridCols,
            int gridRows,
            string? ignoreWidgetId,
            int col,
            int row,
            int colSpan,
            int rowSpan)
        {
            if (cfg == null || gridCols <= 0 || gridRows <= 0) { return false; }
            if (col < 0 || row < 0 || colSpan < 1 || rowSpan < 1) { return false; }
            if (col + colSpan > gridCols || row + rowSpan > gridRows) { return false; }

            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                var other = cfg.Widgets[i];
                if (other == null || other.Staged) { continue; }
                if (!string.IsNullOrEmpty(ignoreWidgetId) && string.Equals(other.Id, ignoreWidgetId, StringComparison.Ordinal))
                {
                    continue;
                }

                bool overlapX = col < other.Col + other.ColSpan && col + colSpan > other.Col;
                bool overlapY = row < other.Row + other.RowSpan && row + rowSpan > other.Row;
                if (overlapX && overlapY)
                {
                    return false;
                }
            }

            return true;
        }

        public static bool TryFindFirstEmptyCell(
            XeDisplayConfig cfg,
            int gridCols,
            int gridRows,
            int colSpan,
            int rowSpan,
            out int col,
            out int row,
            string? ignoreWidgetId = null)
        {
            for (int r = 0; r <= gridRows - rowSpan; r++)
            {
                for (int c = 0; c <= gridCols - colSpan; c++)
                {
                    if (CanPlace(cfg, gridCols, gridRows, ignoreWidgetId, c, r, colSpan, rowSpan))
                    {
                        col = c;
                        row = r;
                        return true;
                    }
                }
            }

            col = 0;
            row = 0;
            return false;
        }

        /// <summary>
        /// Moves any active widgets exceeding resized screen dimensions (or overlapping) into the staging tray
        /// so configurations are never silently lost when panels are detached or resized.
        /// </summary>
        public static int ClampLayoutToGrid(XeDisplayConfig cfg, int gridCols, int gridRows)
        {
            if (cfg == null) { return 0; }
            int moved = 0;
            var temp = new XeDisplayConfig();

            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                var w = cfg.Widgets[i];
                if (w == null || w.Staged) { continue; }
                if (CanPlace(temp, gridCols, gridRows, null, w.Col, w.Row, w.ColSpan, w.RowSpan))
                {
                    temp.Widgets.Add(w);
                }
                else
                {
                    w.Staged = true;
                    moved++;
                }
            }

            return moved;
        }

        public static XeDisplayConfig CloneConfig(XeDisplayConfig source, bool keepStandaloneAndGroup = false)
        {
            var copy = source?.Clone() ?? new XeDisplayConfig();
            if (!keepStandaloneAndGroup)
            {
                copy.Standalone = false;
                copy.MergeGroup = 0;
            }
            for (int i = 0; i < copy.Widgets.Count; i++)
            {
                copy.Widgets[i].Id = Guid.NewGuid().ToString("N")[..8];
            }
            return copy;
        }

        public static int ClearInvalidWidgets(
            XeDisplayConfig cfg,
            Func<string, bool> isValidItemId,
            Func<ushort, bool> isValidMachineId)
        {
            if (cfg == null) { return 0; }
            int removed = 0;
            for (int i = cfg.Widgets.Count - 1; i >= 0; i--)
            {
                var w = cfg.Widgets[i];
                bool invalid = false;
                if (w.Type == XeDisplayWidgetType.ItemStock ||
                    w.Type == XeDisplayWidgetType.StockChart ||
                    (w.Type == XeDisplayWidgetType.ProgressBar && w.ProgressMode == XeProgressMode.ItemTarget))
                {
                    if (!string.IsNullOrWhiteSpace(w.TargetItemId) && !isValidItemId(w.TargetItemId))
                    {
                        invalid = true;
                    }
                }
                else if (w.Type == XeDisplayWidgetType.MachineStatus && w.TargetMachineId != 0)
                {
                    if (!isValidMachineId(w.TargetMachineId))
                    {
                        invalid = true;
                    }
                }

                if (invalid)
                {
                    cfg.Widgets.RemoveAt(i);
                    removed++;
                }
            }
            return removed;
        }

        public static XeDisplayWidgetConfig? FindWidgetAtCell(XeDisplayConfig cfg, int col, int row)
        {
            if (cfg == null) { return null; }
            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                var w = cfg.Widgets[i];
                if (w == null || w.Staged) { continue; }
                if (col >= w.Col && col < w.Col + w.ColSpan && row >= w.Row && row < w.Row + w.RowSpan)
                {
                    return w;
                }
            }
            return null;
        }
    }

    public sealed class XeDisplayUndoStack
    {
        private readonly List<string> _undoStack = new();
        private readonly List<string> _redoStack = new();
        private readonly int _maxDepth;

        public XeDisplayUndoStack(int maxDepth = 20)
        {
            _maxDepth = Math.Max(2, maxDepth);
        }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        public void PushSnapshot(XeDisplayConfig currentBeforeEdit)
        {
            string json = XeDisplayConfigCodec.Serialize(currentBeforeEdit);
            if (_undoStack.Count > 0 && string.Equals(_undoStack[^1], json, StringComparison.Ordinal))
            {
                return;
            }
            _undoStack.Add(json);
            if (_undoStack.Count > _maxDepth)
            {
                _undoStack.RemoveAt(0);
            }
            _redoStack.Clear();
        }

        public XeDisplayConfig? Undo(XeDisplayConfig current)
        {
            if (_undoStack.Count == 0) { return null; }
            string prev = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _redoStack.Add(XeDisplayConfigCodec.Serialize(current));
            return XeDisplayConfigCodec.Deserialize(prev);
        }

        public XeDisplayConfig? Redo(XeDisplayConfig current)
        {
            if (_redoStack.Count == 0) { return null; }
            string next = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            _undoStack.Add(XeDisplayConfigCodec.Serialize(current));
            return XeDisplayConfigCodec.Deserialize(next);
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }

    public sealed class XeVanillaDisplayBinding
    {
        public ushort DisplayItemId { get; set; }
        public string TargetItemId { get; set; } = string.Empty;
        public XeVanillaDisplayFormat Format { get; set; } = XeVanillaDisplayFormat.NameAndCount;
        public bool OnlyCountUsable { get; set; } = true;
        public int LowThreshold { get; set; } = 4;
        public string CustomLabel { get; set; } = string.Empty;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PrefabId { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SubName { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? LocalX { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? LocalY { get; set; }

        public XeVanillaDisplayBinding Clone()
        {
            return new XeVanillaDisplayBinding
            {
                DisplayItemId = DisplayItemId,
                TargetItemId = TargetItemId ?? string.Empty,
                Format = Format,
                OnlyCountUsable = OnlyCountUsable,
                LowThreshold = Math.Clamp(LowThreshold, 0, 999999),
                CustomLabel = CustomLabel ?? string.Empty,
                PrefabId = PrefabId,
                SubName = SubName,
                LocalX = LocalX.HasValue && float.IsFinite(LocalX.Value) ? LocalX : null,
                LocalY = LocalY.HasValue && float.IsFinite(LocalY.Value) ? LocalY : null
            };
        }
    }

    public static class XeVanillaDisplayCodec
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        public static string SerializeBinding(XeVanillaDisplayBinding binding)
        {
            return JsonSerializer.Serialize(Normalize(binding), JsonOptions);
        }

        public const int MaxBindingSerializedLength = 8 * 1024;

        public static XeVanillaDisplayBinding DeserializeBinding(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxBindingSerializedLength)
            {
                return new XeVanillaDisplayBinding();
            }
            try
            {
                var parsed = JsonSerializer.Deserialize<XeVanillaDisplayBinding>(json, JsonOptions);
                return Normalize(parsed);
            }
            catch
            {
                return new XeVanillaDisplayBinding();
            }
        }

        public const int MaxListSerializedLength = 32 * 1024;

        public static string SerializeList(IReadOnlyCollection<XeVanillaDisplayBinding>? bindings)
        {
            if (bindings == null || bindings.Count == 0) { return string.Empty; }
            var list = new List<XeVanillaDisplayBinding>(bindings.Count);
            foreach (var b in bindings)
            {
                if (b != null && !string.IsNullOrWhiteSpace(b.TargetItemId) &&
                    (b.DisplayItemId != 0 || !string.IsNullOrWhiteSpace(b.PrefabId)))
                {
                    list.Add(Normalize(b));
                }
            }
            return list.Count == 0 ? string.Empty : JsonSerializer.Serialize(list, JsonOptions);
        }

        public static string RemapSerializedBindings(string? json, Func<int, ushort> remapId)
        {
            if (string.IsNullOrWhiteSpace(json) || remapId == null)
            {
                return string.Empty;
            }
            if (!TryDeserializeList(json, out var parsed))
            {
                // Preserve corrupt or oversized raw blob verbatim rather than wiping on next save
                return json;
            }
            if (parsed.Count == 0)
            {
                return string.Empty;
            }
            var seen = new HashSet<ushort>();
            var remapped = new List<XeVanillaDisplayBinding>(parsed.Count);
            for (int i = 0; i < parsed.Count; i++)
            {
                var b = parsed[i];
                if (b == null || string.IsNullOrWhiteSpace(b.TargetItemId))
                {
                    continue;
                }
                ushort mapped = b.DisplayItemId != 0 ? remapId(b.DisplayItemId) : (ushort)0;
                if (mapped != 0 && seen.Add(mapped))
                {
                    var clone = b.Clone();
                    clone.DisplayItemId = mapped;
                    remapped.Add(clone);
                }
                else if (mapped == 0 && !string.IsNullOrWhiteSpace(b.PrefabId))
                {
                    var pending = b.Clone();
                    pending.DisplayItemId = 0;
                    remapped.Add(pending);
                }
            }
            return remapped.Count == 0 ? string.Empty : SerializeList(remapped);
        }

        public static bool TryDeserializeList(string? json, out List<XeVanillaDisplayBinding> bindings)
        {
            var rawOk = XenoEnergistics.Core.XePersistentJson.TryDeserializeArray(
                json,
                MaxListSerializedLength,
                out List<XeVanillaDisplayBinding> raw,
                options: JsonOptions);
            bindings = new List<XeVanillaDisplayBinding>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                var b = Normalize(raw[i]);
                if (!string.IsNullOrWhiteSpace(b.TargetItemId) &&
                    (b.DisplayItemId != 0 || !string.IsNullOrWhiteSpace(b.PrefabId)))
                {
                    bindings.Add(b);
                }
            }
            return rawOk && (raw.Count == 0 || bindings.Count > 0);
        }

        public static List<XeVanillaDisplayBinding> DeserializeList(string? json)
        {
            TryDeserializeList(json, out var outList);
            return outList;
        }

        public static XeVanillaDisplayBinding Normalize(XeVanillaDisplayBinding? b)
        {
            if (b == null) { return new XeVanillaDisplayBinding(); }
            var label = (b.CustomLabel ?? string.Empty).Trim();
            if (label.Length > 24) { label = label[..24]; }
            return new XeVanillaDisplayBinding
            {
                DisplayItemId = b.DisplayItemId,
                TargetItemId = (b.TargetItemId ?? string.Empty).Trim(),
                Format = Enum.IsDefined(typeof(XeVanillaDisplayFormat), b.Format) ? b.Format : XeVanillaDisplayFormat.NameAndCount,
                OnlyCountUsable = b.OnlyCountUsable,
                LowThreshold = Math.Clamp(b.LowThreshold, 0, 999999),
                CustomLabel = label,
                PrefabId = string.IsNullOrWhiteSpace(b.PrefabId) ? null : b.PrefabId.Trim(),
                SubName = string.IsNullOrWhiteSpace(b.SubName) ? null : b.SubName.Trim(),
                LocalX = b.LocalX.HasValue && float.IsFinite(b.LocalX.Value) ? b.LocalX : null,
                LocalY = b.LocalY.HasValue && float.IsFinite(b.LocalY.Value) ? b.LocalY : null
            };
        }

        public static int EvaluateAlertLevel(int count, int lowThreshold, bool gridOnline)
        {
            if (!gridOnline) { return 0; } // Offline
            if (count <= 0) { return 1; }  // Critical/Empty
            if (count <= Math.Max(0, lowThreshold)) { return 2; } // Low
            return 3; // Normal
        }

        public static string FormatDisplayText(
            XeVanillaDisplayBinding binding,
            string resolvedItemName,
            int count,
            bool gridOnline,
            bool isCompactNumberDisplay = false)
        {
            if (!gridOnline)
            {
                return isCompactNumberDisplay ? "--" : "XE OFF";
            }

            string label = !string.IsNullOrWhiteSpace(binding.CustomLabel)
                ? binding.CustomLabel.Trim()
                : (!string.IsNullOrWhiteSpace(resolvedItemName) ? resolvedItemName : binding.TargetItemId);

            int safeCount = Math.Max(0, count);
            if (isCompactNumberDisplay)
            {
                return binding.Format == XeVanillaDisplayFormat.CompactAlert && safeCount <= binding.LowThreshold
                    ? $"!{safeCount}"
                    : safeCount.ToString();
            }

            return binding.Format switch
            {
                XeVanillaDisplayFormat.CountOnly => safeCount.ToString(),
                XeVanillaDisplayFormat.CompactAlert => safeCount <= binding.LowThreshold
                    ? $"[! {safeCount}] {label}"
                    : $"{label}: {safeCount}",
                _ => $"{label}: {safeCount}"
            };
        }
    }

    public sealed class XeDisplayDirectoryEntry
    {
        public ushort EntityId { get; set; }
        public bool IsVanillaDisplay { get; set; }
        public string Label { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string PayloadJson { get; set; } = string.Empty;
    }

    public sealed class XeDisplayFaultEntry
    {
        public ushort EntityId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string RoomName { get; set; } = string.Empty;
        public string ReasonKey { get; set; } = string.Empty;
        public float ConditionPct { get; set; }
        public bool IsCritical { get; set; }
    }

    public sealed class XeDisplayMachineSummary
    {
        public ushort EntityId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string StatusKey { get; set; } = string.Empty;
        public float Progress { get; set; }
        public string Detail { get; set; } = string.Empty;
        public bool IsHealthy { get; set; }
    }

    public sealed class XeDisplayItemTelemetry
    {
        public string ItemId { get; set; } = string.Empty;
        public int UsableCount { get; set; }
        public int TotalCount { get; set; }
        public float ThroughputPerMin { get; set; }
        public List<int> History { get; set; } = new();
    }

    public sealed class XeDisplayTelemetrySnapshot
    {
        public ushort MasterPanelId { get; set; }
        public ushort GridId { get; set; }
        public bool GridOnline { get; set; }
        public int UsedSlots { get; set; }
        public int TotalSlots { get; set; }
        public int VirtualUsedBytes { get; set; }
        public int VirtualMaxBytes { get; set; }
        public int BandwidthUsed { get; set; }
        public int BandwidthMax { get; set; }
        public int ActiveCraftJobs { get; set; }
        public double AvgTickMicros { get; set; }
        public float EnergyStoredWMin { get; set; }
        public float EnergyCapacityWMin { get; set; }
        public float EnergyNetFlowWatts { get; set; }
        public float EnergyEtaSeconds { get; set; }
        public int EnergyCellCount { get; set; }
        public int PowerHubMode { get; set; }
        public float EnergyReserveRatio { get; set; }
        public float EnergyChargeLimitRatio { get; set; }
        public int WirelessDeviceCount { get; set; }
        public float WirelessDemandWatts { get; set; }
        public float WirelessEma5sWatts { get; set; }
        public float WirelessEma30sWatts { get; set; }
        public int WirelessProfile { get; set; }
        public bool WirelessShedding { get; set; }
        public List<XeDisplayItemTelemetry> Items { get; set; } = new();
        public List<XeDisplayMachineSummary> Machines { get; set; } = new();
        public List<XeDisplayFaultEntry> Faults { get; set; } = new();
        public List<string> CraftSummaries { get; set; } = new();
    }

    public enum XeDisplaySyncDecision
    {
        IgnoreLocalEcho = 0,
        AdoptRemote = 1
    }

    /// <summary>
    /// Tracks recently committed local display config payloads so client editors do not
    /// overwrite their live working model (or roll back rapid consecutive edits) when the
    /// server broadcasts back an echo of their own update in multiplayer.
    /// </summary>
    public sealed class XeDisplaySyncGuard
    {
        private readonly List<(string Json, double Timestamp)> _pending = new();
        private readonly int _maxPending;
        private readonly double _ttlSeconds;

        public XeDisplaySyncGuard(int maxPending = 16, double ttlSeconds = 4.0)
        {
            _maxPending = Math.Max(1, maxPending);
            _ttlSeconds = Math.Max(0.25, ttlSeconds);
        }

        public int PendingCount => _pending.Count;

        public void RecordLocalCommit(string serializedJson, double nowSeconds)
        {
            PruneExpired(nowSeconds);
            string normalized = serializedJson ?? string.Empty;
            _pending.Add((normalized, nowSeconds));
            while (_pending.Count > _maxPending)
            {
                _pending.RemoveAt(0);
            }
        }

        public XeDisplaySyncDecision EvaluateIncomingSync(string currentWorkingJson, string incomingJson, double nowSeconds)
        {
            PruneExpired(nowSeconds);
            string cur = currentWorkingJson ?? string.Empty;
            string inc = incomingJson ?? string.Empty;

            if (string.Equals(cur, inc, StringComparison.Ordinal))
            {
                _pending.Clear();
                return XeDisplaySyncDecision.IgnoreLocalEcho;
            }

            for (int i = 0; i < _pending.Count; i++)
            {
                if (string.Equals(_pending[i].Json, inc, StringComparison.Ordinal))
                {
                    _pending.RemoveRange(0, i + 1);
                    return XeDisplaySyncDecision.IgnoreLocalEcho;
                }
            }

            _pending.Clear();
            return XeDisplaySyncDecision.AdoptRemote;
        }

        public void Clear()
        {
            _pending.Clear();
        }

        private void PruneExpired(double nowSeconds)
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (nowSeconds - _pending[i].Timestamp > _ttlSeconds || nowSeconds < _pending[i].Timestamp - 1.0)
                {
                    _pending.RemoveAt(i);
                }
            }
        }
    }
}
