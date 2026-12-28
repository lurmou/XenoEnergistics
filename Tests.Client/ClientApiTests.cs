#if CLIENT
using System;
using Barotrauma;
using XenoEnergistics.Api;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.UI;
using Xunit;

namespace XenoEnergistics.ClientTests
{
    [Collection("ClientStaticState")]
    public sealed class ClientApiTests : IDisposable
    {
        public ClientApiTests()
        {
            TerminalViewModel.ResetAllSessions();
        }

        public void Dispose()
        {
            TerminalViewModel.ResetAllSessions();
        }

        [Fact]
        public void ActiveTerminalApi_ReturnsCounts_FromCurrentActiveSession()
        {
            Assert.Equal((ushort)0, XeApi.ActiveTerminalId);
            Assert.False(XeApi.TryGetActiveTerminalItemCount("copper".ToIdentifier(), out _, out _));

            var vm = TerminalViewModel.GetOrCreate(55);
            vm.SetActiveTerminal(55);
            vm.ApplySnapshot(new XeNetTerminalSnapshot
            {
                TerminalId = 55,
                Header = new XeNetGridHeader { GridId = 2, Status = XeNetworkStatus.Online },
                Entries = new[]
                {
                    new XeNetItemEntry
                    {
                        Identifier = "copper".ToIdentifier(),
                        UsableCount = 9,
                        DegradedCount = 3,
                        MaxStackSize = 8,
                        VariantKey = string.Empty,
                        VariantItemId = Identifier.Empty,
                        PayloadSummary = string.Empty
                    }
                }
            });

            Assert.Equal((ushort)55, XeApi.ActiveTerminalId);
            Assert.True(XeApi.TryGetActiveTerminalItemCount("copper".ToIdentifier(), out int total, out int usable));
            Assert.Equal(12, total);
            Assert.Equal(9, usable);
            Assert.False(XeApi.TryGetActiveTerminalItemCount(Identifier.Empty, out _, out _));
        }

        [Fact]
        public void ClientAccessibleStockCache_Syncs_FiresEvent_And_PreservesSubscribersOnReset()
        {
            XeVanillaIntegrationBridge.Reset();
            XeVanillaIntegrationBridge.ClearEventHandlers();
            int notified = 0;
            Action handler = () => notified++;
            XeApi.OnClientAccessibleStockSynced += handler;
            try
            {
                Assert.False(XeVanillaIntegrationBridge.HasClientVirtualStockSnapshot);
                Assert.False(XeVanillaIntegrationBridge.TryGetClientVirtualOwnedCount("steel".ToIdentifier(), out _, out _));
                Assert.Empty(XeVanillaIntegrationBridge.CopyClientVirtualOwnedCounts());

                XeVanillaIntegrationBridge.ApplyClientVirtualStockSync(new XeNetStoreVirtualStockSync
                {
                    OwnedEntries = new[]
                    {
                        new XeNetStoreOwnedEntry { ItemIdentifier = "steel".ToIdentifier(), NonEmpty = 6, Total = 8 },
                        new XeNetStoreOwnedEntry { ItemIdentifier = "iron".ToIdentifier(), NonEmpty = 0, Total = 2 }
                    },
                    SellableEntries = Array.Empty<XeNetItemCountEntry>(),
                    UpgradeL1Entries = Array.Empty<XeNetItemCountEntry>()
                });

                Assert.Equal(1, notified);
                Assert.True(XeVanillaIntegrationBridge.HasClientVirtualStockSnapshot);
                Assert.True(XeVanillaIntegrationBridge.TryGetClientVirtualOwnedCount("steel".ToIdentifier(), out int steelTotal, out int steelUsable));
                Assert.Equal(8, steelTotal);
                Assert.Equal(6, steelUsable);
                Assert.True(XeVanillaIntegrationBridge.TryGetClientVirtualOwnedCount("missing".ToIdentifier(), out int missTotal, out int missUsable));
                Assert.Equal(0, missTotal);
                Assert.Equal(0, missUsable);

                var all = XeVanillaIntegrationBridge.CopyClientVirtualOwnedCounts();
                Assert.Equal(2, all.Count);

                // Round reset clears cached snapshot but keeps addon event subscribers attached
                XeVanillaIntegrationBridge.Reset();
                Assert.False(XeVanillaIntegrationBridge.HasClientVirtualStockSnapshot);

                XeVanillaIntegrationBridge.ApplyClientVirtualStockSync(new XeNetStoreVirtualStockSync
                {
                    OwnedEntries = new[] { new XeNetStoreOwnedEntry { ItemIdentifier = "copper".ToIdentifier(), NonEmpty = 3, Total = 3 } },
                    SellableEntries = Array.Empty<XeNetItemCountEntry>(),
                    UpgradeL1Entries = Array.Empty<XeNetItemCountEntry>()
                });
                Assert.Equal(2, notified);

                // Plugin dispose clears subscribers cleanly
                XeVanillaIntegrationBridge.ClearEventHandlers();
                XeVanillaIntegrationBridge.ApplyClientVirtualStockSync(new XeNetStoreVirtualStockSync
                {
                    OwnedEntries = Array.Empty<XeNetStoreOwnedEntry>(),
                    SellableEntries = Array.Empty<XeNetItemCountEntry>(),
                    UpgradeL1Entries = Array.Empty<XeNetItemCountEntry>()
                });
                Assert.Equal(2, notified);
            }
            finally
            {
                XeApi.OnClientAccessibleStockSynced -= handler;
                XeVanillaIntegrationBridge.Reset();
                XeVanillaIntegrationBridge.ClearEventHandlers();
            }
        }

        [Fact]
        public void TryRequestExtractAccessibleItem_RejectsInvalidArguments()
        {
            Assert.False(XeApi.TryRequestExtractAccessibleItem(Identifier.Empty, 1));
            Assert.False(XeApi.TryRequestExtractAccessibleItem("steel".ToIdentifier(), 0));
            Assert.False(XeApi.TryRequestExtractAccessibleItem("steel".ToIdentifier(), -3));
        }
    }
}
#endif
