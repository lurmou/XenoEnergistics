using System;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using Xunit;

namespace XenoEnergistics.Tests.Network
{
    [Collection("WirelessPowerStatic")]
    public sealed class MultiplayerNetworkOptimizationTests
    {
        [Fact]
        public void WirelessPowerApplySyncedState_WithoutIncludeEntries_PreservesEnrollmentAndUpdatesTelemetry()
        {
            XeWirelessPowerGridService.Reset();
            try
            {
                const int subId = 77;
                string entriesJson = XeWirelessPowerGridService.SerializeEntries(new[]
                {
                    new XeWirelessPowerEntry { EntityId = 501, Tier = XePowerPriorityTier.Critical },
                    new XeWirelessPowerEntry { EntityId = 502, Tier = XePowerPriorityTier.Low }
                });

                XeWirelessPowerGridService.ApplySyncedState(
                    submarineId: subId,
                    entriesJson: entriesJson,
                    v0: 1.0f,
                    v1: 1.0f,
                    v2: 1.0f,
                    isShedding: false,
                    totalDemandWatts: 1200f,
                    tier0DemandWatts: 800f,
                    tier1DemandWatts: 0f,
                    tier2DemandWatts: 400f,
                    activeProfile: XePowerGridProfile.Normal,
                    ema5sDemandWatts: 1150f,
                    ema30sDemandWatts: 1100f,
                    wirelessCapacityWatts: 5000f,
                    includeEntries: true);

                Assert.True(XeWirelessPowerGridService.IsEnrolled(501, out var tier501));
                Assert.Equal(XePowerPriorityTier.Critical, tier501);
                Assert.True(XeWirelessPowerGridService.IsEnrolled(502, out var tier502));
                Assert.Equal(XePowerPriorityTier.Low, tier502);
                Assert.Equal(2, XeWirelessPowerGridService.GetSnapshot(subId).EnrolledCount);

                // Subsequent telemetry-only sync passes empty EntriesJson + includeEntries: false
                XeWirelessPowerGridService.ApplySyncedState(
                    submarineId: subId,
                    entriesJson: string.Empty,
                    v0: 0.92f,
                    v1: 0.45f,
                    v2: 0f,
                    isShedding: true,
                    totalDemandWatts: 3400f,
                    tier0DemandWatts: 1400f,
                    tier1DemandWatts: 1600f,
                    tier2DemandWatts: 400f,
                    activeProfile: XePowerGridProfile.Combat,
                    ema5sDemandWatts: 3100f,
                    ema30sDemandWatts: 2500f,
                    wirelessCapacityWatts: 2200f,
                    includeEntries: false);

                Assert.True(XeWirelessPowerGridService.IsEnrolled(501, out tier501));
                Assert.Equal(XePowerPriorityTier.Critical, tier501);
                Assert.True(XeWirelessPowerGridService.IsEnrolled(502, out tier502));
                Assert.Equal(XePowerPriorityTier.Low, tier502);

                var snap = XeWirelessPowerGridService.GetSnapshot(subId);
                Assert.Equal(2, snap.EnrolledCount);
                Assert.True(snap.IsShedding);
                Assert.Equal(0.92f, snap.Tier0Voltage, 3);
                Assert.Equal(0.45f, snap.Tier1Voltage, 3);
                Assert.Equal(0f, snap.Tier2Voltage, 3);
                Assert.Equal(XePowerGridProfile.Combat, snap.ActiveProfile);
                Assert.Equal(3100f, snap.Ema5sDemandWatts, 1);
            }
            finally
            {
                XeWirelessPowerGridService.Reset();
            }
        }

        [Fact]
        public void ComputeAutomationStateHash_IsDeterministicNonZeroAndTracksMeaningfulChanges()
        {
            static XeNetAutomationStateSync MakeSample(float progress = 0.251f, int completedCycles = 1, int ruleCount = 4)
            {
                return new XeNetAutomationStateSync
                {
                    TerminalId = 12,
                    GridId = 3,
                    AutoRefillEmptyEnabled = true,
                    Machines = new[]
                    {
                        new XeNetMachineSummary
                        {
                            EntityId = 200,
                            PrefabId = new Identifier("xe_auto_assembler"),
                            Kind = XeMachineKind.AutoAssembler,
                            HasPower = true,
                            IsBusy = true,
                            ActiveJobId = 9,
                            Progress = progress,
                            ActiveTargetId = new Identifier("steel"),
                            SupportedFabricators = "fabricator"
                        }
                    },
                    Jobs = new[]
                    {
                        new XeNetJobSummary
                        {
                            JobId = 9,
                            Kind = XeJobKind.Craft,
                            State = XeJobState.Running,
                            TargetIdentifier = new Identifier("steel"),
                            TargetQuality = 0,
                            CompletedCycles = completedCycles,
                            TotalCycles = 5,
                            AssignedMachineId = 200,
                            Progress = progress,
                            ActiveWorkerCount = 1,
                            IsAutoRule = false,
                            StatusKey = "xe.job.running"
                        }
                    },
                    ConditionStocks = new[]
                    {
                        new XeNetConditionStockEntry
                        {
                            Identifier = new Identifier("oxygentank"),
                            MinCondPermille = 500,
                            MaxCondPermille = 1000,
                            Count = 6
                        }
                    },
                    AutoRules = new[]
                    {
                        new XeNetAutoRuleEntry
                        {
                            RuleId = 1,
                            Kind = XeAutoRuleKind.MaintainStock,
                            TargetIdentifier = new Identifier("bandage"),
                            RecipeHash = 12345u,
                            TargetCount = 16,
                            TriggerBelow = 8,
                            Enabled = true,
                            CurrentCount = ruleCount,
                            InFlightCount = 1,
                            Status = XeAutoRuleStatus.Active
                        }
                    },
                    DeficitSummary = Array.Empty<XeNetMissingMaterialSummary>()
                };
            }

            var a = MakeSample(0.251f, completedCycles: 1, ruleCount: 4);
            var b = MakeSample(0.251f, completedCycles: 1, ruleCount: 4);
            var subPercentJitter = MakeSample(0.252f, completedCycles: 1, ruleCount: 4);
            var cycleAdvance = MakeSample(0.251f, completedCycles: 2, ruleCount: 4);
            var stockChanged = MakeSample(0.251f, completedCycles: 1, ruleCount: 5);

            ulong ha = XeAutomationService.ComputeAutomationStateHash(a);
            ulong hb = XeAutomationService.ComputeAutomationStateHash(b);
            ulong hJitter = XeAutomationService.ComputeAutomationStateHash(subPercentJitter);
            ulong hCycle = XeAutomationService.ComputeAutomationStateHash(cycleAdvance);
            ulong hStock = XeAutomationService.ComputeAutomationStateHash(stockChanged);

            Assert.NotEqual(0UL, ha);
            Assert.Equal(ha, hb);
            Assert.Equal(ha, hJitter);
            Assert.NotEqual(ha, hCycle);
            Assert.NotEqual(ha, hStock);
        }

        [Fact]
        public void DisplayTelemetrySerialization_ProducesIdenticalPayloadAfterQuantization()
        {
            var snapA = new XeDisplayTelemetrySnapshot
            {
                MasterPanelId = 10,
                GridId = 1,
                GridOnline = true,
                EnergyStoredWMin = MathF.Round(125.4f, 1),
                EnergyNetFlowWatts = MathF.Round(-200.0f, 1),
                WirelessDemandWatts = MathF.Round(450.2f, 1),
                AvgTickMicros = Math.Round(12.3, 1)
            };
            var snapB = new XeDisplayTelemetrySnapshot
            {
                MasterPanelId = 10,
                GridId = 1,
                GridOnline = true,
                EnergyStoredWMin = MathF.Round(125.44f, 1),
                EnergyNetFlowWatts = MathF.Round(-200.03f, 1),
                WirelessDemandWatts = MathF.Round(450.18f, 1),
                AvgTickMicros = Math.Round(12.34, 1)
            };

            string jsonA = XeDisplayTelemetryService.SerializeTelemetry(snapA);
            string jsonB = XeDisplayTelemetryService.SerializeTelemetry(snapB);
            Assert.Equal(jsonA, jsonB);
        }
    }
}
