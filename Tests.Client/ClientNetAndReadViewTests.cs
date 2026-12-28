#if CLIENT
using System.Collections.Generic;
using XenoEnergistics.Net;
using Xunit;

namespace XenoEnergistics.ClientTests
{
    public sealed class ClientNetAndReadViewTests
    {
        [Fact]
        public void PendingEntityBuffer_Store_TryTake_And_IgnoreZeroId()
        {
            var buf = new PendingEntityBuffer<string>(maxEntries: 4, ttlSeconds: 5.0);
            buf.Store(0, "ignored", nowSeconds: 10.0);
            Assert.Equal(0, buf.Count);

            buf.Store(42, "payload-42", nowSeconds: 10.0);
            Assert.Equal(1, buf.Count);

            Assert.True(buf.TryTake(42, nowSeconds: 12.0, out string taken));
            Assert.Equal("payload-42", taken);
            Assert.Equal(0, buf.Count);
            Assert.False(buf.TryTake(42, nowSeconds: 12.5, out _));
        }

        [Fact]
        public void PendingEntityBuffer_ExpiresStaleEntries_And_EnforcesCap()
        {
            var buf = new PendingEntityBuffer<int>(maxEntries: 2, ttlSeconds: 2.0);
            buf.Store(1, 100, nowSeconds: 0.0);
            buf.Store(2, 200, nowSeconds: 0.0);
            // At t=1 neither is expired, so entity 3 is dropped by cap
            buf.Store(3, 300, nowSeconds: 1.0);
            Assert.Equal(2, buf.Count);
            Assert.False(buf.TryTake(3, nowSeconds: 1.5, out _));

            // At t=3 entity 1 and 2 are expired, so entity 4 evicts them and inserts cleanly
            buf.Store(4, 400, nowSeconds: 3.0);
            Assert.Equal(1, buf.Count);
            Assert.True(buf.TryTake(4, nowSeconds: 3.5, out int val));
            Assert.Equal(400, val);
        }

        [Fact]
        public void PendingEntityBuffer_FlushReady_AppliesReady_ExpiresOld_And_KeepsPending()
        {
            var buf = new PendingEntityBuffer<string>(maxEntries: 8, ttlSeconds: 3.0);
            buf.Store(10, "ready", nowSeconds: 0.0);
            buf.Store(20, "wait", nowSeconds: 1.0);
            buf.Store(30, "old", nowSeconds: 0.0);

            var applied = new List<(ushort Id, string Val)>();
            var expired = new List<(ushort Id, string Val)>();

            buf.FlushReady(
                nowSeconds: 2.0,
                tryApply: (id, val) =>
                {
                    if (id == 10)
                    {
                        applied.Add((id, val));
                        return true;
                    }
                    return false;
                },
                onExpired: (id, val) => expired.Add((id, val)));

            Assert.Single(applied);
            Assert.Equal((ushort)10, applied[0].Id);
            Assert.Empty(expired);
            Assert.Equal(2, buf.Count);

            buf.FlushReady(
                nowSeconds: 3.5,
                tryApply: (_, _) => false,
                onExpired: (id, val) => expired.Add((id, val)));

            Assert.Single(expired);
            Assert.Equal((ushort)30, expired[0].Id);
            Assert.Equal(1, buf.Count);
        }

        [Fact]
        public void XeReadView_ReturnsSafeDefaults_ForZeroIds()
        {
            var view = XeReadView.Current;
            Assert.False(view.IsContainerManaged(0));
            Assert.False(view.TryGetBusConfig(0, out _));
            Assert.False(view.TryGetControllerConfig(0, out _));
            Assert.False(view.TryGetGridHeader(0, out _));
            Assert.False(view.TryGetTerminalPreset(0, out _, out _));
            Assert.Equal(0, view.GetDisplayConfigVersion(0));
        }
    }
}
#endif
