using System;
using Barotrauma;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Network;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Modular wall-mounted XE display panel.
    /// Adjacent panels on the same submarine & merge group combine automatically into seamless rectangular screens.
    /// </summary>
    public partial class XeDisplayPanelComponent : ItemComponent
    {
        private const float SignalRefreshIntervalSeconds = 1.0f;

        private XeDisplayConfig _cachedConfig = new();
        private string _lastParsedJson = string.Empty;
        private float _signalRefreshAccum;
        private Holdable? _hookedHoldable;
        private bool _holdableChecked;

        public bool IsMountedFast
        {
            get
            {
                if (item == null || item.Removed || item.ParentInventory != null)
                {
                    return false;
                }
                if (!_holdableChecked)
                {
                    HookHoldableAttachmentEvents();
                }
                return _hookedHoldable is not { Attachable: true, Attached: false };
            }
        }

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized layout & widget configuration for this XE display panel.", alwaysUseInstanceValues: true)]
        public string DisplayConfigJson { get; set; } = string.Empty;

        [Serialize(false, IsPropertySaveable.Yes, description: "Keep this display panel standalone without merging into adjacent screens.", alwaysUseInstanceValues: true), Editable]
        public bool Standalone { get; set; }

        [Serialize(0, IsPropertySaveable.Yes, description: "Merge group ID (0-3); panels only merge with matching group IDs.", alwaysUseInstanceValues: true), Editable(0, 3)]
        public int MergeGroup { get; set; }

        [Serialize("", IsPropertySaveable.Yes, description: "Custom screen title.", alwaysUseInstanceValues: true), Editable]
        public string DisplayName { get; set; } = string.Empty;

        public XeDisplayConfig CachedConfig
        {
            get
            {
                EnsureConfigParsed();
                return _cachedConfig;
            }
        }

        public bool Switch1State { get; private set; }
        public bool Switch2State { get; private set; }
        public int ConfigRevision { get; private set; }

        public XeDisplayPanelComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            IsActive = true;
            EnsureConfigParsed();
            OnClientInit();
        }

        partial void OnClientInit();
        partial void OnClientSelected();
        partial void OnClientRemoved();

        public override void Load(ContentXElement componentElement, bool usePrefabValues, IdRemap idRemap, bool isItemSwap)
        {
            base.Load(componentElement, usePrefabValues, idRemap, isItemSwap);
            if (!isItemSwap && idRemap != null && !ReferenceEquals(idRemap, IdRemap.DiscardId) && !string.IsNullOrWhiteSpace(DisplayConfigJson))
            {
                EnsureConfigParsed();
                if (!_preserveCorruptRawConfig)
                {
                    bool changed = false;
                    for (int i = 0; i < _cachedConfig.Widgets.Count; i++)
                    {
                        var w = _cachedConfig.Widgets[i];
                        if (w.TargetMachineId == 0) { continue; }
                        ushort mapped = idRemap.GetOffsetId(w.TargetMachineId);
                        if (mapped != w.TargetMachineId)
                        {
                            // Clear unmapped IDs (mapped == 0) so recycled ushort IDs never collide with unrelated machines
                            w.TargetMachineId = mapped;
                            changed = true;
                        }
                    }
                    if (changed)
                    {
                        DisplayConfigJson = XeDisplayConfigCodec.Serialize(_cachedConfig);
                        _lastParsedJson = DisplayConfigJson;
                        ConfigRevision++;
                    }
                }
            }
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XeNodeRegistry.Register(item);
            EnsureConfigParsed();
            SyncSwitchStatesFromConfig();
            HookHoldableAttachmentEvents();
            IsActive = true;
            if (item?.GetComponent<Powered>() is { } dispPower) { dispPower.IsActive = true; }
            XeDisplayClusterManager.MarkDirty();
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XeNodeRegistry.Register(item);
            EnsureConfigParsed();
            SyncSwitchStatesFromConfig();
            HookHoldableAttachmentEvents();
            if (item?.GetComponent<Powered>() is { } dispPower) { dispPower.IsActive = true; }
            XeDisplayClusterManager.MarkDirty();
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        protected override void RemoveComponentSpecific()
        {
            UnhookHoldableAttachmentEvents();
            if (item != null)
            {
                XeNodeRegistry.Unregister(item.ID);
            }
            OnClientRemoved();
            XeDisplayClusterManager.MarkDirty();
            if (Authority.IsServerAuthority && item != null)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            base.RemoveComponentSpecific();
        }

        public XeDisplayConfig GetConfigSnapshot()
        {
            EnsureConfigParsed();
            var copy = _cachedConfig.Clone();
            copy.Standalone = Standalone;
            copy.MergeGroup = Math.Clamp(MergeGroup, 0, 3);
            if (!string.IsNullOrWhiteSpace(DisplayName))
            {
                copy.DisplayName = DisplayName.Trim();
            }
            return copy;
        }

        public void ApplyConfig(XeDisplayConfig config)
        {
            if (config == null) { throw new ArgumentNullException(nameof(config)); }

            var normalized = XeDisplayConfigCodec.Normalize(config);
            bool clusterChanged = Standalone != normalized.Standalone || MergeGroup != normalized.MergeGroup;

            Standalone = normalized.Standalone;
            MergeGroup = normalized.MergeGroup;
            DisplayName = normalized.DisplayName;
            _cachedConfig = normalized;
            _preserveCorruptRawConfig = false;
            _lastParsedJson = XeDisplayConfigCodec.Serialize(normalized);
            DisplayConfigJson = _lastParsedJson;
            ConfigRevision++;

            SyncSwitchStatesFromConfig();
            EmitPanelSignals();

            if (clusterChanged)
            {
                XeDisplayClusterManager.MarkDirty();
            }
        }

        public override bool Select(Character character)
        {
            if (!IsMountedFast)
            {
                return false;
            }
            if (character != null && _hookedHoldable is { Attachable: true, Attached: true } && _hookedHoldable.HasRequiredItems(character, addMessage: false))
            {
                return false;
            }
            bool selected = base.Select(character);
            if (selected)
            {
                OnClientSelected();
            }
            return selected;
        }

        public bool ToggleSwitch(int channel, bool? explicitState = null)
        {
            EnsureConfigParsed();
            int safeCh = channel == 2 ? 2 : 1;
            bool next = explicitState ?? (safeCh == 2 ? !Switch2State : !Switch1State);

            if (safeCh == 2) { Switch2State = next; }
            else { Switch1State = next; }

            bool touched = false;
            for (int i = 0; i < _cachedConfig.Widgets.Count; i++)
            {
                var w = _cachedConfig.Widgets[i];
                if (w.Type == XeDisplayWidgetType.RemoteSwitch && (w.SwitchChannel == 2 ? 2 : 1) == safeCh)
                {
                    w.SwitchState = next;
                    touched = true;
                }
            }

            if (touched)
            {
                _lastParsedJson = XeDisplayConfigCodec.Serialize(_cachedConfig);
                DisplayConfigJson = _lastParsedJson;
            }
            ConfigRevision++;

            EmitPanelSignals();
            return next;
        }

        public override void Update(float deltaTime, Camera cam)
        {
            base.Update(deltaTime, cam);
            if (!Authority.IsServerAuthority || !IsMountedFast)
            {
                return;
            }
            if (!XeRuntime.IsActiveGameplayContext())
            {
                return;
            }

            _signalRefreshAccum += Math.Max(0f, deltaTime);
            if (_signalRefreshAccum < SignalRefreshIntervalSeconds)
            {
                return;
            }
            _signalRefreshAccum = 0f;

            if (XeDisplayClusterManager.IsMasterPanel(item!.ID))
            {
                EmitPanelSignals();
            }
        }

        private void HookHoldableAttachmentEvents()
        {
            _holdableChecked = true;
            var holdable = item?.GetComponent<Holdable>();
            if (ReferenceEquals(_hookedHoldable, holdable))
            {
                return;
            }
            UnhookHoldableAttachmentEvents();
            _holdableChecked = true;
            if (holdable != null)
            {
                holdable.OnAttached += HandleHoldableAttachmentChanged;
                holdable.OnDeattached += HandleHoldableAttachmentChanged;
                _hookedHoldable = holdable;
            }
        }

        private void UnhookHoldableAttachmentEvents()
        {
            _holdableChecked = false;
            if (_hookedHoldable != null)
            {
                _hookedHoldable.OnAttached -= HandleHoldableAttachmentChanged;
                _hookedHoldable.OnDeattached -= HandleHoldableAttachmentChanged;
                _hookedHoldable = null;
            }
        }

        private void HandleHoldableAttachmentChanged()
        {
            XeDisplayClusterManager.MarkDirty();
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        private bool _preserveCorruptRawConfig;

        private void EnsureConfigParsed()
        {
            string raw = DisplayConfigJson ?? string.Empty;
            if (string.Equals(raw, _lastParsedJson, StringComparison.Ordinal))
            {
                return;
            }

            if (!XeDisplayConfigCodec.TryDeserialize(raw, out var parsed))
            {
                _preserveCorruptRawConfig = true;
                _cachedConfig = new XeDisplayConfig();
                _lastParsedJson = raw;
                ConfigRevision++;
                return;
            }

            _preserveCorruptRawConfig = false;
            _cachedConfig = parsed;
            _lastParsedJson = raw;
            if (!string.IsNullOrWhiteSpace(DisplayName) && string.IsNullOrWhiteSpace(_cachedConfig.DisplayName))
            {
                _cachedConfig.DisplayName = DisplayName;
            }
            _cachedConfig.Standalone = Standalone;
            _cachedConfig.MergeGroup = Math.Clamp(MergeGroup, 0, 3);
            ConfigRevision++;
        }

        private void SyncSwitchStatesFromConfig()
        {
            bool s1 = false;
            bool s2 = false;
            for (int i = 0; i < _cachedConfig.Widgets.Count; i++)
            {
                var w = _cachedConfig.Widgets[i];
                if (w.Type != XeDisplayWidgetType.RemoteSwitch) { continue; }
                if (w.SwitchChannel == 2) { s2 = w.SwitchState; }
                else { s1 = w.SwitchState; }
            }
            Switch1State = s1;
            Switch2State = s2;
        }

        public static string EvaluateStockSignal(int count, int threshold, XeEmitterOutputMode mode)
        {
            int safeCount = Math.Max(0, count);
            int safeThreshold = Math.Max(0, threshold);
            return mode switch
            {
                XeEmitterOutputMode.BelowThreshold => safeCount < safeThreshold ? "1" : "0",
                XeEmitterOutputMode.AboveOrEqual => safeCount >= safeThreshold ? "1" : "0",
                XeEmitterOutputMode.ExactCount => safeCount.ToString(),
                _ => "0"
            };
        }

        private void EmitPanelSignals()
        {
            if (!Authority.IsServerAuthority || item == null || item.Removed) { return; }
            item.SendSignal(ResolveChannelSignal(1), "signal_out_1");
            item.SendSignal(ResolveChannelSignal(2), "signal_out_2");
        }

        private string ResolveChannelSignal(int channel)
        {
            if (item == null || item.Removed) { return "0"; }
            var cluster = XeDisplayClusterManager.GetClusterForPanel(item.ID);
            int maxCols = cluster?.LogicalCols ?? 1;
            int maxRows = cluster?.LogicalRows ?? 1;

            for (int i = 0; i < _cachedConfig.Widgets.Count; i++)
            {
                var w = _cachedConfig.Widgets[i];
                if (w == null || w.Staged || w.SignalOutputChannel != channel) { continue; }
                if (w.Col < 0 || w.Row < 0 || w.Col >= maxCols || w.Row >= maxRows) { continue; }
                bool isStockCapable = w.Type == XeDisplayWidgetType.ItemStock ||
                                      (w.Type == XeDisplayWidgetType.ProgressBar && w.ProgressMode == XeProgressMode.ItemTarget);
                if (!isStockCapable || string.IsNullOrWhiteSpace(w.TargetItemId)) { continue; }

                var net = XeServices.Network;
                var storage = XeServices.Storage;
                var grid = XenoEnergistics.Display.XeDisplayTelemetryService.ResolveGridForPanel(item);
                if (grid != null && grid.IsOnline && storage != null)
                {
                    var counts = w.OnlyCountUsable
                        ? storage.GetUsableItemCountsByIdentifier(grid.GridId)
                        : storage.GetTotalItemCountsByIdentifier(grid.GridId);
                    counts.TryGetValue(new Identifier(w.TargetItemId.Trim()), out int count);
                    int threshold = w.Type == XeDisplayWidgetType.ProgressBar ? w.TargetCount : w.Threshold;
                    return EvaluateStockSignal(count, threshold, w.SignalOutputMode);
                }
                return "0";
            }

            bool sw = channel == 2 ? Switch2State : Switch1State;
            return sw ? "1" : "0";
        }
    }
}
