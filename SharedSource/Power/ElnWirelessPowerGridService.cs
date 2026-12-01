using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Core;
using ELN.Network;
using HarmonyLib;

namespace ELN.Power
{
    public enum ElnPowerPriorityTier : byte
    {
        Critical = 0,
        Standard = 1,
        Low = 2
    }

    public enum ElnPowerGridProfile : byte
    {
        Normal = 0,
        SilentRunning = 1,
        Combat = 2,
        EmergencyBattery = 3
    }

    public enum ElnWirelessPowerAction : byte
    {
        ToggleDevice = 0,
        EnrollRoom = 1,
        EnrollSubmarine = 2,
        UnenrollAll = 3,
        CycleTier = 4,
        UnenrollDevice = 5,
        SetProfile = 6
    }

    public sealed class ElnWirelessPowerEntry
    {
        public ushort EntityId { get; set; }
        public ElnPowerPriorityTier Tier { get; set; }
    }

    public readonly struct ElnSubPowerGridSnapshot
    {
        public int SubmarineId { get; init; }
        public int EnrolledCount { get; init; }
        public int UnwiredEnrolledCount { get; init; }
        public float TotalDemandWatts { get; init; }
        public float Tier0DemandWatts { get; init; }
        public float Tier1DemandWatts { get; init; }
        public float Tier2DemandWatts { get; init; }
        public float Tier0Voltage { get; init; }
        public float Tier1Voltage { get; init; }
        public float Tier2Voltage { get; init; }
        public bool IsShedding { get; init; }
        public ElnPowerGridProfile ActiveProfile { get; init; }
        public float Ema5sDemandWatts { get; init; }
        public float Ema30sDemandWatts { get; init; }
    }

    /// <summary>
    /// Stage D1: Zero-override ELN Wireless Ship Power Distribution & Priority Load-Shedding.
    /// Allows players to enroll vanilla ship Powered consumers (engines, pumps, fabricators, lights, supercapacitors)
    /// into ELN wireless distribution via ElnLinker / Network Manager, shedding Low -> Standard -> Critical on deficit
    /// and persisting enrollments per submarine controller across rounds/saves.
    /// </summary>
    public static class ElnWirelessPowerGridService
    {
        private static readonly Identifier DontTakeTag = new("donttakeitems");
        private static readonly Identifier HiddenTag = new("hidden");
        private static readonly Identifier OxygenGeneratorComp = new("OxygenGenerator");
        private static readonly Identifier SonarComp = new("Sonar");
        private static readonly Identifier MiniMapComp = new("MiniMap");
        private static readonly Identifier CustomInterfaceComp = new("CustomInterface");
        private static readonly Identifier MedicalFabricatorComp = new("MedicalFabricator");
        private static readonly Identifier ResearchStationComp = new("ResearchStation");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        private sealed class CachedConsumer
        {
            public ushort EntityId;
            public Item Item = null!;
            public int SubmarineId;
            public ElnPowerPriorityTier BaseTier;
            public bool IsCombatPriority;
            public bool IsCoupledHubBattery;
            public Powered[] PoweredComps = Array.Empty<Powered>();
            public Connection?[] PowerInConns = Array.Empty<Connection?>();
        }

        private sealed class SubDemandAcc
        {
            public int Enrolled;
            public int Unwired;
            public float T0;
            public float T1;
            public float T2;

            public void Reset()
            {
                Enrolled = 0;
                Unwired = 0;
                T0 = 0f;
                T1 = 0f;
                T2 = 0f;
            }
        }

        private const float CachePeriodicRefreshSeconds = 1.5f;

        private static AccessTools.FieldRef<Powered, Connection>? _powerInRef;
        private static bool _powerInRefResolved;

        private static readonly Dictionary<ushort, ElnPowerPriorityTier> EnrolledDevices = new();
        private static readonly Dictionary<int, ElnPowerGridProfile> ProfilesBySub = new();
        private static readonly Dictionary<int, ElnSubPowerGridSnapshot> SnapshotsBySub = new();
        private static readonly Dictionary<int, (float Ema5s, float Ema30s, bool Seeded)> EmaBySub = new();
        private static readonly Dictionary<int, (float V0, float V1, float V2, bool Shed, byte Profile, float Ema5s, float SyncAccum)> LastSyncedBySub = new();
        private static readonly List<CachedConsumer> CachedConsumers = new();
        private static readonly Dictionary<int, SubDemandAcc> DemandBySubBuffer = new();
        private static readonly List<int> ActiveSubIdsBuffer = new();
        private static readonly List<ushort> PruneBuffer = new();
        private static readonly List<ElnPowerHubComponent> SubHubsBuffer = new();
        private static readonly List<Powered> TempPoweredList = new();
        private static readonly List<Connection?> TempConnList = new();
        private static bool _cacheDirty = true;
        private static float _cacheRefreshAccum;

        public static event Action<int>? OnPowerGridStateSynced;

        public static float UpdateEma(float current, float sample, float deltaTimeSeconds, float tauSeconds, bool seeded)
        {
            if (!seeded || tauSeconds <= 0.01f)
            {
                return sample;
            }
            float dt = Math.Max(0f, deltaTimeSeconds);
            if (dt <= 0f) { return current; }
            float alpha = 1f - MathF.Exp(-dt / tauSeconds);
            return current + (sample - current) * Math.Clamp(alpha, 0f, 1f);
        }

        public static ElnPowerPriorityTier ResolveEffectiveTier(
            ElnPowerPriorityTier baseTier,
            bool isCombatPriority,
            ElnPowerGridProfile profile)
        {
            if (profile == ElnPowerGridProfile.Combat && isCombatPriority)
            {
                return ElnPowerPriorityTier.Critical;
            }
            return baseTier;
        }

        public static (float V0, float V1, float V2, bool IsShedding) AllocateTierVoltages(
            float availableWatts,
            float hubBaseVoltage,
            float tier0Watts,
            float tier1Watts,
            float tier2Watts,
            ElnPowerGridProfile profile = ElnPowerGridProfile.Normal)
        {
            bool allowT1 = profile != ElnPowerGridProfile.EmergencyBattery;
            bool allowT2 = profile == ElnPowerGridProfile.Normal;

            float t0 = Math.Max(0f, tier0Watts);
            float t1 = allowT1 ? Math.Max(0f, tier1Watts) : 0f;
            float t2 = allowT2 ? Math.Max(0f, tier2Watts) : 0f;
            float allowedTotal = t0 + t1 + t2;

            if (hubBaseVoltage <= 0.01f)
            {
                return (0f, 0f, 0f, allowedTotal > 0.1f);
            }

            float regV = Math.Clamp(hubBaseVoltage, 0f, 1.05f);
            float v1Cap = allowT1 ? regV : 0f;
            float v2Cap = allowT2 ? regV : 0f;

            if (allowedTotal <= 0.1f || availableWatts >= allowedTotal - 0.5f)
            {
                return (regV, v1Cap, v2Cap, false);
            }

            float rem = Math.Max(0f, availableWatts);
            float v0 = t0 <= 0.1f ? regV : Math.Clamp(rem / t0, 0f, regV);
            rem = Math.Max(0f, rem - t0);

            float v1 = !allowT1 ? 0f : (t1 <= 0.1f ? (rem > 0.1f ? regV : 0f) : Math.Clamp(rem / t1, 0f, regV));
            rem = Math.Max(0f, rem - t1);

            float v2 = !allowT2 ? 0f : (t2 <= 0.1f ? (rem > 0.1f ? regV : 0f) : Math.Clamp(rem / t2, 0f, regV));

            return (v0, v1, v2, true);
        }

        public static string SerializeEntries(IReadOnlyList<ElnWirelessPowerEntry> entries)
        {
            return JsonSerializer.Serialize(entries, JsonOptions);
        }

        public static List<ElnWirelessPowerEntry> DeserializeEntries(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<ElnWirelessPowerEntry>();
            }
            try
            {
                return JsonSerializer.Deserialize<List<ElnWirelessPowerEntry>>(json, JsonOptions)
                    ?? new List<ElnWirelessPowerEntry>();
            }
            catch
            {
                return new List<ElnWirelessPowerEntry>();
            }
        }

        private static Connection? GetPowerIn(Powered p)
        {
            if (!_powerInRefResolved)
            {
                _powerInRefResolved = true;
                try
                {
                    _powerInRef = AccessTools.FieldRefAccess<Powered, Connection>("powerIn");
                }
                catch
                {
                    _powerInRef = null;
                }
            }
            return _powerInRef != null ? _powerInRef(p) : null;
        }

        public static bool IsEligibleConsumer(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null || item.Submarine == null)
            {
                return false;
            }
            if (item.HasTag(DontTakeTag) || item.HasTag(HiddenTag))
            {
                return false;
            }
            if (ElnNodeRegistry.IsElnNodeItem(item))
            {
                return false;
            }
            if (item.GetComponent<Reactor>() != null || item.GetComponent<PowerTransfer>() != null)
            {
                return false;
            }

            foreach (var comp in item.Components)
            {
                if (comp is Powered && comp is not Reactor && comp is not PowerTransfer)
                {
                    return true;
                }
            }
            return false;
        }

        public static ElnPowerPriorityTier ClassifyDefaultTier(Item item)
        {
            if (item.GetComponent<Engine>() != null ||
                item.GetComponent<Pump>() != null ||
                item.GetComponentByName(OxygenGeneratorComp) != null ||
                item.GetComponent<Steering>() != null ||
                item.GetComponentByName(SonarComp) != null ||
                item.GetComponentByName(MiniMapComp) != null ||
                item.GetComponent<Turret>() != null ||
                item.GetComponent<PowerContainer>() != null ||
                item.GetComponent<Door>() != null ||
                item.GetComponent<DockingPort>() != null ||
                item.GetComponentByName(CustomInterfaceComp) != null)
            {
                return ElnPowerPriorityTier.Critical;
            }

            bool hasLight = item.GetComponent<LightComponent>() != null;
            bool isIndustrial = item.GetComponent<Fabricator>() != null ||
                                item.GetComponent<Deconstructor>() != null ||
                                item.GetComponentByName(MedicalFabricatorComp) != null ||
                                item.GetComponentByName(ResearchStationComp) != null;

            if (hasLight && !isIndustrial)
            {
                return ElnPowerPriorityTier.Low;
            }

            return ElnPowerPriorityTier.Standard;
        }

        public static bool IsEnrolled(ushort entityId, out ElnPowerPriorityTier tier)
        {
            return EnrolledDevices.TryGetValue(entityId, out tier);
        }

        public static List<ElnWirelessPowerEntry> GetEnrolledForSubmarine(int submarineId)
        {
            var result = new List<ElnWirelessPowerEntry>();
            if (submarineId == 0) { return result; }
            foreach (var kv in EnrolledDevices)
            {
                if (Entity.FindEntityByID(kv.Key) is Item it && !it.Removed && it.Submarine?.ID == submarineId)
                {
                    result.Add(new ElnWirelessPowerEntry { EntityId = kv.Key, Tier = kv.Value });
                }
            }
            result.Sort(static (a, b) =>
            {
                int tierCmp = a.Tier.CompareTo(b.Tier);
                return tierCmp != 0 ? tierCmp : a.EntityId.CompareTo(b.EntityId);
            });
            return result;
        }

        public static ElnPowerGridProfile GetProfile(int submarineId)
        {
            if (submarineId == 0) { return ElnPowerGridProfile.Normal; }
            return ProfilesBySub.TryGetValue(submarineId, out var profile) ? profile : ElnPowerGridProfile.Normal;
        }

        public static ElnSubPowerGridSnapshot GetSnapshot(int submarineId)
        {
            if (submarineId == 0) { return default; }
            if (SnapshotsBySub.TryGetValue(submarineId, out var snap))
            {
                return snap;
            }
            return new ElnSubPowerGridSnapshot
            {
                SubmarineId = submarineId,
                ActiveProfile = GetProfile(submarineId)
            };
        }

        public static bool HasUnwiredSupply(Item? item)
        {
            if (item == null || item.Removed || !EnrolledDevices.ContainsKey(item.ID))
            {
                return false;
            }
            foreach (var comp in item.Components)
            {
                if (comp is Powered p && comp is not Reactor && comp is not PowerTransfer)
                {
                    var conn = GetPowerIn(p);
                    if (conn == null || conn.Grid == null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static float GetItemInstantWatts(Item? item)
        {
            if (item == null || item.Removed) { return 0f; }
            float sum = 0f;
            foreach (var comp in item.Components)
            {
                if (comp is Powered p && comp is not Reactor && comp is not PowerTransfer)
                {
                    var conn = GetPowerIn(p);
                    if (conn == null || conn.Grid == null)
                    {
                        sum += Math.Max(0f, p.CurrPowerConsumption);
                    }
                }
            }
            return sum;
        }

        private static void EnsureConsumerCacheFresh(float deltaTime)
        {
            _cacheRefreshAccum += Math.Max(0f, deltaTime);
            if (!_cacheDirty && _cacheRefreshAccum < CachePeriodicRefreshSeconds)
            {
                return;
            }

            _cacheDirty = false;
            _cacheRefreshAccum = 0f;
            CachedConsumers.Clear();
            PruneBuffer.Clear();

            foreach (var kv in EnrolledDevices)
            {
                if (Entity.FindEntityByID(kv.Key) is not Item item || item.Removed)
                {
                    PruneBuffer.Add(kv.Key);
                    continue;
                }
                if (item.ParentInventory != null || item.Submarine == null)
                {
                    continue;
                }

                TempPoweredList.Clear();
                TempConnList.Clear();
                foreach (var comp in item.Components)
                {
                    if (comp is Powered p && p is not Reactor && p is not PowerTransfer)
                    {
                        TempPoweredList.Add(p);
                        TempConnList.Add(GetPowerIn(p));
                    }
                }

                if (TempPoweredList.Count == 0)
                {
                    continue;
                }

                bool isCombat = item.GetComponent<Turret>() != null || item.GetComponent<PowerContainer>() != null;
                bool isCoupled = item.GetComponent<PowerContainer>() != null && IsCoupledToAnySubHub(item);

                CachedConsumers.Add(new CachedConsumer
                {
                    EntityId = kv.Key,
                    Item = item,
                    SubmarineId = item.Submarine.ID,
                    BaseTier = kv.Value,
                    IsCombatPriority = isCombat,
                    IsCoupledHubBattery = isCoupled,
                    PoweredComps = TempPoweredList.ToArray(),
                    PowerInConns = TempConnList.ToArray()
                });
            }

            for (int i = 0; i < PruneBuffer.Count; i++)
            {
                EnrolledDevices.Remove(PruneBuffer[i]);
            }
        }

        public static float ComputeSubmarineUnwiredDemandWatts(int submarineId, out int unwiredCount)
        {
            unwiredCount = 0;
            if (submarineId == 0 || EnrolledDevices.Count == 0) { return 0f; }

            EnsureConsumerCacheFresh(0f);
            var profile = GetProfile(submarineId);
            float totalWatts = 0f;

            for (int i = 0; i < CachedConsumers.Count; i++)
            {
                var c = CachedConsumers[i];
                if (c.SubmarineId != submarineId || c.Item.Removed || c.Item.ParentInventory != null || c.Item.ConditionPercentage <= 0.01f)
                {
                    continue;
                }

                var effTier = ResolveEffectiveTier(c.BaseTier, c.IsCombatPriority, profile);
                if ((profile == ElnPowerGridProfile.SilentRunning && effTier == ElnPowerPriorityTier.Low) ||
                    (profile == ElnPowerGridProfile.EmergencyBattery && effTier != ElnPowerPriorityTier.Critical))
                {
                    continue;
                }

                bool hasUnwiredComp = false;
                for (int j = 0; j < c.PoweredComps.Length; j++)
                {
                    var p = c.PoweredComps[j];
                    var conn = c.PowerInConns[j];
                    if (conn == null || conn.Grid == null)
                    {
                        hasUnwiredComp = true;
                        totalWatts += Math.Max(0f, p.CurrPowerConsumption);
                    }
                }
                if (hasUnwiredComp)
                {
                    unwiredCount++;
                }
            }
            return totalWatts;
        }

        public static void ApplyPostUpdatePower(float deltaTime)
        {
            if (EnrolledDevices.Count == 0)
            {
                return;
            }

            float dt = Math.Max(0f, deltaTime);
            EnsureConsumerCacheFresh(dt);

            if (Authority.IsServerAuthority)
            {
                EvaluateServerPowerAllocation(dt);
            }

            for (int i = 0; i < CachedConsumers.Count; i++)
            {
                var c = CachedConsumers[i];
                var item = c.Item;
                if (item.Removed || item.ParentInventory != null || item.Submarine == null || item.ConditionPercentage <= 0.01f)
                {
                    continue;
                }

                var snap = GetSnapshot(item.Submarine.ID);
                var effTier = ResolveEffectiveTier(c.BaseTier, c.IsCombatPriority, snap.ActiveProfile);
                float targetVoltage = effTier switch
                {
                    ElnPowerPriorityTier.Critical => snap.Tier0Voltage,
                    ElnPowerPriorityTier.Standard => snap.Tier1Voltage,
                    _ => snap.Tier2Voltage
                };

                for (int j = 0; j < c.PoweredComps.Length; j++)
                {
                    var p = c.PoweredComps[j];
                    if (c.IsCoupledHubBattery && p is PowerContainer) { continue; }

                    var conn = c.PowerInConns[j];
                    if (conn != null && conn.Grid != null)
                    {
                        continue; // Physical wire stays authoritative if still connected
                    }

                    p.Voltage = targetVoltage;
                    if (conn != null)
                    {
                        p.GridResolved(conn);
                    }
                }
            }
        }

        private static bool IsCoupledToAnySubHub(Item powerContainerItem)
        {
            int subId = powerContainerItem.Submarine?.ID ?? 0;
            if (subId == 0) { return false; }
            var hubs = ElnNodeRegistry.GetPowerHubs();
            for (int i = 0; i < hubs.Count; i++)
            {
                var h = hubs[i];
                if (h == null || h.Removed || h.Submarine?.ID != subId) { continue; }
                var hc = h.GetComponent<ElnPowerHubComponent>();
                if (hc != null && hc.CoupledContainerId == powerContainerItem.ID)
                {
                    return true;
                }
            }
            return false;
        }

        private static void EvaluateServerPowerAllocation(float deltaTime)
        {
            ActiveSubIdsBuffer.Clear();
            foreach (var acc in DemandBySubBuffer.Values)
            {
                acc.Reset();
            }

            for (int i = 0; i < CachedConsumers.Count; i++)
            {
                var c = CachedConsumers[i];
                var item = c.Item;
                if (item.Removed || item.ParentInventory != null || item.Submarine == null)
                {
                    _cacheDirty = true;
                    continue;
                }

                int subId = item.Submarine.ID;
                c.SubmarineId = subId;
                if (!DemandBySubBuffer.TryGetValue(subId, out var acc))
                {
                    acc = new SubDemandAcc();
                    DemandBySubBuffer[subId] = acc;
                }
                if (acc.Enrolled == 0)
                {
                    ActiveSubIdsBuffer.Add(subId);
                }
                acc.Enrolled++;

                if (item.ConditionPercentage > 0.01f)
                {
                    bool unwired = false;
                    float w = 0f;
                    for (int j = 0; j < c.PoweredComps.Length; j++)
                    {
                        var conn = c.PowerInConns[j];
                        if (conn == null || conn.Grid == null)
                        {
                            unwired = true;
                            w += Math.Max(0f, c.PoweredComps[j].CurrPowerConsumption);
                        }
                    }

                    if (unwired)
                    {
                        acc.Unwired++;
                        var effTier = ResolveEffectiveTier(c.BaseTier, c.IsCombatPriority, GetProfile(subId));
                        switch (effTier)
                        {
                            case ElnPowerPriorityTier.Critical: acc.T0 += w; break;
                            case ElnPowerPriorityTier.Standard: acc.T1 += w; break;
                            default: acc.T2 += w; break;
                        }
                    }
                }
            }

            var hubs = ElnNodeRegistry.GetPowerHubs();
            for (int s = 0; s < ActiveSubIdsBuffer.Count; s++)
            {
                int subId = ActiveSubIdsBuffer[s];
                var d = DemandBySubBuffer[subId];
                var profile = GetProfile(subId);

                SubHubsBuffer.Clear();
                float bestBaseVoltage = 0f;
                bool anyGridWire = false;
                float nonWireSuppliedWatts = 0f;

                for (int i = 0; i < hubs.Count; i++)
                {
                    var hubItem = hubs[i];
                    if (hubItem == null || hubItem.Removed || hubItem.ParentInventory != null || hubItem.Submarine?.ID != subId)
                    {
                        continue;
                    }
                    var hc = hubItem.GetComponent<ElnPowerHubComponent>();
                    if (hc == null || !hc.IsHealthy || !hc.IsSupplyingWirelessPower)
                    {
                        continue;
                    }
                    SubHubsBuffer.Add(hc);
                    if (hc.EffectiveWirelessVoltage > bestBaseVoltage)
                    {
                        bestBaseVoltage = hc.EffectiveWirelessVoltage;
                    }
                    if (hc.ActiveSource == ElnPowerHubSource.GridWire)
                    {
                        anyGridWire = true;
                    }
                    else
                    {
                        nonWireSuppliedWatts += hc.WirelessLoadWatts;
                    }
                }

                float allowedDemand = d.T0
                    + (profile != ElnPowerGridProfile.EmergencyBattery ? d.T1 : 0f)
                    + (profile == ElnPowerGridProfile.Normal ? d.T2 : 0f);
                float totalDemand = allowedDemand;

                EmaBySub.TryGetValue(subId, out var ema);
                float ema5s = UpdateEma(ema.Ema5s, totalDemand, deltaTime, 5.0f, ema.Seeded);
                float ema30s = UpdateEma(ema.Ema30s, totalDemand, deltaTime, 30.0f, ema.Seeded);
                EmaBySub[subId] = (ema5s, ema30s, true);

                float availableWatts;
                if (SubHubsBuffer.Count == 0 || bestBaseVoltage <= 0.01f)
                {
                    availableWatts = 0f;
                }
                else if (anyGridWire)
                {
                    availableWatts = bestBaseVoltage >= 0.85f ? totalDemand + 1f : totalDemand * bestBaseVoltage;
                }
                else
                {
                    float poolMaxW = ElnEnergyPoolService.GetSnapshot(subId).MaxTransferWatts;
                    availableWatts = poolMaxW > 0.5f
                        ? Math.Min(Math.Max(nonWireSuppliedWatts, totalDemand), poolMaxW) * Math.Clamp(bestBaseVoltage, 0f, 1f)
                        : nonWireSuppliedWatts;
                }

                var (v0, v1, v2, shedding) = AllocateTierVoltages(availableWatts, bestBaseVoltage, d.T0, d.T1, d.T2, profile);
                SnapshotsBySub[subId] = new ElnSubPowerGridSnapshot
                {
                    SubmarineId = subId,
                    EnrolledCount = d.Enrolled,
                    UnwiredEnrolledCount = d.Unwired,
                    TotalDemandWatts = totalDemand,
                    Tier0DemandWatts = d.T0,
                    Tier1DemandWatts = d.T1,
                    Tier2DemandWatts = d.T2,
                    Tier0Voltage = v0,
                    Tier1Voltage = v1,
                    Tier2Voltage = v2,
                    IsShedding = shedding,
                    ActiveProfile = profile,
                    Ema5sDemandWatts = ema5s,
                    Ema30sDemandWatts = ema30s
                };

                LastSyncedBySub.TryGetValue(subId, out var prev);
                prev.SyncAccum += deltaTime;
                bool bigDelta = Math.Abs(prev.V0 - v0) > 0.03f ||
                                Math.Abs(prev.V1 - v1) > 0.03f ||
                                Math.Abs(prev.V2 - v2) > 0.03f ||
                                prev.Shed != shedding ||
                                prev.Profile != (byte)profile ||
                                Math.Abs(prev.Ema5s - ema5s) > 250f;
                if (bigDelta && prev.SyncAccum >= 0.45f)
                {
                    LastSyncedBySub[subId] = (v0, v1, v2, shedding, (byte)profile, ema5s, 0f);
                    OnPowerGridStateSynced?.Invoke(subId);
                }
                else
                {
                    LastSyncedBySub[subId] = (prev.V0, prev.V1, prev.V2, prev.Shed, prev.Profile, prev.Ema5s, prev.SyncAccum);
                }
            }
        }

        public static ElnCommandResult ExecuteAction(
            Character? actor,
            ushort sourceEntityId,
            ushort targetEntityId,
            ElnWirelessPowerAction action,
            ElnPowerPriorityTier explicitTier = ElnPowerPriorityTier.Standard)
        {
            if (actor != null && (actor.Removed || actor.IsDead || actor.IsIncapacitated))
            {
                return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
            }

            Submarine? sub = null;
            if (sourceEntityId != 0 && Entity.FindEntityByID(sourceEntityId) is Item src && !src.Removed)
            {
                sub = src.Submarine;
            }
            if (sub == null && targetEntityId != 0 && Entity.FindEntityByID(targetEntityId) is Item tgt && !tgt.Removed)
            {
                sub = tgt.Submarine;
            }
            if (sub == null)
            {
                sub = actor?.Submarine;
            }
            if (sub == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            if (actor != null && !ElnDebugMode.Enabled)
            {
                if ((sub.Info?.IsOutpost == true && sub.TeamID != actor.TeamID) ||
                    (sub.TeamID != CharacterTeamType.None && actor.TeamID != CharacterTeamType.None && sub.TeamID != actor.TeamID))
                {
                    return ElnCommandResult.Fail(ElnResultCode.Unauthorized, "eln.linkfail.notsameteam");
                }

                if (sourceEntityId != 0 && ElnServices.Network != null)
                {
                    var grid = ElnServices.Network.GetGridForEntity(sourceEntityId);
                    if (grid != null && !ElnServices.Network.HasAdminPermission(actor, grid.GridId))
                    {
                        return ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied");
                    }
                }
            }

            int changedCount = 0;
            string msgKey = "eln.wpower.msg.enrolled";

            switch (action)
            {
                case ElnWirelessPowerAction.ToggleDevice:
                {
                    if (Entity.FindEntityByID(targetEntityId) is not Item targetItem || !IsEligibleConsumer(targetItem))
                    {
                        return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
                    }
                    if (EnrolledDevices.ContainsKey(targetEntityId))
                    {
                        EnrolledDevices.Remove(targetEntityId);
                        msgKey = "eln.wpower.msg.unenrolled";
                    }
                    else
                    {
                        EnrolledDevices[targetEntityId] = ClassifyDefaultTier(targetItem);
                        msgKey = "eln.wpower.msg.enrolled";
                    }
                    changedCount = 1;
                    break;
                }
                case ElnWirelessPowerAction.UnenrollDevice:
                {
                    if (!EnrolledDevices.Remove(targetEntityId))
                    {
                        return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.linkfail.notlinked");
                    }
                    changedCount = 1;
                    msgKey = "eln.wpower.msg.unenrolled";
                    break;
                }
                case ElnWirelessPowerAction.CycleTier:
                {
                    if (!EnrolledDevices.TryGetValue(targetEntityId, out var curTier))
                    {
                        return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.linkfail.notlinked");
                    }
                    var nextTier = Enum.IsDefined(typeof(ElnPowerPriorityTier), explicitTier) && explicitTier != curTier
                        ? explicitTier
                        : (ElnPowerPriorityTier)(((int)curTier + 1) % 3);
                    EnrolledDevices[targetEntityId] = nextTier;
                    changedCount = 1;
                    msgKey = "eln.wpower.msg.tierupdated";
                    break;
                }
                case ElnWirelessPowerAction.EnrollRoom:
                {
                    var targetItem = Entity.FindEntityByID(targetEntityId) as Item;
                    var hull = targetItem?.CurrentHull;
                    if (hull == null || Item.ItemList == null)
                    {
                        return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
                    }
                    for (int i = 0; i < Item.ItemList.Count; i++)
                    {
                        var it = Item.ItemList[i];
                        if (it != null && it.CurrentHull == hull && IsEligibleConsumer(it) && EnrolledDevices.TryAdd(it.ID, ClassifyDefaultTier(it)))
                        {
                            changedCount++;
                        }
                    }
                    msgKey = "eln.wpower.msg.roomenrolled";
                    break;
                }
                case ElnWirelessPowerAction.EnrollSubmarine:
                {
                    if (Item.ItemList != null)
                    {
                        for (int i = 0; i < Item.ItemList.Count; i++)
                        {
                            var it = Item.ItemList[i];
                            if (it != null && it.Submarine == sub && IsEligibleConsumer(it) && EnrolledDevices.TryAdd(it.ID, ClassifyDefaultTier(it)))
                            {
                                changedCount++;
                            }
                        }
                    }
                    msgKey = "eln.wpower.msg.subenrolled";
                    break;
                }
                case ElnWirelessPowerAction.UnenrollAll:
                {
                    PruneBuffer.Clear();
                    foreach (var kv in EnrolledDevices)
                    {
                        if (Entity.FindEntityByID(kv.Key) is Item it && it.Submarine == sub)
                        {
                            PruneBuffer.Add(kv.Key);
                        }
                    }
                    for (int i = 0; i < PruneBuffer.Count; i++)
                    {
                        EnrolledDevices.Remove(PruneBuffer[i]);
                        changedCount++;
                    }
                    SnapshotsBySub.Remove(sub.ID);
                    msgKey = "eln.wpower.msg.cleared";
                    break;
                }
            }

            _cacheDirty = true;
            EnsureConsumerCacheFresh(0f);
            PersistSubmarineEnrollments(sub);
            EvaluateServerPowerAllocation(0f);
            ElnServices.Network?.MarkTopologyDirty(sourceEntityId);
            OnPowerGridStateSynced?.Invoke(sub.ID);
            return ElnCommandResult.Ok(changedCount, msgKey);
        }

        public static ElnCommandResult ExecuteSetProfile(Character? actor, ushort sourceEntityId, ElnPowerGridProfile profile)
        {
            if (actor != null && (actor.Removed || actor.IsDead || actor.IsIncapacitated))
            {
                return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
            }
            if (!Enum.IsDefined(typeof(ElnPowerGridProfile), profile))
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            Submarine? sub = null;
            if (sourceEntityId != 0 && Entity.FindEntityByID(sourceEntityId) is Item src && !src.Removed)
            {
                sub = src.Submarine;
            }
            if (sub == null) { sub = actor?.Submarine; }
            if (sub == null)
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            if (actor != null && !ElnDebugMode.Enabled)
            {
                if ((sub.Info?.IsOutpost == true && sub.TeamID != actor.TeamID) ||
                    (sub.TeamID != CharacterTeamType.None && actor.TeamID != CharacterTeamType.None && sub.TeamID != actor.TeamID))
                {
                    return ElnCommandResult.Fail(ElnResultCode.Unauthorized, "eln.linkfail.notsameteam");
                }
                if (sourceEntityId != 0 && ElnServices.Network != null)
                {
                    var grid = ElnServices.Network.GetGridForEntity(sourceEntityId);
                    if (grid != null && !ElnServices.Network.HasAdminPermission(actor, grid.GridId))
                    {
                        return ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied");
                    }
                }
            }

            ProfilesBySub[sub.ID] = profile;
            _cacheDirty = true;
            EnsureConsumerCacheFresh(0f);
            PersistSubmarineEnrollments(sub);
            EvaluateServerPowerAllocation(0f);
            ElnServices.Network?.MarkTopologyDirty(sourceEntityId);
            OnPowerGridStateSynced?.Invoke(sub.ID);
            return ElnCommandResult.Ok(1, "eln.wpower.msg.profileupdated");
        }

        public static void ApplySyncedState(
            int submarineId,
            string? entriesJson,
            float v0,
            float v1,
            float v2,
            bool isShedding,
            float totalDemandWatts,
            float tier0DemandWatts,
            float tier1DemandWatts,
            float tier2DemandWatts,
            ElnPowerGridProfile activeProfile = ElnPowerGridProfile.Normal,
            float ema5sDemandWatts = 0f,
            float ema30sDemandWatts = 0f)
        {
            if (submarineId == 0) { return; }

            PruneBuffer.Clear();
            foreach (var kv in EnrolledDevices)
            {
                if (Entity.FindEntityByID(kv.Key) is not Item it || it.Removed || it.Submarine?.ID == submarineId)
                {
                    PruneBuffer.Add(kv.Key);
                }
            }
            for (int i = 0; i < PruneBuffer.Count; i++)
            {
                EnrolledDevices.Remove(PruneBuffer[i]);
            }

            var list = DeserializeEntries(entriesJson);
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e != null && e.EntityId != 0 && Enum.IsDefined(typeof(ElnPowerPriorityTier), e.Tier))
                {
                    EnrolledDevices[e.EntityId] = e.Tier;
                }
            }

            ProfilesBySub[submarineId] = activeProfile;
            _cacheDirty = true;
            SnapshotsBySub[submarineId] = new ElnSubPowerGridSnapshot
            {
                SubmarineId = submarineId,
                EnrolledCount = list.Count,
                UnwiredEnrolledCount = list.Count,
                TotalDemandWatts = totalDemandWatts,
                Tier0DemandWatts = tier0DemandWatts,
                Tier1DemandWatts = tier1DemandWatts,
                Tier2DemandWatts = tier2DemandWatts,
                Tier0Voltage = v0,
                Tier1Voltage = v1,
                Tier2Voltage = v2,
                IsShedding = isShedding,
                ActiveProfile = activeProfile,
                Ema5sDemandWatts = ema5sDemandWatts,
                Ema30sDemandWatts = ema30sDemandWatts
            };
        }

        public static void HydrateFromControllers()
        {
            ElnNodeRegistry.EnsureSeeded();
            var nodes = ElnNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                var ctrl = item?.GetComponent<ElnControllerComponent>();
                if (ctrl == null) { continue; }

                if (item!.Submarine != null && Enum.IsDefined(typeof(ElnPowerGridProfile), (byte)ctrl.WirelessPowerProfile))
                {
                    ProfilesBySub[item.Submarine.ID] = (ElnPowerGridProfile)ctrl.WirelessPowerProfile;
                }

                if (string.IsNullOrWhiteSpace(ctrl.WirelessPowerDevicesBlob))
                {
                    continue;
                }

                var list = DeserializeEntries(ctrl.WirelessPowerDevicesBlob);
                for (int j = 0; j < list.Count; j++)
                {
                    var e = list[j];
                    if (e != null && e.EntityId != 0 && Enum.IsDefined(typeof(ElnPowerPriorityTier), e.Tier))
                    {
                        EnrolledDevices[e.EntityId] = e.Tier;
                    }
                }
            }
            _cacheDirty = true;
            EnsureConsumerCacheFresh(0f);
        }

        private static void PersistSubmarineEnrollments(Submarine? sub)
        {
            if (sub == null) { return; }
            ElnControllerComponent? primaryCtrl = null;
            var nodes = ElnNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                if (item == null || item.Removed || item.Submarine != sub) { continue; }
                var ctrl = item.GetComponent<ElnControllerComponent>();
                if (ctrl == null) { continue; }
                if (primaryCtrl == null || item.ID < primaryCtrl.Item.ID)
                {
                    primaryCtrl = ctrl;
                }
            }
            if (primaryCtrl == null) { return; }

            var entries = GetEnrolledForSubmarine(sub.ID);
            primaryCtrl.WirelessPowerDevicesBlob = entries.Count == 0 ? string.Empty : SerializeEntries(entries);
            primaryCtrl.WirelessPowerProfile = (int)GetProfile(sub.ID);
        }

        public static void OnItemRemoved(Item? item)
        {
            if (item == null || item.ID == 0) { return; }
            if (EnrolledDevices.Remove(item.ID))
            {
                _cacheDirty = true;
                if (Authority.IsServerAuthority && item.Submarine != null)
                {
                    PersistSubmarineEnrollments(item.Submarine);
                    OnPowerGridStateSynced?.Invoke(item.Submarine.ID);
                }
            }
        }

        public static void Reset()
        {
            EnrolledDevices.Clear();
            ProfilesBySub.Clear();
            SnapshotsBySub.Clear();
            EmaBySub.Clear();
            LastSyncedBySub.Clear();
            CachedConsumers.Clear();
            DemandBySubBuffer.Clear();
            ActiveSubIdsBuffer.Clear();
            PruneBuffer.Clear();
            SubHubsBuffer.Clear();
            TempPoweredList.Clear();
            TempConnList.Clear();
            _cacheDirty = true;
            _cacheRefreshAccum = 0f;
        }
    }
}
