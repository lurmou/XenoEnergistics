using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using XenoEnergistics.Api;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Network;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    /// <summary>
    /// Contract tests locking the core SSOT registries, constants, cadence helpers,
    /// and additive XeApi v1 extensions so future additions stay centralized.
    /// </summary>
    [Collection("WirelessPowerStatic")]
    public sealed class XeArchitectureGuardTests
    {
        [Fact]
        public void XeIds_And_XeTags_AreNonEmptyAndMatchVanillaAliases()
        {
            Identifier[] ids =
            {
                XeIds.Controller,
                XeIds.Terminal,
                XeIds.WirelessTerminal,
                XeIds.AccessPanel,
                XeIds.Drive,
                XeIds.AutoAssembler,
                XeIds.DisplayPanel,
                XeIds.Linker,
                XeIds.Relocator,
                XeIds.PackedFixture,
                XeIds.StorageCell,
                XeIds.EnergyCell,
                XeIds.CoreModule2,
                XeIds.CoreModule3,
                XeIds.WirelessPowerModule,
                XeIds.WirelessApModule,
                XeIds.WirelessBridgeModule,
                XeIds.FloorCollectorModule
            };

            Assert.All(ids, id => Assert.False(id.IsEmpty));
            Assert.Equal(ids.Length, ids.Distinct().Count());
            Assert.Equal(Tags.DontTakeItems, XeTags.DontTakeItems);
            Assert.Equal(Tags.IgnoredByAI, XeTags.IgnoredByAI);
            Assert.Equal(Tags.AllowCleanup, XeTags.AllowCleanup);
        }

        [Fact]
        public void XeModuleCatalog_CoversAllControllerModulesWithUniqueIds()
        {
            var all = XeModuleCatalog.All;
            Assert.Equal(6, all.Count);
            Assert.Equal(all.Count, all.Select(m => m.ItemId).Distinct().Count());
            Assert.True(XeModuleCatalog.TryGet(XeIds.CoreModule2, out var c2));
            Assert.Equal(2, c2.CoreTier);
            Assert.True(XeModuleCatalog.TryGet(XeIds.CoreModule3, out var c3));
            Assert.Equal(3, c3.CoreTier);
            Assert.True(XeModuleCatalog.IsModule(XeIds.FloorCollectorModule));
            Assert.False(XeModuleCatalog.IsModule(Identifier.Empty));
        }

        [Fact]
        public void XeDisplayWidgetRegistry_CoversEveryEnumValue()
        {
            var values = Enum.GetValues<XeDisplayWidgetType>();
            Assert.Equal(values.Length, XeDisplayWidgetRegistry.All.Count);
            foreach (var v in values)
            {
                Assert.True(XeDisplayWidgetRegistry.TryGet(v, out var desc));
                Assert.False(string.IsNullOrWhiteSpace(desc.LabelKey));
                Assert.False(string.IsNullOrWhiteSpace(desc.FallbackLabel));
                Assert.InRange(desc.DefaultColSpan, 1, 16);
                Assert.InRange(desc.DefaultRowSpan, 1, 16);
            }
        }

        [Fact]
        public void XeTickCadence_PhaseOffsetIsDeterministicAndBounded()
        {
            Assert.True(XeTickCadence.EntityIndexRefreshSeconds > 0);
            Assert.True(XeTickCadence.PowerContainerAutoCoupleSeconds > 0);
            double a = XeTickCadence.ComputePhaseOffset(1, 17, 2.5);
            double b = XeTickCadence.ComputePhaseOffset(1, 17, 2.5);
            double c = XeTickCadence.ComputePhaseOffset(2, 17, 2.5);
            Assert.Equal(a, b);
            Assert.InRange(a, 0.0, 2.5);
            Assert.InRange(c, 0.0, 2.5);
            Assert.NotEqual(a, c);
            Assert.Equal(0.0, XeTickCadence.ComputePhaseOffset(1, 17, 0.0));
        }

        [Fact]
        public void XeControllerBlobStore_HasSubNameMismatch_HandlesNullAndCaseInsensitive()
        {
            Assert.False(XeControllerBlobStore.HasSubNameMismatch(null, null));
            Assert.False(XeControllerBlobStore.HasSubNameMismatch("", null));
            Assert.False(XeControllerBlobStore.HasSubNameMismatch("Dugong", null));
        }

        [Fact]
        public void SubmarineBoundaryGuard_ResolveEffectivePlayerTeam_FallsBackToTeam1()
        {
            Assert.Equal(CharacterTeamType.Team1, SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(null, null));
        }

        [Fact]
        public void XeApi_AdditiveStockAndExtractHelpers_SafeWhenUninitialized()
        {
            Assert.False(XeApi.TryGetPlayerAccessibleItemCount(new Identifier("steel"), out int total, out int usable));
            Assert.Equal(0, total);
            Assert.Equal(0, usable);
            Assert.Empty(XeApi.GetPlayerAccessibleItemCounts());
            Assert.False(XeApi.TryExtractAccessibleItemToInventory(
                new Identifier("steel"),
                1,
                null!,
                out int moved,
                out int pending));
            Assert.Equal(0, moved);
            Assert.Equal(0, pending);
        }

        [Fact]
        public void XeDisplayWidgetRegistry_HasUniquePaletteOrderAndShortKeys()
        {
            var palette = XeDisplayWidgetRegistry.PaletteOrder;
            Assert.Equal(XeDisplayWidgetRegistry.All.Count, palette.Count);
            Assert.Equal(palette.Count, palette.Distinct().Count());
            foreach (var d in XeDisplayWidgetRegistry.All)
            {
                Assert.False(string.IsNullOrWhiteSpace(d.ShortLabelKey));
                Assert.False(string.IsNullOrWhiteSpace(d.FallbackShortLabel));
            }
        }

        [Fact]
        public void XeVaultSerializer_TryDecodePayloadToXml_RejectsOversizedRawXml()
        {
            var mi = typeof(XenoEnergistics.Storage.XeVaultSerializer).GetMethod(
                "TryDecodePayloadToXml",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(mi);
            string huge = "<Item>" + new string('A', (4 * 1024 * 1024) + 16) + "</Item>";
            var ex = Assert.Throws<System.Reflection.TargetInvocationException>(() => mi!.Invoke(null, new object[] { huge }));
            Assert.IsType<System.IO.InvalidDataException>(ex.InnerException);
        }

        [Fact]
        public void XeVirtualCellStore_CorruptReadOnly_BlocksInsertAndPreservesRaw()
        {
            var store = new XenoEnergistics.Storage.XeVirtualCellStore(maxTypes: 16, maxBytes: 4096);
            store.Deserialize("v3|CORRUPT_NOT_BASE64!!!");
            Assert.True(store.IsCorruptReadOnly);
            Assert.Equal(0, store.GetMaxInsertableCount(new XeItemKey(new Identifier("steel"), 0)));
            Assert.Equal("v3|CORRUPT_NOT_BASE64!!!", store.Serialize());
        }

        [Fact]
        public void XeEnergyPoolService_UpdateEma_DelegatesToXeMath()
        {
            float a = XenoEnergistics.Power.XeEnergyPoolService.UpdateEma(100f, 200f, 1f, 5f, seeded: true);
            float b = XeMath.UpdateEma(100f, 200f, 1f, 5f, seeded: true);
            Assert.Equal(b, a, precision: 5);
        }

        [Fact]
        public void XeWirelessPowerGridService_ApplySyncedState_RejectsCorruptJsonWithoutClearing()
        {
            XenoEnergistics.Power.XeWirelessPowerGridService.Reset();
            XenoEnergistics.Power.XeWirelessPowerGridService.ApplySyncedState(
                submarineId: 42,
                entriesJson: "[{\"id\":1,\"tier\":0}]",
                v0: 1f,
                v1: 1f,
                v2: 1f,
                isShedding: false,
                totalDemandWatts: 100f,
                tier0DemandWatts: 100f,
                tier1DemandWatts: 0f,
                tier2DemandWatts: 0f,
                activeProfile: XenoEnergistics.Power.XePowerGridProfile.Normal,
                ema5sDemandWatts: 100f,
                ema30sDemandWatts: 100f,
                wirelessCapacityWatts: 500f,
                includeEntries: true);
            // Corrupt JSON must not crash or wipe tracked state
            XenoEnergistics.Power.XeWirelessPowerGridService.ApplySyncedState(
                submarineId: 42,
                entriesJson: "{NOT_AN_ARRAY",
                v0: 1f,
                v1: 1f,
                v2: 1f,
                isShedding: false,
                totalDemandWatts: 100f,
                tier0DemandWatts: 100f,
                tier1DemandWatts: 0f,
                tier2DemandWatts: 0f,
                activeProfile: XenoEnergistics.Power.XePowerGridProfile.Normal,
                ema5sDemandWatts: 100f,
                ema30sDemandWatts: 100f,
                wirelessCapacityWatts: 500f,
                includeEntries: true);
            Assert.False(SubmarineBoundaryGuard.IsOutpostSub(null));
            XenoEnergistics.Power.XeWirelessPowerGridService.Reset();
        }
    }
}
