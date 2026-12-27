using System;
using System.Collections.Generic;
using XenoEnergistics;
using XenoEnergistics.Core;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Compact wall-mounted XE Auto-Assembler. Cannot be operated manually by crew;
    /// accepts craft dispatches exclusively through XE automation networks (0 XP, fixed Q0 quality).
    /// </summary>
    public sealed class XeAutoAssemblerComponent : Powered
    {
        private string _supportedFabricators = "fabricator";
        private Identifier[]? _parsedFabricators;

        [Serialize("fabricator", IsPropertySaveable.No, description: "Comma-separated suitable fabricator identifiers supported by this auto-assembler.")]
        public string SupportedFabricators
        {
            get => _supportedFabricators;
            set
            {
                string normalized = value?.Trim() ?? string.Empty;
                if (!string.Equals(_supportedFabricators, normalized, StringComparison.Ordinal))
                {
                    _supportedFabricators = normalized;
                    _parsedFabricators = null;
                }
            }
        }

        [Serialize(false, IsPropertySaveable.No, description: "Whether this compact unit performs automated deconstruction instead of fabrication.")]
        public bool SupportsDeconstruct { get; set; }

        [Serialize(1.0f, IsPropertySaveable.No, description: "Fabrication speed multiplier for XE automated crafting.")]
        public float SpeedMultiplier { get; set; } = 1.0f;

        private ItemContainer? _workChamber;
        public ItemContainer? WorkChamber => _workChamber ??= item?.GetComponent<ItemContainer>();
        public int ActiveJobId { get; private set; }
        public Identifier ActiveTargetId { get; private set; } = Identifier.Empty;
        public float ProgressTimer { get; private set; }
        public float RequiredTime { get; private set; }

        public bool IsCrafting => ActiveJobId != 0 && IsActive;
        public float Progress => RequiredTime > 0f ? Math.Clamp(ProgressTimer / RequiredTime, 0f, 1f) : 0f;
        public bool IsReadyToComplete => IsCrafting && ProgressTimer >= RequiredTime;
        public override bool DisallowSellingItemsFromContainer => true;

        public XeAutoAssemblerComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            _workChamber = item.GetComponent<ItemContainer>();
            IsActive = false;
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            item.AddTag(Tags.DontSellItems);
            item.AddTag(Tags.DontTakeItems);
            XenoEnergistics.Network.XeNodeRegistry.Register(item);
            _workChamber = item.GetComponent<ItemContainer>();
            IsActive = false;
            currPowerConsumption = 0f;
            if (WorkChamber?.Inventory != null)
            {
                WorkChamber.Inventory.Locked = false;
            }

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
            // AE2 PatternProviderLogic.addDrops equivalent: if an auto-assembler is dismantled or destroyed
            // mid-round while holding materials/outputs in its hidden WorkChamber, eject them cleanly onto the
            // floor so nothing is ever lost. Skip during round teardown / EndRound.
            if (Authority.IsServerAuthority &&
                item != null &&
                !XeRuntime.IsItemRemovalBlocked() &&
                WorkChamber?.Inventory is { } chamberInv &&
                !chamberInv.IsEmpty())
            {
                chamberInv.Locked = false;
                var stranded = new List<Item>();
                foreach (var it in chamberInv.AllItemsMod)
                {
                    if (it != null && !it.Removed && !it.IsInRemoveQueue)
                    {
                        stranded.Add(it);
                    }
                }
                for (int i = 0; i < stranded.Count; i++)
                {
                    stranded[i].Drop(dropper: null, createNetworkEvent: Authority.IsMultiplayerServer, setTransform: true);
                    stranded[i].SetTransform(item.SimPosition, 0f, findNewHull: true, setPrevTransform: true, forceSubmarine: item.Submarine);
                }
            }
            EndJob();
            if (Authority.IsServerAuthority && item != null)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            base.RemoveComponentSpecific();
        }

        public override float GetCurrentPowerConsumption(Connection? connection = null)
        {
            if (connection != powerIn || !IsActive || (powerIn?.Wires?.Count ?? 0) == 0)
            {
                return 0f;
            }

            currPowerConsumption = PowerConsumption;
            item.GetComponent<Repairable>()?.AdjustPowerConsumption(ref currPowerConsumption);
            return currPowerConsumption;
        }

        public IReadOnlyList<Identifier> GetSupportedFabricatorIdentifiers()
        {
            if (_parsedFabricators != null)
            {
                return _parsedFabricators;
            }

            if (SupportsDeconstruct && string.IsNullOrWhiteSpace(_supportedFabricators))
            {
                _parsedFabricators = Array.Empty<Identifier>();
                return _parsedFabricators;
            }

            var tokens = _supportedFabricators.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
            {
                _parsedFabricators = SupportsDeconstruct ? Array.Empty<Identifier>() : new[] { new Identifier("fabricator") };
            }
            else
            {
                var list = new List<Identifier>(tokens.Length);
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(tokens[i]))
                    {
                        list.Add(new Identifier(tokens[i].Trim()));
                    }
                }
                _parsedFabricators = list.Count > 0
                    ? list.ToArray()
                    : (SupportsDeconstruct ? Array.Empty<Identifier>() : new[] { new Identifier("fabricator") });
            }

            return _parsedFabricators;
        }

        public bool SupportsFabricatorIdentifier(Identifier fabId)
        {
            if (fabId.IsEmpty) { return false; }
            var supported = GetSupportedFabricatorIdentifiers();
            for (int i = 0; i < supported.Count; i++)
            {
                if (supported[i] == fabId)
                {
                    return true;
                }
            }
            return false;
        }

        public void BeginJob(int jobId, Identifier targetId, float requiredTime)
        {
            ActiveJobId = jobId;
            ActiveTargetId = targetId;
            ProgressTimer = 0f;
            RequiredTime = Math.Max(0.5f, requiredTime);
            IsActive = true;
            if (WorkChamber?.Inventory != null)
            {
                WorkChamber.Inventory.Locked = true;
            }
        }

        public bool HasEffectivePower => HasPower || (item != null && (XeServices.Network?.HasWirelessPower(item.ID) ?? false));

        public bool AdvanceWork(float deltaTime, bool debugMode)
        {
            if (!IsCrafting)
            {
                return false;
            }

            bool hasDirect = HasPower;
            bool hasWireless = !hasDirect && item != null && (XeServices.Network?.HasWirelessPower(item.ID) ?? false);
            if (!debugMode && !hasDirect && !hasWireless)
            {
                return false;
            }

            var repairable = item?.GetComponent<Repairable>();
            if (repairable != null)
            {
                repairable.LastActiveTime = (float)Timing.TotalTime + 10f;
            }

            float effectiveVoltage = hasDirect
                ? Voltage
                : (item != null ? (XeServices.Network?.GetWirelessPowerVoltage(item.ID) ?? 1f) : 1f);
            if (!debugMode && PowerConsumption > 0f && effectiveVoltage <= 0.001f)
            {
                return false;
            }
            float voltageScale = debugMode ? 1f : Math.Min(PowerConsumption <= 0f ? 1f : effectiveVoltage, 2f);
            ProgressTimer += deltaTime * Math.Max(0.1f, voltageScale);
            return true;
        }

        public void SetClientActive(bool active)
        {
            IsActive = active;
            if (!active)
            {
                currPowerConsumption = 0f;
            }
        }

        public void EndJob()
        {
            ActiveJobId = 0;
            ActiveTargetId = Identifier.Empty;
            ProgressTimer = 0f;
            RequiredTime = 0f;
            IsActive = false;
            currPowerConsumption = 0f;
            if (WorkChamber?.Inventory != null)
            {
                WorkChamber.Inventory.Locked = false;
            }
        }
    }
}
