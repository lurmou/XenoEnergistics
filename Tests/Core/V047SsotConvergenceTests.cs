using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public sealed class V047SsotConvergenceTests
    {
        [Fact]
        public void PowerTelemetry_IdleAutoAssemblerAndHandheldExcluded()
        {
            Assert.Equal(0f, XePowerTelemetry.ComputeNodeActiveWattsPure(
                isFixedPowered: true, conditionPct: 100f, isController: false, isControllerHealthy: false,
                isAutoAssembler: true, isCrafting: false, nominalPowerConsumption: 150f));
            Assert.Equal(150f, XePowerTelemetry.ComputeNodeActiveWattsPure(
                isFixedPowered: true, conditionPct: 100f, isController: false, isControllerHealthy: false,
                isAutoAssembler: true, isCrafting: true, nominalPowerConsumption: 150f));
            Assert.Equal(0f, XePowerTelemetry.ComputeNodeActiveWattsPure(
                isFixedPowered: true, conditionPct: 10f, isController: false, isControllerHealthy: false,
                isAutoAssembler: false, isCrafting: false, nominalPowerConsumption: 120f));
            Assert.Equal(0f, XePowerTelemetry.ComputeNodeActiveWattsPure(
                isFixedPowered: false, conditionPct: 100f, isController: false, isControllerHealthy: false,
                isAutoAssembler: false, isCrafting: false, nominalPowerConsumption: 100f));
        }

        [Fact]
        public void PowerTelemetry_BalanceIncludesVanillaShipBattery()
        {
            var balanced = XePowerTelemetry.ComputeBalancePure(
                supplyWatts: 1700f,
                vanillaBatteryWatts: 0f,
                effectiveNetFlowWatts: 0f,
                wirelessDemandWatts: 1530f,
                ctrlW: 120f,
                driveW: 0f,
                machW: 0f,
                dispW: 0f,
                accessPanelW: 0f,
                isShorePower: true);
            Assert.True(balanced.IsShorePower);
            Assert.True(balanced.BalanceW > 0f);

            var batAssisted = XePowerTelemetry.ComputeBalancePure(
                supplyWatts: 0f,
                vanillaBatteryWatts: 2000f,
                effectiveNetFlowWatts: 0f,
                wirelessDemandWatts: 1500f,
                ctrlW: 120f,
                driveW: 0f,
                machW: 0f,
                dispW: 0f,
                accessPanelW: 0f,
                isShorePower: false);
            Assert.Equal(380f, batAssisted.BalanceW, 0.1f);
        }

        [Fact]
        public void ExternalStorageRegistry_SingleTagSourceMatchesVaultSignature()
        {
            Assert.True(XeExternalStorageRegistry.HasExternalStorageTag("disposable_data_card"));
            Assert.True(XeExternalStorageRegistry.HasExternalStorageTag("Data_Card"));
            Assert.True(XeExternalStorageRegistry.HasExternalStorageTag("io_box"));
            Assert.False(XeExternalStorageRegistry.HasExternalStorageTag("steel"));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(false, new[] { "disposable_data_card" }));
            Assert.False(XeVaultSerializer.IsExternalVirtualStorageSignature(false, new[] { "material", "metal" }));
        }

        [Fact]
        public void PermissionGuard_IsSameTeamForGridAccess_RejectsFriendlyNpcVsTeam1()
        {
            Assert.False(XePermissionGuard.IsSameTeamForGridAccess(CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1));
            Assert.False(XePermissionGuard.IsSameTeamForGridAccess(CharacterTeamType.Team1, CharacterTeamType.Team2));
            Assert.True(XePermissionGuard.IsSameTeamForGridAccess(CharacterTeamType.Team1, CharacterTeamType.Team1));
            Assert.True(XePermissionGuard.IsSameTeamForGridAccess(CharacterTeamType.None, CharacterTeamType.Team1));
        }

        [Fact]
        public void WirelessPowerAction_EnrollDevice_IsDefinedForUndo()
        {
            Assert.Equal(7, (byte)XeWirelessPowerAction.EnrollDevice);
            Assert.True(Enum.IsDefined(typeof(XeWirelessPowerAction), XeWirelessPowerAction.EnrollDevice));
        }

        [Fact]
        public void VirtualCellStore_EmptyVaultOnly_ExcludesNonEmptyAndIgnoredVaultRecords()
        {
            var store = new XeVirtualCellStore();
            store.Configure(maxBytes: 4096, maxTypes: 63, bytesPerType: 8, isArmoryCell: true);
            var key = new XeItemKey(new Identifier("iron"), 0);
            Assert.True(store.TryInsertVault(new XeVaultRecord(key, 100f, subItemCount: 0, payloadBase64: "AA==", isIgnoredByAi: false)));
            Assert.True(store.TryInsertVault(new XeVaultRecord(key, 100f, subItemCount: 1, payloadBase64: "AA==", isIgnoredByAi: false)));
            Assert.True(store.TryInsertVault(new XeVaultRecord(key, 100f, subItemCount: 0, payloadBase64: "AA==", isIgnoredByAi: true)));

            Assert.Equal(3, store.CountTotalItemsForIdentifier(new Identifier("iron"), includeNestedVault: false, emptyVaultOnly: false));
            Assert.Equal(1, store.CountTotalItemsForIdentifier(new Identifier("iron"), includeNestedVault: false, emptyVaultOnly: true));
        }

        [Fact]
        public void BulkLink_PortableCrateFlags_OnlyExcludesUnattachedHoldableCrates()
        {
            Assert.True(XenoEnergistics.Network.XeNetworkService.IsPortableCrateFlags(hasCrateTag: true, hasHoldable: true, isHoldableAttached: false));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsPortableCrateFlags(hasCrateTag: true, hasHoldable: true, isHoldableAttached: true));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsPortableCrateFlags(hasCrateTag: true, hasHoldable: false, isHoldableAttached: false));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsPortableCrateFlags(hasCrateTag: false, hasHoldable: true, isHoldableAttached: false));
        }
    }
}
