using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public sealed class V045AuditRegressionTests
    {
        [Fact]
        public void VirtualCellStore_CorruptPrefixOrBase64OrVersion_PreservesRawReadOnly()
        {
            var cases = new[]
            {
                "UNKNOWN:abcdef",
                "v3:!!!not-valid-base64!!!",
                BuildV3WithVersionByte(version: 99)
            };

            foreach (string raw in cases)
            {
                var store = new XeVirtualCellStore();
                store.Configure(maxBytes: 4096, maxTypes: 63, bytesPerType: 8);
                store.Deserialize(raw);

                Assert.Equal(raw, store.Serialize());
                Assert.False(store.TryInsert(new XeItemKey(new Identifier("steel"), 0), 100f));
            }
        }

        private static string BuildV3WithVersionByte(byte version)
        {
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.WriteByte(version);
            }
            return "v3:" + Convert.ToBase64String(ms.ToArray());
        }

        [Fact]
        public void VirtualCellStore_EstimatedV3PayloadCap_Enforces56MBBudget()
        {
            var store = new XeVirtualCellStore();
            store.Configure(maxBytes: 64 * 1024, maxTypes: 63, bytesPerType: 8, isArmoryCell: true);

            Assert.True(store.CanFitEstimatedV3Payload("AAAA"));
            Assert.False(store.CanFitEstimatedV3Payload(new string('A', 56 * 1024 * 1024)));
        }

        [Fact]
        public void VirtualCellStore_TryConsumeForMission_SkipsNestedAndIgnoredVaultAndRespectsKeyPredicate()
        {
            // L1 cell checks per-key predicate across qualities
            var l1Store = new XeVirtualCellStore();
            l1Store.Configure(maxBytes: 4096, maxTypes: 63, bytesPerType: 8, isArmoryCell: false);

            var ironQ0 = new XeItemKey(new Identifier("iron"), 0);
            var ironQ1 = new XeItemKey(new Identifier("iron"), 1);
            Assert.True(l1Store.TryInsert(ironQ0, 100f));
            Assert.True(l1Store.TryInsert(ironQ1, 100f));

            // Only allow quality != 0
            Assert.Equal(1, l1Store.CountTotalItemsForIdentifier(new Identifier("iron"), includeNestedVault: false, isKeyAllowed: k => k.Quality != 0));
            Assert.Equal(1, l1Store.TryConsumeForMission(new Identifier("iron"), 2, isKeyAllowed: k => k.Quality != 0));
            Assert.Equal(1, l1Store.CountTotalItemsForIdentifier(new Identifier("iron"), includeNestedVault: false));

            // Armory/vault fallback must skip SubItemCount > 0 and IsIgnoredByAi records
            var vaultStore = new XeVirtualCellStore();
            vaultStore.Configure(maxBytes: 4096, maxTypes: 63, bytesPerType: 8, isArmoryCell: true);

            var crateKey = new XeItemKey(new Identifier("metalcrate"), 0);
            var nestedRecord = new XeVaultRecord(crateKey, 100f, subItemCount: 1, payloadBase64: "AAAA", isIgnoredByAi: false);
            var ignoredRecord = new XeVaultRecord(crateKey, 100f, subItemCount: 0, payloadBase64: "BBBB", isIgnoredByAi: true);
            var cleanRecord = new XeVaultRecord(crateKey, 100f, subItemCount: 0, payloadBase64: "CCCC", isIgnoredByAi: false);
            Assert.True(vaultStore.TryInsertVault(nestedRecord));
            Assert.True(vaultStore.TryInsertVault(ignoredRecord));
            Assert.True(vaultStore.TryInsertVault(cleanRecord));

            Assert.Equal(1, vaultStore.TryConsumeForMission(new Identifier("metalcrate"), 3));
            Assert.Equal(2, vaultStore.VaultItemCount);
        }

        [Fact]
        public void MaxExtractBatch_IsBoundedTo128()
        {
            Assert.Equal(128, XeStorageService.MaxExtractBatch);
        }

        [Fact]
        public void JsonCodecs_CorruptAndOversizedInputs_ReturnFalseWithoutThrowing()
        {
            Assert.False(XeCabinetRuleCodec.TryDeserializeEntries("{bad json", out _));
            Assert.False(XeCabinetRuleCodec.TryDeserializeEntries(new string('x', XeCabinetRuleCodec.MaxSerializedLength + 1), out _));

            Assert.False(XeDisplayConfigCodec.TryDeserialize("{bad json", out _));
            Assert.False(XeDisplayConfigCodec.TryDeserialize(new string('x', XeDisplayConfigCodec.MaxSerializedLength + 1), out _));

            Assert.False(XeVanillaDisplayCodec.TryDeserializeList("{bad json", out _));
            Assert.False(XeVanillaDisplayCodec.TryDeserializeList(new string('x', XeVanillaDisplayCodec.MaxListSerializedLength + 1), out _));

            Assert.False(XeWirelessPowerGridService.TryDeserializeEntries("{bad json", out _));
            Assert.False(XeWirelessPowerGridService.TryDeserializeEntries(new string('x', XeWirelessPowerGridService.MaxSerializedLength + 1), out _));
        }

        [Fact]
        public void ParseAiLockedKeysBlob_SkipsMalformedEntriesAndKeepsValidSiblings()
        {
            var parsed = XeControllerComponent.ParseAiLockedKeysBlob("steel|0;badq|notanint;copper|2|var%20a;bad%ZZ|0");
            Assert.Contains(new XeItemKey(new Identifier("steel"), 0), parsed);
            Assert.Contains(new XeItemKey(new Identifier("copper"), 2, "var a"), parsed);
            Assert.DoesNotContain(parsed, k => k.Identifier.Value == "badq");
        }

        [Fact]
        public void HudLayoutCore_OversizedAndNonFiniteValues_SanitizeSafely()
        {
            var fallback = XeHudLayoutCore.Deserialize(new string(' ', 4) + new string('a', XeHudLayoutCore.MaxSerializedLength + 1));
            Assert.NotNull(fallback);
            Assert.True(fallback.Cards.Count > 0);

            var nasty = new XeHudCardConfig
            {
                Id = "nasty",
                Kind = XeHudCardKind.StockList,
                Width = float.NaN,
                Height = -50f,
                OffsetX = float.PositiveInfinity,
                OffsetY = float.NegativeInfinity,
                BgAlpha = float.NaN
            };
            var clone = nasty.Clone();
            Assert.True(float.IsFinite(clone.Width) && clone.Width > 0f);
            Assert.True(float.IsFinite(clone.Height) && clone.Height > 0f);
            Assert.True(float.IsFinite(clone.OffsetX));
            Assert.True(float.IsFinite(clone.OffsetY));
            Assert.True(float.IsFinite(clone.BgAlpha));

            var rect = XeHudLayoutCore.ResolveScreenRect(nasty, 1280, 720);
            Assert.True(float.IsFinite(rect.X) && float.IsFinite(rect.Y) && rect.Width > 0f && rect.Height > 0f);

            var toast = XeHudLayoutCore.ResolveToastRect(null, float.NaN, -10f, 1280, 720);
            Assert.True(float.IsFinite(toast.X) && float.IsFinite(toast.Y) && toast.Width > 0f && toast.Height > 0f);

            XeHudLayoutCore.SnapRectToGridAndPeers(
                "nasty", float.NaN, float.PositiveInfinity, -10f, float.NaN,
                Array.Empty<XeHudCardConfig>(), 1280, 720, true, 8,
                out float sx, out float sy);
            Assert.True(float.IsFinite(sx) && float.IsFinite(sy));
        }

        [Fact]
        public void XeNetProtocol_SchemaVersionDeterministic_AndAllStructArraysExplicitlyBounded()
        {
            uint v1 = XeNetProtocol.ComputeSchemaVersion();
            uint v2 = XeNetProtocol.ComputeSchemaVersion();
            Assert.NotEqual(0u, v1);
            Assert.Equal(v1, v2);
            Assert.Equal(v1, XeNetProtocol.SchemaVersion);

            var asm = typeof(XeNetProtocol).Assembly;
            foreach (var t in asm.GetTypes())
            {
                if (!t.IsValueType || !t.IsPublic ||
                    !string.Equals(t.Namespace, "XenoEnergistics.Protocol", StringComparison.Ordinal) ||
                    !typeof(INetSerializableStruct).IsAssignableFrom(t))
                {
                    continue;
                }

                foreach (var field in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!field.FieldType.IsArray) { continue; }
                    var attr = field.GetCustomAttribute<NetworkSerialize>();
                    Assert.NotNull(attr);
                    Assert.True(attr!.ArrayMaxSize > 0 && attr.ArrayMaxSize < 65535,
                        $"{t.Name}.{field.Name} must specify explicit ArrayMaxSize < 65535 (actual={attr.ArrayMaxSize})");
                }
            }
        }

        private sealed class SlotStackManager { }
        private sealed class UnrelatedThirdPartyComponent { }

        private sealed class TestJsonEntry
        {
            public string? Name { get; set; }
            public int Value { get; set; }
        }

        [Fact]
        public void EntityAnchor_TryFromNullable_AndMirroredDistanceMath()
        {
            Assert.False(XeEntityAnchor.TryFromNullable("", "Dugong", 10f, 20f, out _));
            Assert.False(XeEntityAnchor.TryFromNullable("steelcabinet", "Dugong", float.NaN, 20f, out _));
            Assert.True(XeEntityAnchor.TryFromNullable("steelcabinet", " Dugong ", 100f, -20f, out var anchor));
            Assert.Equal("Dugong", anchor.SubName);

            Assert.True(XeEntityAnchor.TryComputeDistanceSq(100f, 50f, 104f, 53f, out float d1, maxDistancePx: 16f, allowMirroredX: false));
            Assert.Equal(25f, d1, precision: 3);

            // Mirrored X match (e.g. flipped shuttle/sub coordinate)
            Assert.True(XeEntityAnchor.TryComputeDistanceSq(100f, 50f, -100f, 50f, out float dMirror, maxDistancePx: 16f, allowMirroredX: true));
            Assert.Equal(0f, dMirror, precision: 3);
            Assert.False(XeEntityAnchor.TryComputeDistanceSq(100f, 50f, -100f, 50f, out _, maxDistancePx: 16f, allowMirroredX: false));

            // Out of range and non-finite inputs
            Assert.False(XeEntityAnchor.TryComputeDistanceSq(100f, 50f, 140f, 50f, out _, maxDistancePx: 16f));
            Assert.False(XeEntityAnchor.TryComputeDistanceSq(float.PositiveInfinity, 50f, 100f, 50f, out _, maxDistancePx: 16f));
        }

        [Fact]
        public void PersistentJson_TryDeserializeArray_HandlesEmptyPartialAllInvalidAndCorrupt()
        {
            Assert.True(XePersistentJson.TryDeserializeArray<TestJsonEntry>("[]", 1024, out var empty));
            Assert.Empty(empty);

            Assert.True(XePersistentJson.TryDeserializeArray<TestJsonEntry>("[{\"name\":\"ok\",\"value\":1},{\"name\":\"bad\",\"value\":-1}]", 1024, out var partial, e => e.Value > 0));
            Assert.Single(partial);
            Assert.Equal("ok", partial[0].Name);

            // Non-empty array whose every element fails validation must return false so caller preserves raw blob
            Assert.False(XePersistentJson.TryDeserializeArray<TestJsonEntry>("[{\"name\":\"bad\",\"value\":-1}]", 1024, out var allBad, e => e.Value > 0));
            Assert.Empty(allBad);

            Assert.False(XePersistentJson.TryDeserializeArray<TestJsonEntry>("{\"not\":\"anarray\"}", 1024, out _));
            Assert.False(XePersistentJson.TryDeserializeArray<TestJsonEntry>("[broken", 1024, out _));
            Assert.False(XePersistentJson.TryDeserializeArray<TestJsonEntry>("[]", 1, out _));
        }

        [Fact]
        public void InventorySnapshot_NestedLeasesAreDistinct_AndReuseAfterDispose()
        {
            XeInventorySnapshot.ClearPool();
            List<Item> firstRef;
            using (var outer = XeInventorySnapshot.SnapshotAll(null))
            using (var inner = XeInventorySnapshot.SnapshotAll(null))
            {
                Assert.NotSame(outer.Items, inner.Items);
                firstRef = outer.Items; // LIFO: inner disposes first, outer disposes last (top of pool)
            }
            using (var reused = XeInventorySnapshot.SnapshotAll(null))
            {
                Assert.Same(firstRef, reused.Items);
            }
        }

        [Fact]
        public void ExternalStorageRegistry_IsAdaptedHostComponent_MatchesOnlyAdaptedTypes()
        {
            Assert.True(XeExternalStorageRegistry.IsAdaptedHostComponent(typeof(SlotStackManager)));
            Assert.False(XeExternalStorageRegistry.IsAdaptedHostComponent(typeof(UnrelatedThirdPartyComponent)));
            Assert.False(XeExternalStorageRegistry.IsAdaptedHostComponent(null));
        }

        [Fact]
        public void ComponentSaveableProperties_AlwaysUseInstanceValues_ExceptEnergyCellSpecs()
        {
            var whitelist = new HashSet<(string TypeName, string PropName)>
            {
                ("XeEnergyCellComponent", "CapacityWMin"),
                ("XeEnergyCellComponent", "MaxTransferWatts"),
                ("XeEnergyCellComponent", "MaxChargeWatts")
            };

            var asm = typeof(XeControllerComponent).Assembly;
            int checkedCount = 0;
            foreach (var type in asm.GetTypes())
            {
                if (!typeof(ItemComponent).IsAssignableFrom(type) || type.Namespace == null ||
                    !type.Namespace.StartsWith("Barotrauma.Items.Components", StringComparison.Ordinal))
                {
                    continue;
                }
                if (!type.Name.StartsWith("Xe", StringComparison.Ordinal)) { continue; }

                foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    var ser = prop.GetCustomAttribute<Serialize>();
                    if (ser == null || ser.IsSaveable != IsPropertySaveable.Yes) { continue; }
                    checkedCount++;
                    if (whitelist.Contains((type.Name, prop.Name))) { continue; }
                    Assert.True(ser.AlwaysUseInstanceValues, $"{type.Name}.{prop.Name} must set alwaysUseInstanceValues: true");
                }
            }
            Assert.True(checkedCount > 10, $"Expected >10 saveable XE properties, found {checkedCount}");
        }

        [Fact]
        public void SafeClamp_HandlesInvertedBoundsAndNonFiniteValues()
        {
            Assert.Equal(300, XeMath.SafeClamp(100, 300, 100));
            Assert.Equal(300, XeMath.SafeClamp(200, 300, 299));
            Assert.Equal(50, XeMath.SafeClamp(50, 0, 100));
            Assert.Equal(10f, XeMath.SafeClamp(float.NaN, 10f, 20f));
            Assert.Equal(10f, XeMath.SafeClamp(float.PositiveInfinity, 10f, 20f));
            Assert.Equal(10f, XeMath.SafeClamp(15f, 10f, 5f));
            Assert.Equal(15f, XeMath.SafeClamp(15f, 10f, 20f));
        }

        [Fact]
        public void RelocatorVanillaLinks_RoundTripRemapAndCorruptPreservation()
        {
            var links = new List<XePackedVanillaLink>
            {
                new()
                {
                    EntityId = 42,
                    Outgoing = true,
                    Incoming = true,
                    PrefabId = "fabricator",
                    SubName = "Dugong",
                    LocalX = 120f,
                    LocalY = float.NaN,
                    DisplayName = "Fabricator"
                },
                new()
                {
                    EntityId = 55,
                    Outgoing = false,
                    Incoming = true,
                    PrefabId = "deconstructor",
                    SubName = "Dugong",
                    LocalX = -80f,
                    LocalY = 20f
                }
            };

            string json = XeFixtureRelocatorService.SerializeVanillaLinks(links);
            Assert.NotEmpty(json);
            Assert.True(XeFixtureRelocatorService.TryDeserializeVanillaLinks(json, out var parsed));
            Assert.Equal(2, parsed.Count);
            Assert.Null(parsed[0].LocalY); // non-finite sanitized to null

            // Remap: 42 -> 142, 55 -> 0 (keeps anchor!)
            string remappedJson = XeFixtureRelocatorService.RemapSerializedVanillaLinks(json, id => id == 42 ? (ushort)142 : (ushort)0);
            Assert.True(XeFixtureRelocatorService.TryDeserializeVanillaLinks(remappedJson, out var remapped));
            Assert.Equal(2, remapped.Count);
            Assert.Equal(142, remapped[0].EntityId);
            Assert.Equal(0, remapped[1].EntityId);
            Assert.Equal("deconstructor", remapped[1].PrefabId);
            Assert.Equal(-80f, remapped[1].LocalX);

            // Corrupt raw blob preserved verbatim
            const string corrupt = "{broken_links_json";
            Assert.False(XeFixtureRelocatorService.TryDeserializeVanillaLinks(corrupt, out _));
            Assert.Equal(corrupt, XeFixtureRelocatorService.RemapSerializedVanillaLinks(corrupt, _ => 99));
        }

        [Fact]
        public void AshnakReportA_SnapshotCollection_ResistsMidScanMutation()
        {
            var source = new List<Item> { null!, null! };
            using var lease = XeInventorySnapshot.SnapshotCollection(source);
            source.Add(null!);
            source.Clear();
            // Lease must iterate safely even after source list was mutated concurrently.
            int seen = 0;
            for (int i = 0; i < lease.Count; i++) { seen++; }
            Assert.Equal(0, seen);
        }

        [Fact]
        public async System.Threading.Tasks.Task AshnakReportA_ItemRemovalBlocked_WhenNotRunningOrOffMainThread()
        {
            // No active running GameSession in unit test host -> RoundSummary / post-EndRound window must be blocked.
            Assert.True(XeRuntime.IsItemRemovalBlocked());

            bool blockedOnWorker = await System.Threading.Tasks.Task.Run(() => XeRuntime.IsItemRemovalBlocked());
            Assert.True(blockedOnWorker);
        }

        [Fact]
        public void Hotfix046_XeRuntime_IsMainThread_UsesEngineMainThreadNotLoaderThread()
        {
            var mainThreadProp = typeof(GameMain).GetProperty("MainThread", BindingFlags.Public | BindingFlags.Static)!;
            var mainThreadIdField = typeof(XeRuntime).GetField("mainThreadId", BindingFlags.NonPublic | BindingFlags.Static)!;

            object? prevEngineMain = mainThreadProp.GetValue(null);
            int prevCapturedId = (int)mainThreadIdField.GetValue(null)!;
            try
            {
                mainThreadProp.SetValue(null, System.Threading.Thread.CurrentThread);
                // Simulate Client ContentPackageManager.Init() capturing a background loader thread ID.
                mainThreadIdField.SetValue(null, System.Threading.Thread.CurrentThread.ManagedThreadId + 9999);

                Assert.True(XeRuntime.IsMainThread);
                bool workerIsMain = true;
                var worker = new System.Threading.Thread(() => workerIsMain = XeRuntime.IsMainThread);
                worker.Start();
                worker.Join();
                Assert.False(workerIsMain);
            }
            finally
            {
                mainThreadIdField.SetValue(null, prevCapturedId);
                mainThreadProp.SetValue(null, prevEngineMain);
            }
        }

        [Fact]
        public void AshnakReportB_HardSecurityViolation_PreservesTransientNoneTeamOutpostLinks()
        {
            // Transient uninitialized team states (before SetOutpostTeam finishes) must NEVER trigger permanent rule wipe.
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.None, XeLinkFailReason.OutpostProtected));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.None, CharacterTeamType.Team1, XeLinkFailReason.OutpostProtected));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.None, CharacterTeamType.FriendlyNPC, XeLinkFailReason.OutpostProtected));

            // Real cross-team / NPC outpost violations remain strictly blocked and stripped.
            Assert.True(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.FriendlyNPC, XeLinkFailReason.OutpostProtected));
            Assert.True(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.Team2, XeLinkFailReason.NotSameTeam));

            // Undocked same-team shuttle stays non-destructive.
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.Team1, XeLinkFailReason.NotSameTeam));
        }

        [Fact]
        public void AshnakReportB_PlayerOutpostLeaveAndReturn_PreservesRulesAndAnchorsAcrossOnlyEntranceAndCrossOutpost()
        {
            var initialRules = new Dictionary<ushort, XeBusConfig>
            {
                [101] = new XeBusConfig
                {
                    Priority = 4,
                    AllowTags = "medical",
                    KeepList = "bandage:2"
                },
                [102] = new XeBusConfig
                {
                    Priority = 2,
                    Role = XeBusRole.PickupOut,
                    StockQuota = "weldingfueltank:4"
                }
            };
            var initialAnchors = new Dictionary<ushort, XeCabinetRuleAnchor>
            {
                [101] = new XeCabinetRuleAnchor("medcabinet", "MyColony", 120f, 45f),
                [102] = new XeCabinetRuleAnchor("steelcabinet", "MyColony", -340f, 80f)
            };

            string blob = XeCabinetRuleCodec.SerializeWithAnchors(initialRules, initialAnchors, null);

            // Hop 1: Home & Harbor onlyEntrance: true or leaving Player Outpost -> 101 remaps to 501, 102 drops to 0.
            string hop1Blob = XeCabinetRuleCodec.RemapSerializedRulesWithAnchors(
                blob,
                id => id == 101 ? (ushort)501 : (ushort)0,
                out var hop1Rules,
                out var hop1Anchors,
                out var hop1Pending);

            Assert.True(hop1Rules.ContainsKey(501));
            Assert.Equal(4, hop1Rules[501].Priority);
            Assert.Equal("medical", hop1Rules[501].AllowTags);
            Assert.Equal("bandage:2", hop1Rules[501].KeepList);
            Assert.True(hop1Anchors.ContainsKey(501));
            Assert.Equal("MyColony", hop1Anchors[501].SubName);

            Assert.Single(hop1Pending);
            Assert.Equal("steelcabinet", hop1Pending[0].PrefabId);
            Assert.Equal("MyColony", hop1Pending[0].SubName);
            Assert.Equal(-340f, hop1Pending[0].LocalX);
            Assert.Equal(80f, hop1Pending[0].LocalY);
            Assert.Equal(2, hop1Pending[0].Config.Priority);
            Assert.Equal(XeBusRole.PickupOut, hop1Pending[0].Config.Role);
            Assert.Equal("weldingfueltank:4", hop1Pending[0].Config.StockQuota);

            // Hop 2: Visit an NPC outpost in between -> 501 remaps to 901, pendingExternal remains 0.
            string hop2Blob = XeCabinetRuleCodec.RemapSerializedRulesWithAnchors(
                hop1Blob,
                id => id == 501 ? (ushort)901 : (ushort)0,
                out var hop2Rules,
                out _,
                out var hop2Pending);

            Assert.NotEmpty(hop2Blob);
            Assert.True(hop2Rules.ContainsKey(901));
            Assert.Equal(4, hop2Rules[901].Priority);
            Assert.Equal("medical", hop2Rules[901].AllowTags);
            Assert.Single(hop2Pending);
            Assert.Equal("steelcabinet", hop2Pending[0].PrefabId);
            Assert.Equal("MyColony", hop2Pending[0].SubName);
            Assert.Equal("weldingfueltank:4", hop2Pending[0].Config.StockQuota);
        }

        [Fact]
        public void Audit047_HomeAndHarbor_FinalizerAndClearTransientSaveGuardResetDepth()
        {
            var depthField = typeof(HomeAndHarborCompat).GetField("_savingOutpostDepth", BindingFlags.NonPublic | BindingFlags.Static)!;
            var finalizerMethod = typeof(HomeAndHarborCompat).GetMethod("OnAfterSaveCurrentOutpostFinalizer", BindingFlags.NonPublic | BindingFlags.Static)!;
            try
            {
                depthField.SetValue(null, 1);
                Assert.True(HomeAndHarborCompat.IsSavingOutpost);

                var boom = new InvalidOperationException("simulated dlc save failure");
                var returned = finalizerMethod.Invoke(null, new object?[] { boom });
                Assert.Same(boom, returned);
                Assert.False(HomeAndHarborCompat.IsSavingOutpost);

                depthField.SetValue(null, 3);
                Assert.True(HomeAndHarborCompat.IsSavingOutpost);
                HomeAndHarborCompat.ClearTransientSaveGuard();
                Assert.False(HomeAndHarborCompat.IsSavingOutpost);
            }
            finally
            {
                HomeAndHarborCompat.ClearTransientSaveGuard();
            }
        }

        [Fact]
        public void Audit047_EntityAnchor_ResolveBestMatchDefaultsToSameSubOnly()
        {
            var method = typeof(XeEntityAnchor).GetMethod(nameof(XeEntityAnchor.ResolveBestMatch))!;
            var parms = method.GetParameters();
            var alsoConnected = Array.Find(parms, p => p.Name == "alsoFromConnectedSubs");
            var requireSubName = Array.Find(parms, p => p.Name == "requireSubNameMatch");
            Assert.NotNull(alsoConnected);
            Assert.Equal(false, alsoConnected!.DefaultValue);
            Assert.NotNull(requireSubName);
            Assert.Equal(true, requireSubName!.DefaultValue);
        }

        [Fact]
        public void Audit047_ExternalStorageRegistry_ExposesLockedOrUncertainStorageGuard()
        {
            var adapter = new LockedTestAdapter();
            XeExternalStorageRegistry.Register(adapter);
            try
            {
                Assert.False(XeExternalStorageRegistry.HasLockedOrUncertainStorage(null));
                Assert.True(adapter.HasLockedOrUncertainStorage(null!));
                Assert.NotNull(typeof(IoStorageSlotStackAdapter).GetMethod(nameof(IXeExternalStorageAdapter.HasLockedOrUncertainStorage)));
            }
            finally
            {
                XeExternalStorageRegistry.Unregister(adapter.ModKey);
            }
        }

        [Fact]
        public void Audit047_VanillaLinkSync_IncludesOverrideNameAndDescription()
        {
            var type = typeof(XeNetVanillaLinkSync);
            Assert.NotNull(type.GetField(nameof(XeNetVanillaLinkSync.OverrideName)));
            Assert.NotNull(type.GetField(nameof(XeNetVanillaLinkSync.Description)));
        }

        [Fact]
        public void Audit047_ControllerComponent_OverridesSaveToRefreshLiveAnchors()
        {
            var saveMethod = typeof(XeControllerComponent).GetMethod("Save", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(saveMethod);
            Assert.Equal(typeof(XeControllerComponent), saveMethod!.DeclaringType);
        }

        private sealed class LockedTestAdapter : IXeExternalStorageAdapter
        {
            public string ModKey => "audit_locked_test";
            public bool IsExternalStorageItem(Item item) => false;
            public void CollectSlots(Item hostItem, List<XeExternalStorageSlot> outSlots) { }
            public bool TryRefreshSlot(in XeExternalStorageSlot slot, out XeExternalStorageSlot liveSlot) { liveSlot = default; return false; }
            public bool CanAcceptDeposit(in XeExternalStorageSlot slot, Item incomingItem) => false;
            public bool TryDeposit(in XeExternalStorageSlot slot, Item incomingItem) => false;
            public int TryConsume(in XeExternalStorageSlot slot, int requestedCount) => 0;
            public bool HasLockedOrUncertainStorage(Item hostItem) => true;
        }
    }
}
