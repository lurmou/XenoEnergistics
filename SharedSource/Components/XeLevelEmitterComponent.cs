using System;
using XenoEnergistics;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Compact wall-mounted XE Level Emitter that evaluates live grid item counts once per second
    /// and emits Barotrauma circuit signals (1/0 threshold alarm or exact item count) via signal_out.
    /// </summary>
    public partial class XeLevelEmitterComponent : ItemComponent
    {
        private const float EvaluateIntervalSeconds = 1.0f;

        private float _evalAccum;
        private ushort _lastEvalGridId;
        private int _lastEvalInventoryVersion = -1;
        private string _lastEvalTargetRaw = string.Empty;
        private int _lastEvalThreshold = -1;
        private XeEmitterOutputMode _lastEvalMode;
        private bool _lastEvalOnlyUsable;

        [Serialize("", IsPropertySaveable.Yes, description: "Target item identifier to monitor across this XE grid."), Editable]
        public string TargetItemId { get; set; } = string.Empty;

        [Serialize(4, IsPropertySaveable.Yes, description: "Stock threshold compared against the current item count."), Editable(0, 9999)]
        public int Threshold { get; set; } = 4;

        [Serialize(XeEmitterOutputMode.BelowThreshold, IsPropertySaveable.Yes, description: "Signal output mode: BelowThreshold (1/0), AboveOrEqual (1/0), or ExactCount."), Editable]
        public XeEmitterOutputMode OutputMode { get; set; } = XeEmitterOutputMode.BelowThreshold;

        [Serialize(true, IsPropertySaveable.Yes, description: "When enabled, only usable items (>0% condition for depletable items) are counted."), Editable]
        public bool OnlyCountUsable { get; set; } = true;

        public int LastObservedCount { get; private set; }
        public string LastEmittedSignal { get; private set; } = "0";

        public XeLevelEmitterComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            IsActive = true;
            OnClientInit();
        }

        partial void OnClientInit();
        partial void OnClientRemoved();

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            IsActive = true;
            if (Authority.IsServerAuthority && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            if (Authority.IsServerAuthority && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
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

        public static string EvaluateSignal(int count, int threshold, XeEmitterOutputMode mode)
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

        public XeLevelEmitterConfig GetConfig()
        {
            return new XeLevelEmitterConfig
            {
                TargetItemId = TargetItemId ?? string.Empty,
                Threshold = Math.Clamp(Threshold, 0, 9999),
                OutputMode = OutputMode,
                OnlyCountUsable = OnlyCountUsable
            };
        }

        public void ApplyConfig(XeLevelEmitterConfig config)
        {
            if (config == null) { throw new ArgumentNullException(nameof(config)); }
            TargetItemId = (config.TargetItemId ?? string.Empty).Trim();
            Threshold = Math.Clamp(config.Threshold, 0, 9999);
            OutputMode = config.OutputMode;
            OnlyCountUsable = config.OnlyCountUsable;
            _lastEvalInventoryVersion = -1;
            _evalAccum = EvaluateIntervalSeconds;
        }

        public override void Update(float deltaTime, Camera cam)
        {
            base.Update(deltaTime, cam);
            if (!Authority.IsServerAuthority || item == null || item.Removed)
            {
                return;
            }

            _evalAccum += Math.Max(0f, deltaTime);
            if (_evalAccum < EvaluateIntervalSeconds)
            {
                return;
            }
            _evalAccum = 0f;

            var net = XeServices.Network;
            var storage = XeServices.Storage;
            var grid = net?.GetGridForEntity(item.ID);

            string targetRaw = TargetItemId?.Trim() ?? string.Empty;
            if (grid != null && grid.IsOnline && net!.IsNodeOnline(item.ID) && storage != null && targetRaw.Length > 0)
            {
                int curVersion = storage.GetGridInventoryVersion(grid.GridId);
                if (curVersion > 0 &&
                    grid.GridId == _lastEvalGridId &&
                    curVersion == _lastEvalInventoryVersion &&
                    string.Equals(targetRaw, _lastEvalTargetRaw, StringComparison.Ordinal) &&
                    Threshold == _lastEvalThreshold &&
                    OutputMode == _lastEvalMode &&
                    OnlyCountUsable == _lastEvalOnlyUsable)
                {
                    item.SendSignal(LastEmittedSignal, "signal_out");
                    return;
                }

                var targetId = new Identifier(targetRaw);
                var counts = OnlyCountUsable
                    ? storage.GetUsableItemCountsByIdentifier(grid.GridId)
                    : storage.GetTotalItemCountsByIdentifier(grid.GridId);
                counts.TryGetValue(targetId, out int count);
                string signal = EvaluateSignal(count, Threshold, OutputMode);

                _lastEvalGridId = grid.GridId;
                _lastEvalInventoryVersion = curVersion;
                _lastEvalTargetRaw = targetRaw;
                _lastEvalThreshold = Threshold;
                _lastEvalMode = OutputMode;
                _lastEvalOnlyUsable = OnlyCountUsable;

                LastObservedCount = count;
                LastEmittedSignal = signal;
                item.SendSignal(signal, "signal_out");
                return;
            }

            _lastEvalGridId = 0;
            _lastEvalInventoryVersion = -1;
            LastObservedCount = 0;
            LastEmittedSignal = "0";
            item.SendSignal("0", "signal_out");
        }
    }
}
