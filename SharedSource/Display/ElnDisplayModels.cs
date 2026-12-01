using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;

namespace ELN.Display
{
    public enum ElnDisplayWidgetType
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

    public enum ElnDisplayTheme
    {
        DeepSea = 0,
        Midnight = 1,
        AmberTac = 2
    }

    public enum ElnChartMode
    {
        StockHistory = 0,
        ThroughputPerMin = 1
    }

    public enum ElnProgressMode
    {
        ItemTarget = 0,
        GridSlotUsage = 1,
        VirtualDriveUsage = 2
    }

    public enum ElnVanillaDisplayFormat
    {
        CountOnly = 0,
        NameAndCount = 1,
        CompactAlert = 2
    }

    public sealed class ElnDisplayWidgetConfig
    {
        public string Id { get; set; } = string.Empty;
        public ElnDisplayWidgetType Type { get; set; } = ElnDisplayWidgetType.ItemStock;
        public int Col { get; set; }
        public int Row { get; set; }
        public int ColSpan { get; set; } = 1;
        public int RowSpan { get; set; } = 1;
        public bool Staged { get; set; }
        public string TargetItemId { get; set; } = string.Empty;
        public bool OnlyCountUsable { get; set; } = true;
        public int Threshold { get; set; } = 4;
        public int TargetCount { get; set; } = 12;
        public ElnChartMode ChartMode { get; set; } = ElnChartMode.StockHistory;
        public ElnProgressMode ProgressMode { get; set; } = ElnProgressMode.ItemTarget;
        public ushort TargetMachineId { get; set; }
        public int SwitchChannel { get; set; } = 1;
        public bool SwitchState { get; set; }
        public string Text { get; set; } = string.Empty;
        public int ColorPreset { get; set; }
        public int TextSize { get; set; } = 1;

        public ElnDisplayWidgetConfig Clone(bool preserveId = true)
        {
            return new ElnDisplayWidgetConfig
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
                Text = Text ?? string.Empty,
                ColorPreset = Math.Clamp(ColorPreset, 0, 4),
                TextSize = Math.Clamp(TextSize, 0, 2)
            };
        }
    }

    public sealed class ElnDisplayConfig
    {
        public string DisplayName { get; set; } = string.Empty;
        public bool Standalone { get; set; }
        public int MergeGroup { get; set; }
        public ElnDisplayTheme Theme { get; set; } = ElnDisplayTheme.DeepSea;
        public List<ElnDisplayWidgetConfig> Widgets { get; set; } = new();

        public ElnDisplayConfig Clone()
        {
            var copy = new ElnDisplayConfig
            {
                DisplayName = DisplayName ?? string.Empty,
                Standalone = Standalone,
                MergeGroup = Math.Clamp(MergeGroup, 0, 3),
                Theme = Theme,
                Widgets = new List<ElnDisplayWidgetConfig>(Widgets.Count)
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

    public static class ElnDisplayConfigCodec
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public static string Serialize(ElnDisplayConfig? config)
        {
            var safe = Normalize(config);
            return JsonSerializer.Serialize(safe, JsonOptions);
        }

        public static ElnDisplayConfig Deserialize(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new ElnDisplayConfig();
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<ElnDisplayConfig>(json, JsonOptions);
                return Normalize(parsed);
            }
            catch
            {
                return new ElnDisplayConfig();
            }
        }

        public static ElnDisplayConfig Normalize(ElnDisplayConfig? config)
        {
            if (config == null)
            {
                return new ElnDisplayConfig();
            }

            var result = new ElnDisplayConfig
            {
                DisplayName = (config.DisplayName ?? string.Empty).Trim(),
                Standalone = config.Standalone,
                MergeGroup = Math.Clamp(config.MergeGroup, 0, 3),
                Theme = Enum.IsDefined(typeof(ElnDisplayTheme), config.Theme) ? config.Theme : ElnDisplayTheme.DeepSea,
                Widgets = new List<ElnDisplayWidgetConfig>()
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
                    normalized.Type = Enum.IsDefined(typeof(ElnDisplayWidgetType), normalized.Type)
                        ? normalized.Type
                        : ElnDisplayWidgetType.ItemStock;
                    normalized.ChartMode = Enum.IsDefined(typeof(ElnChartMode), normalized.ChartMode)
                        ? normalized.ChartMode
                        : ElnChartMode.StockHistory;
                    normalized.ProgressMode = Enum.IsDefined(typeof(ElnProgressMode), normalized.ProgressMode)
                        ? normalized.ProgressMode
                        : ElnProgressMode.ItemTarget;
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

    public static class ElnDisplayLayoutHelper
    {
        public static bool CanPlace(
            ElnDisplayConfig cfg,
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
            ElnDisplayConfig cfg,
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
        public static int ClampLayoutToGrid(ElnDisplayConfig cfg, int gridCols, int gridRows)
        {
            if (cfg == null) { return 0; }
            int moved = 0;
            var temp = new ElnDisplayConfig();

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

        public static ElnDisplayConfig CloneConfig(ElnDisplayConfig source, bool keepStandaloneAndGroup = false)
        {
            var copy = source?.Clone() ?? new ElnDisplayConfig();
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
            ElnDisplayConfig cfg,
            Func<string, bool> isValidItemId,
            Func<ushort, bool> isValidMachineId)
        {
            if (cfg == null) { return 0; }
            int removed = 0;
            for (int i = cfg.Widgets.Count - 1; i >= 0; i--)
            {
                var w = cfg.Widgets[i];
                bool invalid = false;
                if (w.Type == ElnDisplayWidgetType.ItemStock ||
                    w.Type == ElnDisplayWidgetType.StockChart ||
                    (w.Type == ElnDisplayWidgetType.ProgressBar && w.ProgressMode == ElnProgressMode.ItemTarget))
                {
                    if (!string.IsNullOrWhiteSpace(w.TargetItemId) && !isValidItemId(w.TargetItemId))
                    {
                        invalid = true;
                    }
                }
                else if (w.Type == ElnDisplayWidgetType.MachineStatus && w.TargetMachineId != 0)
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

        public static ElnDisplayWidgetConfig? FindWidgetAtCell(ElnDisplayConfig cfg, int col, int row)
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

    public sealed class ElnDisplayUndoStack
    {
        private readonly List<string> _undoStack = new();
        private readonly List<string> _redoStack = new();
        private readonly int _maxDepth;

        public ElnDisplayUndoStack(int maxDepth = 20)
        {
            _maxDepth = Math.Max(2, maxDepth);
        }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        public void PushSnapshot(ElnDisplayConfig currentBeforeEdit)
        {
            string json = ElnDisplayConfigCodec.Serialize(currentBeforeEdit);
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

        public ElnDisplayConfig? Undo(ElnDisplayConfig current)
        {
            if (_undoStack.Count == 0) { return null; }
            string prev = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _redoStack.Add(ElnDisplayConfigCodec.Serialize(current));
            return ElnDisplayConfigCodec.Deserialize(prev);
        }

        public ElnDisplayConfig? Redo(ElnDisplayConfig current)
        {
            if (_redoStack.Count == 0) { return null; }
            string next = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            _undoStack.Add(ElnDisplayConfigCodec.Serialize(current));
            return ElnDisplayConfigCodec.Deserialize(next);
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }

    public sealed class ElnVanillaDisplayBinding
    {
        public ushort DisplayItemId { get; set; }
        public string TargetItemId { get; set; } = string.Empty;
        public ElnVanillaDisplayFormat Format { get; set; } = ElnVanillaDisplayFormat.NameAndCount;
        public bool OnlyCountUsable { get; set; } = true;
        public int LowThreshold { get; set; } = 4;
        public string CustomLabel { get; set; } = string.Empty;

        public ElnVanillaDisplayBinding Clone()
        {
            return new ElnVanillaDisplayBinding
            {
                DisplayItemId = DisplayItemId,
                TargetItemId = TargetItemId ?? string.Empty,
                Format = Format,
                OnlyCountUsable = OnlyCountUsable,
                LowThreshold = Math.Clamp(LowThreshold, 0, 999999),
                CustomLabel = CustomLabel ?? string.Empty
            };
        }
    }

    public static class ElnVanillaDisplayCodec
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        public static string SerializeBinding(ElnVanillaDisplayBinding binding)
        {
            return JsonSerializer.Serialize(Normalize(binding), JsonOptions);
        }

        public static ElnVanillaDisplayBinding DeserializeBinding(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new ElnVanillaDisplayBinding();
            }
            try
            {
                var parsed = JsonSerializer.Deserialize<ElnVanillaDisplayBinding>(json, JsonOptions);
                return Normalize(parsed);
            }
            catch
            {
                return new ElnVanillaDisplayBinding();
            }
        }

        public static string SerializeList(IReadOnlyCollection<ElnVanillaDisplayBinding>? bindings)
        {
            if (bindings == null || bindings.Count == 0) { return string.Empty; }
            var list = new List<ElnVanillaDisplayBinding>(bindings.Count);
            foreach (var b in bindings)
            {
                if (b != null && b.DisplayItemId != 0 && !string.IsNullOrWhiteSpace(b.TargetItemId))
                {
                    list.Add(Normalize(b));
                }
            }
            return list.Count == 0 ? string.Empty : JsonSerializer.Serialize(list, JsonOptions);
        }

        public static List<ElnVanillaDisplayBinding> DeserializeList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) { return new List<ElnVanillaDisplayBinding>(); }
            try
            {
                var parsed = JsonSerializer.Deserialize<List<ElnVanillaDisplayBinding>>(json, JsonOptions);
                if (parsed == null) { return new List<ElnVanillaDisplayBinding>(); }
                var outList = new List<ElnVanillaDisplayBinding>(parsed.Count);
                for (int i = 0; i < parsed.Count; i++)
                {
                    var b = Normalize(parsed[i]);
                    if (b.DisplayItemId != 0 && !string.IsNullOrWhiteSpace(b.TargetItemId))
                    {
                        outList.Add(b);
                    }
                }
                return outList;
            }
            catch
            {
                return new List<ElnVanillaDisplayBinding>();
            }
        }

        public static ElnVanillaDisplayBinding Normalize(ElnVanillaDisplayBinding? b)
        {
            if (b == null) { return new ElnVanillaDisplayBinding(); }
            var label = (b.CustomLabel ?? string.Empty).Trim();
            if (label.Length > 24) { label = label[..24]; }
            return new ElnVanillaDisplayBinding
            {
                DisplayItemId = b.DisplayItemId,
                TargetItemId = (b.TargetItemId ?? string.Empty).Trim(),
                Format = Enum.IsDefined(typeof(ElnVanillaDisplayFormat), b.Format) ? b.Format : ElnVanillaDisplayFormat.NameAndCount,
                OnlyCountUsable = b.OnlyCountUsable,
                LowThreshold = Math.Clamp(b.LowThreshold, 0, 999999),
                CustomLabel = label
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
            ElnVanillaDisplayBinding binding,
            string resolvedItemName,
            int count,
            bool gridOnline,
            bool isCompactNumberDisplay = false)
        {
            if (!gridOnline)
            {
                return isCompactNumberDisplay ? "--" : "ELN OFF";
            }

            string label = !string.IsNullOrWhiteSpace(binding.CustomLabel)
                ? binding.CustomLabel.Trim()
                : (!string.IsNullOrWhiteSpace(resolvedItemName) ? resolvedItemName : binding.TargetItemId);

            int safeCount = Math.Max(0, count);
            if (isCompactNumberDisplay)
            {
                return binding.Format == ElnVanillaDisplayFormat.CompactAlert && safeCount <= binding.LowThreshold
                    ? $"!{safeCount}"
                    : safeCount.ToString();
            }

            return binding.Format switch
            {
                ElnVanillaDisplayFormat.CountOnly => safeCount.ToString(),
                ElnVanillaDisplayFormat.CompactAlert => safeCount <= binding.LowThreshold
                    ? $"[! {safeCount}] {label}"
                    : $"{label}: {safeCount}",
                _ => $"{label}: {safeCount}"
            };
        }
    }

    public sealed class ElnDisplayDirectoryEntry
    {
        public ushort EntityId { get; set; }
        public bool IsVanillaDisplay { get; set; }
        public string Label { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string PayloadJson { get; set; } = string.Empty;
    }

    public sealed class ElnDisplayFaultEntry
    {
        public ushort EntityId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string RoomName { get; set; } = string.Empty;
        public string ReasonKey { get; set; } = string.Empty;
        public float ConditionPct { get; set; }
        public bool IsCritical { get; set; }
    }

    public sealed class ElnDisplayMachineSummary
    {
        public ushort EntityId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string StatusKey { get; set; } = string.Empty;
        public float Progress { get; set; }
        public string Detail { get; set; } = string.Empty;
        public bool IsHealthy { get; set; }
    }

    public sealed class ElnDisplayItemTelemetry
    {
        public string ItemId { get; set; } = string.Empty;
        public int UsableCount { get; set; }
        public int TotalCount { get; set; }
        public float ThroughputPerMin { get; set; }
        public List<int> History { get; set; } = new();
    }

    public sealed class ElnDisplayTelemetrySnapshot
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
        public List<ElnDisplayItemTelemetry> Items { get; set; } = new();
        public List<ElnDisplayMachineSummary> Machines { get; set; } = new();
        public List<ElnDisplayFaultEntry> Faults { get; set; } = new();
    }
}
