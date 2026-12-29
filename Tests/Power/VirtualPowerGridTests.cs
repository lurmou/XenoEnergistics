using XenoEnergistics.Power;
using Xunit;

namespace XenoEnergistics.Tests.Power
{
    public sealed class VirtualPowerGridTests
    {
        [Fact]
        public void ComputeAutoGridTier_RanksReactorWithJbHighest()
        {
            Assert.Equal(3, XeVirtualPowerGridService.ComputeAutoGridTier(hasReactor: true, subJbCount: 1, totalConnectionCount: 2));
            Assert.Equal(2, XeVirtualPowerGridService.ComputeAutoGridTier(hasReactor: false, subJbCount: 2, totalConnectionCount: 5));
            Assert.Equal(1, XeVirtualPowerGridService.ComputeAutoGridTier(hasReactor: true, subJbCount: 0, totalConnectionCount: 2));
        }

        [Fact]
        public void ComputeAutoGridTier_ExcludesLoneReactorAndRelayOrBatteryOnly()
        {
            Assert.Equal(0, XeVirtualPowerGridService.ComputeAutoGridTier(hasReactor: true, subJbCount: 0, totalConnectionCount: 1));
            Assert.Equal(0, XeVirtualPowerGridService.ComputeAutoGridTier(hasReactor: false, subJbCount: 0, totalConnectionCount: 6));
        }

        [Fact]
        public void IsBetterAutoGridCandidate_UsesDeterministicTieBreakers()
        {
            // Higher tier wins over more JBs
            Assert.True(XeVirtualPowerGridService.IsBetterAutoGridCandidate(
                candTier: 3, candJbCount: 1, candConnCount: 2, candAnchorId: 900,
                bestTier: 2, bestJbCount: 8, bestConnCount: 30, bestAnchorId: 10));

            // Equal tier: more JBs wins
            Assert.True(XeVirtualPowerGridService.IsBetterAutoGridCandidate(
                candTier: 3, candJbCount: 4, candConnCount: 10, candAnchorId: 900,
                bestTier: 3, bestJbCount: 3, bestConnCount: 20, bestAnchorId: 10));

            // Equal tier + JBs: more connections wins
            Assert.True(XeVirtualPowerGridService.IsBetterAutoGridCandidate(
                candTier: 2, candJbCount: 2, candConnCount: 12, candAnchorId: 900,
                bestTier: 2, bestJbCount: 2, bestConnCount: 8, bestAnchorId: 10));

            // Equal tier + JBs + connections: lower EntityId wins deterministically
            Assert.True(XeVirtualPowerGridService.IsBetterAutoGridCandidate(
                candTier: 3, candJbCount: 2, candConnCount: 10, candAnchorId: 42,
                bestTier: 3, bestJbCount: 2, bestConnCount: 10, bestAnchorId: 99));
            Assert.False(XeVirtualPowerGridService.IsBetterAutoGridCandidate(
                candTier: 3, candJbCount: 2, candConnCount: 10, candAnchorId: 99,
                bestTier: 3, bestJbCount: 2, bestConnCount: 10, bestAnchorId: 42));

            // Tier 0 is never chosen for Auto Main Grid
            Assert.False(XeVirtualPowerGridService.IsBetterAutoGridCandidate(
                candTier: 0, candJbCount: 0, candConnCount: 10, candAnchorId: 1,
                bestTier: 0, bestJbCount: 0, bestConnCount: 0, bestAnchorId: 0));
            Assert.True(XeVirtualPowerGridService.IsBetterAutoGridCandidate(
                candTier: 1, candJbCount: 0, candConnCount: 2, candAnchorId: 50,
                bestTier: 0, bestJbCount: 0, bestConnCount: 0, bestAnchorId: 0));
        }
    }
}
