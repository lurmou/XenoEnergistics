#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.UI;
using Xunit;

namespace XenoEnergistics.ClientTests
{
    [Collection("ClientStaticState")]
    public sealed class TerminalViewModelTests : IDisposable
    {
        public TerminalViewModelTests()
        {
            TerminalViewModel.ResetAllSessions();
        }

        public void Dispose()
        {
            TerminalViewModel.ResetAllSessions();
        }

        private static XeNetItemEntry MakeEntry(string id, int usable, int degraded = 0, int quality = 0, string variant = "", bool aiLocked = false)
            => new()
            {
                Identifier = id.ToIdentifier(),
                Quality = quality,
                VariantKey = variant,
                UsableCount = usable,
                DegradedCount = degraded,
                MaxStackSize = 8,
                VariantItemId = Identifier.Empty,
                PayloadSummary = string.Empty,
                IsAiLocked = aiLocked
            };

        [Fact]
        public void ApplySnapshot_And_ApplyDelta_MaintainExactCounts_And_RemoveZeroEntries()
        {
            var vm = TerminalViewModel.GetOrCreate(101);
            vm.SetActiveTerminal(101);

            vm.ApplySnapshot(new XeNetTerminalSnapshot
            {
                TerminalId = 101,
                Header = new XeNetGridHeader { GridId = 5, Status = XeNetworkStatus.Online, LinkedCabinetCount = 2 },
                Entries = new[]
                {
                    MakeEntry("steel", usable: 10, degraded: 2),
                    MakeEntry("iron", usable: 4, degraded: 0, aiLocked: true),
                    MakeEntry("empty_should_skip", usable: 0, degraded: 0)
                }
            });

            Assert.Equal(5, vm.Header.GridId);
            Assert.True(vm.TryGetCountsForIdentifier("steel".ToIdentifier(), out int steelTotal, out int steelUsable));
            Assert.Equal(12, steelTotal);
            Assert.Equal(10, steelUsable);
            Assert.False(vm.TryGetCountsForIdentifier("empty_should_skip".ToIdentifier(), out _, out _));

            var totalNoLock = new Dictionary<Identifier, int>();
            vm.GetTotalCountsByIdentifier(totalNoLock, excludeAiLocked: true);
            Assert.Equal(12, totalNoLock["steel".ToIdentifier()]);
            Assert.False(totalNoLock.ContainsKey("iron".ToIdentifier()));

            int vBefore = vm.Version;
            vm.ApplyDelta(new XeNetTerminalDelta
            {
                TerminalId = 101,
                Header = new XeNetGridHeader { GridId = 5, Status = XeNetworkStatus.Online, LinkedCabinetCount = 3 },
                Upserted = new[]
                {
                    MakeEntry("steel", usable: 15, degraded: 0),
                    MakeEntry("copper", usable: 7, degraded: 1),
                    MakeEntry("iron", usable: 0, degraded: 0)
                },
                Removed = Array.Empty<XeItemKey>()
            });

            Assert.True(vm.Version > vBefore);
            Assert.Equal(3, vm.Header.LinkedCabinetCount);
            Assert.True(vm.TryGetCountsForIdentifier("steel".ToIdentifier(), out steelTotal, out steelUsable));
            Assert.Equal(15, steelTotal);
            Assert.Equal(15, steelUsable);
            Assert.True(vm.TryGetCountsForIdentifier("copper".ToIdentifier(), out int copperTotal, out int copperUsable));
            Assert.Equal(8, copperTotal);
            Assert.Equal(7, copperUsable);
            Assert.False(vm.TryGetCountsForIdentifier("iron".ToIdentifier(), out _, out _));
        }

        [Fact]
        public void ApplySnapshot_IgnoresMismatchedTerminalId()
        {
            var vm = TerminalViewModel.GetOrCreate(200);
            vm.SetActiveTerminal(200);
            vm.ApplySnapshot(new XeNetTerminalSnapshot
            {
                TerminalId = 200,
                Header = new XeNetGridHeader { GridId = 10, Status = XeNetworkStatus.Online },
                Entries = new[] { MakeEntry("wrench", usable: 3) }
            });

            int vBefore = vm.Version;
            vm.ApplySnapshot(new XeNetTerminalSnapshot
            {
                TerminalId = 201,
                Header = new XeNetGridHeader { GridId = 99, Status = XeNetworkStatus.Offline },
                Entries = Array.Empty<XeNetItemEntry>()
            });

            Assert.Equal(vBefore, vm.Version);
            Assert.Equal(10, vm.Header.GridId);
            Assert.True(vm.TryGetCountsForIdentifier("wrench".ToIdentifier(), out int total, out _));
            Assert.Equal(3, total);
        }

        [Fact]
        public void GetOrCreate_DoesNotStealActiveTerminalFocus()
        {
            var vmA = TerminalViewModel.GetOrCreate(10);
            vmA.SetActiveTerminal(10);
            Assert.Equal((ushort)10, TerminalViewModel.CurrentActiveTerminalId);

            var vmB = TerminalViewModel.GetOrCreate(20);
            Assert.Equal((ushort)10, TerminalViewModel.CurrentActiveTerminalId);
            Assert.Same(vmA, TerminalViewModel.Active);
            Assert.NotSame(vmA, vmB);

            TerminalViewModel.Release(10);
            Assert.Equal((ushort)0, TerminalViewModel.CurrentActiveTerminalId);
            Assert.False(TerminalViewModel.TryGetSession(10, out _));
            Assert.True(TerminalViewModel.TryGetSession(20, out _));
        }

        [Fact]
        public void ApplyGridStatus_UpdatesOnlyMatchingGridId()
        {
            var vm = TerminalViewModel.GetOrCreate(30);
            vm.SetActiveTerminal(30);
            vm.ApplySnapshot(new XeNetTerminalSnapshot
            {
                TerminalId = 30,
                Header = new XeNetGridHeader { GridId = 7, Status = XeNetworkStatus.Online, BandwidthUsed = 2, BandwidthMax = 8 },
                Entries = Array.Empty<XeNetItemEntry>()
            });

            int hv = vm.HeaderVersion;
            vm.ApplyGridStatus(new XeNetGridHeader { GridId = 8, Status = XeNetworkStatus.Offline });
            Assert.Equal(hv, vm.HeaderVersion);
            Assert.Equal(XeNetworkStatus.Online, vm.Header.Status);

            vm.ApplyGridStatus(new XeNetGridHeader { GridId = 7, Status = XeNetworkStatus.NoPower, BandwidthUsed = 5, BandwidthMax = 8 });
            Assert.Equal(hv + 1, vm.HeaderVersion);
            Assert.Equal(XeNetworkStatus.NoPower, vm.Header.Status);
            Assert.Equal(5, vm.Header.BandwidthUsed);
        }

        [Fact]
        public void ResetAllSessions_PreserveMap_KeepsSessionReferenceAliveForSnapshots()
        {
            var captured = TerminalViewModel.GetOrCreate(42);
            captured.ApplySnapshot(new XeNetTerminalSnapshot
            {
                TerminalId = 42,
                Header = new XeNetGridHeader { GridId = 3, Status = XeNetworkStatus.Online, BandwidthUsed = 1, BandwidthMax = 16 },
                Entries = new[] { MakeEntry("steel", usable: 5) }
            });
            Assert.True(captured.HasReceivedServerHeader);

            TerminalViewModel.ResetAllSessions(clearSessionMap: false);

            var afterReset = TerminalViewModel.GetOrCreate(42);
            Assert.Same(captured, afterReset);
            Assert.Equal((ushort)42, captured.ActiveTerminalId);
            Assert.False(captured.HasReceivedServerHeader);
            Assert.Equal((ushort)0, TerminalViewModel.CurrentActiveTerminalId);

            afterReset.ApplySnapshot(new XeNetTerminalSnapshot
            {
                TerminalId = 42,
                Header = new XeNetGridHeader { GridId = 9, Status = XeNetworkStatus.Online, BandwidthUsed = 2, BandwidthMax = 32 },
                Entries = new[] { MakeEntry("iron", usable: 8) }
            });
            Assert.True(captured.HasReceivedServerHeader);
            Assert.Equal(9, captured.Header.GridId);
            Assert.Equal(32, captured.Header.BandwidthMax);
            Assert.True(captured.TryGetCountsForIdentifier("iron".ToIdentifier(), out int ironTotal, out _));
            Assert.Equal(8, ironTotal);
        }

        [Fact]
        public void ResetAllSessions_ClearMap_DetachesSessionsForRoundEnd()
        {
            var before = TerminalViewModel.GetOrCreate(43);
            TerminalViewModel.ResetAllSessions(clearSessionMap: true);
            var after = TerminalViewModel.GetOrCreate(43);
            Assert.NotSame(before, after);
        }
    }
}
#endif
