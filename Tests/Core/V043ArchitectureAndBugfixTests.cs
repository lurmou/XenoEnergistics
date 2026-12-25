using Barotrauma;
using XenoEnergistics.Compat;
using XenoEnergistics.Display;
using XenoEnergistics.Protocol;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public class V043ArchitectureAndBugfixTests
    {
        [Fact]
        public void EvaluatePickupOutItemPolicy_NeverAllowsSimultaneousReclaimAndRestock()
        {
            bool[] bools = { false, true };
            foreach (bool hasQuota in bools)
            foreach (bool inQuota in bools)
            foreach (bool hasFilter in bools)
            foreach (bool matchesFilter in bools)
            foreach (bool reclaimUnlisted in bools)
            {
                var p = XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                    hasQuota, inQuota, hasFilter, matchesFilter, reclaimUnlisted);
                Assert.False(p.CanReclaimAsUnlisted && p.CanRestock,
                    $"Ping-pong violated for hasQuota={hasQuota}, inQuota={inQuota}, hasFilter={hasFilter}, matchesFilter={matchesFilter}, reclaimUnlisted={reclaimUnlisted}");
            }
        }

        [Fact]
        public void EvaluatePickupOutItemPolicy_MedicalCabinetWithEmptyQuotaAndReclaimUnlisted_KeepsMatchingMedical()
        {
            var matched = XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                hasQuota: false,
                inQuota: false,
                hasFilter: true,
                matchesFilter: true,
                reclaimUnlisted: true);
            Assert.True(matched.IsListed);
            Assert.False(matched.CanReclaimAsUnlisted);
            Assert.True(matched.CanRestock);

            var junk = XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                hasQuota: false,
                inQuota: false,
                hasFilter: true,
                matchesFilter: false,
                reclaimUnlisted: true);
            Assert.False(junk.IsListed);
            Assert.True(junk.CanReclaimAsUnlisted);
            Assert.False(junk.CanRestock);
        }

        [Fact]
        public void EvaluatePickupOutItemPolicy_WithQuota_FollowsQuotaStrictly()
        {
            var listed = XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                hasQuota: true, inQuota: true, hasFilter: true, matchesFilter: false, reclaimUnlisted: true);
            Assert.True(listed.IsListed);
            Assert.False(listed.CanReclaimAsUnlisted);
            Assert.True(listed.CanRestock);

            var unlisted = XeContainerLogicalStock.EvaluatePickupOutItemPolicy(
                hasQuota: true, inQuota: false, hasFilter: true, matchesFilter: true, reclaimUnlisted: true);
            Assert.False(unlisted.IsListed);
            Assert.True(unlisted.CanReclaimAsUnlisted);
            Assert.False(unlisted.CanRestock);
        }

        [Fact]
        public void XeNetProtocol_SchemaVersion_IsDeterministicAndNonZero()
        {
            uint v1 = XeNetProtocol.SchemaVersion;
            uint v2 = XeNetProtocol.ComputeSchemaVersion();
            Assert.NotEqual(0u, v1);
            Assert.Equal(v1, v2);
        }

        [Fact]
        public void XeHudLayoutCore_ToastAnchor_BackwardCompatibleAndRoundTrips()
        {
            // Legacy JSON missing toastAnchor / toastOffsetX / toastOffsetY falls back to BottomRight (22, 26).
            var legacy = XeHudLayoutCore.Deserialize("{\"version\":1,\"enabled\":true,\"cards\":[]}");
            Assert.Equal(XeHudAnchor.BottomRight, legacy.ToastAnchor);
            Assert.Equal(22f, legacy.ToastOffsetX);
            Assert.Equal(26f, legacy.ToastOffsetY);

            // Dragging into top-left quadrant switches anchor cleanly and survives serialize/deserialize.
            XeHudLayoutCore.UpdateToastAnchorFromScreenRect(legacy, 32f, 44f, 320f, 56f, 1920, 1080);
            Assert.Equal(XeHudAnchor.TopLeft, legacy.ToastAnchor);
            Assert.Equal(32f, legacy.ToastOffsetX);
            Assert.Equal(44f, legacy.ToastOffsetY);

            var roundTripped = XeHudLayoutCore.Deserialize(XeHudLayoutCore.Serialize(legacy));
            Assert.Equal(XeHudAnchor.TopLeft, roundTripped.ToastAnchor);
            Assert.Equal(32f, roundTripped.ToastOffsetX);
            Assert.Equal(44f, roundTripped.ToastOffsetY);

            var rect = XeHudLayoutCore.ResolveToastRect(roundTripped, 320f, 56f, 1280, 720);
            Assert.Equal(32f, rect.X);
            Assert.Equal(44f, rect.Y);
        }
    }
}
