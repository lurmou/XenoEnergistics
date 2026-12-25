using System;
using Barotrauma;
using XenoEnergistics.Core;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public class ArchitectureTokensTests
    {
        [Fact]
        public void XeCallerContext_ForSystem_RequiresNonEmptyReason()
        {
            Assert.Throws<ArgumentException>(() => XeCallerContext.ForSystem(""));
            Assert.Throws<ArgumentException>(() => XeCallerContext.ForSystem("   "));

            var sys = XeCallerContext.ForSystem("bus-rebalance", CharacterTeamType.Team1);
            Assert.True(sys.IsSystem);
            Assert.True(sys.IsValid);
            Assert.Null(sys.Actor);
            Assert.Equal((ushort)0, sys.SourceTerminalId);
            Assert.Equal(CharacterTeamType.Team1, sys.TeamId);
            Assert.Equal("bus-rebalance", sys.SystemReason);
        }

        [Fact]
        public void XeCallerContext_TryCreateForPlayer_RejectsNullActor()
        {
            bool ok = XeCallerContext.TryCreateForPlayer(null, sourceTerminalId: 42, out var ctx, out var fail);
            Assert.False(ok);
            Assert.False(ctx.IsValid);
            Assert.False(fail.Success);
            Assert.Equal(XeResultCode.CharacterIncapacitated, fail.Code);
        }

        [Fact]
        public void XeGridAnchor_FromSubmarine_NullIsInvalid()
        {
            var anchor = XeGridAnchor.FromSubmarine(null, CharacterTeamType.Team2);
            Assert.False(anchor.IsValid);
            Assert.Equal(0, anchor.SubmarineId);
        }

        [Fact]
        public void XeGridAnchor_SelectPreferredSubmarine_AllNullReturnsNull()
        {
            Assert.Null(XeGridAnchor.SelectPreferredSubmarine(null, null, terminalSubIsPlayerManaged: false, null));
        }
    }
}
