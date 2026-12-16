using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class SecurityAndConcurrencyTests
    {
        [Fact]
        public void PendingSpawnTracker_AccumulatesSameTickSpam_Releases_AndExpiresOnTtl()
        {
            var tracker = new XePendingSpawnTracker();
            var steel = new Identifier("steel");
            var shotgun = new Identifier("shotgun");

            // Rapid same-tick clicks from actor 101 must accumulate immediately
            tracker.Reserve(101, steel, 8, now: 10.0, ttlSeconds: 2.0);
            tracker.Reserve(101, steel, 8, now: 10.0, ttlSeconds: 2.0);
            tracker.Reserve(101, shotgun, 1, now: 10.0, ttlSeconds: 2.0);

            Assert.Equal(16, tracker.GetReserved(101, steel, now: 10.5));
            Assert.Equal(1, tracker.GetReserved(101, shotgun, now: 10.5));
            Assert.Equal(17, tracker.GetTotalReservedForActor(101, now: 10.5));
            Assert.Equal(0, tracker.GetTotalReservedForActor(202, now: 10.5));

            // Releasing completed spawn decrements cleanly
            tracker.Release(101, steel, 8);
            Assert.Equal(8, tracker.GetReserved(101, steel, now: 10.5));

            tracker.Release(101, steel, 20); // over-release clamps cleanly to 0
            Assert.Equal(0, tracker.GetReserved(101, steel, now: 10.5));
            Assert.Equal(1, tracker.GetTotalReservedForActor(101, now: 10.5));

            // TTL self-heals stuck reservations after round change or disconnect
            Assert.Equal(0, tracker.GetReserved(101, shotgun, now: 12.1));
            Assert.Equal(0, tracker.GetTotalReservedForActor(101, now: 12.1));

            // Clear resets all entries
            tracker.Reserve(303, steel, 4, now: 15.0);
            tracker.Clear();
            Assert.Equal(0, tracker.GetTotalReservedForActor(303, now: 15.0));
        }

        [Fact]
        public void PermissionGuard_BlocksPrisonersEscortsHandcuffedAndIncapacitated()
        {
            // Healthy crew member can operate terminal
            Assert.True(XePermissionGuard.IsCharacterInteractionEligible(
                isRemoved: false,
                isDead: false,
                isUnconscious: false,
                isIncapacitated: false,
                isHandcuffed: false,
                lockHands: false,
                canInteract: true,
                isPrisoner: false,
                isEscorted: false));

            // Prisoner (even if uncuffed) is blocked
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, false, false, false, false, false, true, isPrisoner: true, isEscorted: false));

            // Escorted passenger / VIP is blocked
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, false, false, false, false, false, true, isPrisoner: false, isEscorted: true));

            // Handcuffed or LockHands or !CanInteract is blocked
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, false, false, false, isHandcuffed: true, false, true, false, false));
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, false, false, false, false, lockHands: true, true, false, false));
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, false, false, false, false, false, canInteract: false, false, false));

            // Dead, unconscious, incapacitated, or removed is blocked
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                true, false, false, false, false, false, true, false, false));
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, true, false, false, false, false, true, false, false));
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, false, true, false, false, false, true, false, false));
            Assert.False(XePermissionGuard.IsCharacterInteractionEligible(
                false, false, false, true, false, false, true, false, false));
        }

        [Fact]
        public void PermissionGuard_EnforcesStrictSubmarineTeamMatch_BlocksFriendlyNpcOnPlayerSub()
        {
            // FriendlyNPC (outpost dwellers, escort passengers, prisoners) MUST NOT access Team1 submarine XE
            Assert.False(XePermissionGuard.IsSameTeamForSubmarineAccess(
                CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1, subIsOutpost: false));

            // Enemy PvP team MUST NOT access Team1 submarine XE
            Assert.False(XePermissionGuard.IsSameTeamForSubmarineAccess(
                CharacterTeamType.Team2, CharacterTeamType.Team1, subIsOutpost: false));

            // Player team MUST NOT access FriendlyNPC outpost
            Assert.False(XePermissionGuard.IsSameTeamForSubmarineAccess(
                CharacterTeamType.Team1, CharacterTeamType.FriendlyNPC, subIsOutpost: true));

            // Same-team crew on their own submarine is allowed
            Assert.True(XePermissionGuard.IsSameTeamForSubmarineAccess(
                CharacterTeamType.Team1, CharacterTeamType.Team1, subIsOutpost: false));

            // Neutral non-outpost wreck/shuttle allows access
            Assert.True(XePermissionGuard.IsSameTeamForSubmarineAccess(
                CharacterTeamType.Team1, CharacterTeamType.None, subIsOutpost: false));
        }

        [Fact]
        public void AiLockedKeysBlob_RoundTripsVariantsSpecialCharsAndQualitiesDeterministically()
        {
            var keys = new[]
            {
                new XeItemKey(new Identifier("revolver"), 3, "load:revolverround+revolverrounddepletedfuel"),
                new XeItemKey(new Identifier("idcard"), 0, "id:Dawn Chapman;VIP|1"),
                new XeItemKey(new Identifier("shotgun"), 2, string.Empty),
                new XeItemKey(new Identifier("smg"), 1, "load:smgmagazine")
            };

            string blob = XeControllerComponent.SerializeAiLockedKeysBlob(keys);
            Assert.False(string.IsNullOrWhiteSpace(blob));

            var parsed = XeControllerComponent.ParseAiLockedKeysBlob(blob);
            Assert.Equal(keys.Length, parsed.Count);
            foreach (var k in keys)
            {
                Assert.Contains(k, parsed);
            }

            // Empty / whitespace blob parses cleanly to empty set
            Assert.Empty(XeControllerComponent.ParseAiLockedKeysBlob(string.Empty));
            Assert.Empty(XeControllerComponent.ParseAiLockedKeysBlob("   "));
        }

        private static string GzipBase64(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(raw, 0, raw.Length);
            }
            return Convert.ToBase64String(ms.ToArray());
        }

        [Fact]
        public void VirtualCellVault_PreservesOrderedToBeIgnored_AndSkipsIgnoredOnlyForAi()
        {
            var key = new XeItemKey(new Identifier("shotgun"), 3, "load:shotgunshell");
            string ignoredXml = "<V xe_ignored=\"1\"><Item identifier=\"shotgun\" condition=\"100\" quality=\"3\"><RangedWeapon /></Item><Sub slot=\"0\"><V><Item identifier=\"shotgunshell\" condition=\"100\" /></V></Sub></V>";
            string normalXml = "<V><Item identifier=\"shotgun\" condition=\"90\" quality=\"3\"><RangedWeapon /></Item><Sub slot=\"0\"><V><Item identifier=\"shotgunshell\" condition=\"100\" /></V></Sub></V>";
            string ignoredB64 = GzipBase64(ignoredXml);
            string normalB64 = GzipBase64(normalXml);

            // Verify metadata inspector parses xe_ignored accurately
            Assert.True(XeVaultSerializer.TryInspectPayloadMetadata(
                ignoredB64, key.Identifier, out _, out bool parsedIgnoredTrue));
            Assert.True(parsedIgnoredTrue);

            Assert.True(XeVaultSerializer.TryInspectPayloadMetadata(
                normalB64, key.Identifier, out _, out bool parsedIgnoredFalse));
            Assert.False(parsedIgnoredFalse);

            var store = new XeVirtualCellStore(maxBytes: 4096, maxTypes: 63, isArmoryCell: true);
            Assert.True(store.TryInsertVault(new XeVaultRecord(
                key, conditionPercentage: 100f, subItemCount: 1, payloadBase64: ignoredB64, isIgnoredByAi: true)));
            Assert.True(store.TryInsertVault(new XeVaultRecord(
                key, conditionPercentage: 90f, subItemCount: 1, payloadBase64: normalB64, isIgnoredByAi: false)));

            // Round-trip through cell serialization to confirm xe_ignored survives save/load
            string serialized = store.Serialize();
            var reloaded = new XeVirtualCellStore(maxBytes: 4096, maxTypes: 63, isArmoryCell: true);
            reloaded.Deserialize(serialized);

            // Player sees both (highest condition 100% first); AI sees only the non-ignored 90% copy
            var playerOrder = reloaded.PeekVaultExtractOrder(key, skipIgnoredByAi: false);
            var aiOrder = reloaded.PeekVaultExtractOrder(key, skipIgnoredByAi: true);
            Assert.Equal(2, playerOrder.Count);
            Assert.Single(aiOrder);
            Assert.Equal(90f, aiOrder[0].ConditionPercentage, precision: 1);

            // AI extraction skips the 100% ignored copy and takes the 90% non-ignored copy
            Assert.True(reloaded.TryExtractVault(key, out var aiPicked, skipIgnoredByAi: true));
            Assert.False(aiPicked.IsIgnoredByAi);
            Assert.Equal(90f, aiPicked.ConditionPercentage, precision: 1);

            // With only the ignored copy left, AI extraction returns false
            Assert.False(reloaded.TryExtractVault(key, out _, skipIgnoredByAi: true));

            // Player extraction can still retrieve the ignored copy with IsIgnoredByAi preserved
            Assert.True(reloaded.TryExtractVault(key, out var playerPicked, skipIgnoredByAi: false));
            Assert.True(playerPicked.IsIgnoredByAi);
            Assert.Equal(100f, playerPicked.ConditionPercentage, precision: 1);
        }

        [Fact]
        public void VaultRestore_RejectsOversizedGzipPayload_AndEnforcesRecursionDepthLimit()
        {
            // 1. GZip decompression cap (MaxDecompressedXmlBytes = 4 MiB)
            string oversizedPayload = GzipBase64(new string('A', (4 * 1024 * 1024) + 1024));
            var key = new XeItemKey(new Identifier("wrench"), 0);
            var oversizedRecord = new XeVaultRecord(key, conditionPercentage: 100f, subItemCount: 0, payloadBase64: oversizedPayload);

            Assert.Throws<InvalidDataException>(() =>
                XeVaultSerializer.Restore(oversizedRecord, targetSubmarine: null, fallbackWorldPos: Microsoft.Xna.Framework.Vector2.Zero));

            // Also verify TryInspectPayloadMetadata / ExtractSubItemCounts handle oversized GZip payloads gracefully (return false / null)
            Assert.False(XeVaultSerializer.TryInspectPayloadMetadata(oversizedPayload, key.Identifier, out _, out _));
            Assert.Null(XeVaultSerializer.ExtractSubItemCounts(oversizedPayload));

            // 2. Recursion depth guard (MaxRestoreRecursionDepth = MaxContainerNestingDepth + 2 = 4)
            var restoreNode = typeof(XeVaultSerializer).GetMethod(
                "RestoreNode",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(restoreNode);

            var validNode = System.Xml.Linq.XElement.Parse("<V><Item identifier=\"wrench\" /></V>");
            object? tooDeep = restoreNode!.Invoke(null, new object?[]
            {
                validNode,
                null,
                Microsoft.Xna.Framework.Vector2.Zero,
                null,
                -1,
                5
            });
            Assert.Null(tooDeep);
        }
    }
}
