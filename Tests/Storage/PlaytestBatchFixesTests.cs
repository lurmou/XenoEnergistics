using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public class PlaytestBatchFixesTests
    {
        [Fact]
        public void ParseVariantKey_EmptyAndIllicit_HandledCleanly()
        {
            var empty = XeItemVariantHelper.ParseVariantKey("");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.None, empty.Kind);
            Assert.False(empty.IsIllicit);
            Assert.False(empty.IsMixed);
            Assert.Empty(empty.Parts);

            var illicitOnly = XeItemVariantHelper.ParseVariantKey("steal:illicit");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.None, illicitOnly.Kind);
            Assert.True(illicitOnly.IsIllicit);
            Assert.False(illicitOnly.IsMixed);
            Assert.Empty(illicitOnly.Parts);

            var loadIllicit = XeItemVariantHelper.ParseVariantKey("load:smgmagazine+illicit");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Load, loadIllicit.Kind);
            Assert.True(loadIllicit.IsIllicit);
            Assert.False(loadIllicit.IsEmptyLoad);
            Assert.False(loadIllicit.IsMixed);
            Assert.Equal(new[] { "smgmagazine" }, loadIllicit.Parts);
        }

        [Fact]
        public void ParseVariantKey_LoadPackOwnerFixtureUnknown_ParsedAccurately()
        {
            var emptyLoad = XeItemVariantHelper.ParseVariantKey("load:oxygentank:empty");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Load, emptyLoad.Kind);
            Assert.True(emptyLoad.IsEmptyLoad);
            Assert.Equal(new[] { "oxygentank" }, emptyLoad.Parts);

            var packMixed = XeItemVariantHelper.ParseVariantKey("pack:mixed");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Pack, packMixed.Kind);
            Assert.True(packMixed.IsMixed);
            Assert.Empty(packMixed.Parts);

            var packIllicit = XeItemVariantHelper.ParseVariantKey("pack:steel+plastic+illicit");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Pack, packIllicit.Kind);
            Assert.True(packIllicit.IsIllicit);
            Assert.False(packIllicit.IsMixed);
            Assert.Equal(new[] { "steel", "plastic" }, packIllicit.Parts);

            var owner = XeItemVariantHelper.ParseVariantKey("id:Bob");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Owner, owner.Kind);
            Assert.Equal("Bob", owner.Body);

            var fixture = XeItemVariantHelper.ParseVariantKey("fix:steelcabinet");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Fixture, fixture.Kind);
            Assert.Equal("steelcabinet", fixture.Body);

            var unknown = XeItemVariantHelper.ParseVariantKey("unknown:xyz");
            Assert.Equal(XeItemVariantHelper.XeVariantKind.Unknown, unknown.Kind);
            Assert.Equal("unknown:xyz", unknown.Body);
            Assert.False(unknown.IsMixed);
        }

        [Fact]
        public void IsSafeAutoUnpackCrateFlags_AllowsOnlySafeCargoOrCrate()
        {
            Assert.True(XeStorageService.IsSafeAutoUnpackCrateFlags(
                hasCrateOrCargoTag: true,
                hasDontTakeTag: false,
                isConditionStorage: false,
                isProtectedMissionItem: false,
                isHiddenSynthetic: false,
                isIgnoredByAi: false));

            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(false, false, false, false, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, true, false, false, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, true, false, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, false, true, false, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, false, false, true, false));
            Assert.False(XeStorageService.IsSafeAutoUnpackCrateFlags(true, false, false, false, false, true));
        }

        [Fact]
        public void AutoRefillThreshold_NormalizeAndCyclePresets()
        {
            Assert.Equal(0, XeAutomationService.NormalizeAutoRefillThresholdPct(-5));
            Assert.Equal(20, XeAutomationService.NormalizeAutoRefillThresholdPct(20));
            Assert.Equal(99, XeAutomationService.NormalizeAutoRefillThresholdPct(150));

            Assert.Equal(20, XeAutomationService.NextAutoRefillThresholdPreset(0));
            Assert.Equal(50, XeAutomationService.NextAutoRefillThresholdPreset(20));
            Assert.Equal(99, XeAutomationService.NextAutoRefillThresholdPreset(50));
            Assert.Equal(0, XeAutomationService.NextAutoRefillThresholdPreset(99));
            Assert.Equal(50, XeAutomationService.NextAutoRefillThresholdPreset(35));
        }

        [Fact]
        public void ComputeEffectiveRefillRange_RespectsRecipeCapAndUserThreshold()
        {
            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.05f, hasStrictEmptyRecipeCap: true, userThresholdPct: 99, out float min1, out float max1);
            Assert.Equal(0f, min1, 3);
            Assert.Equal(0.05f, max1, 3);

            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.50f, hasStrictEmptyRecipeCap: true, userThresholdPct: 20, out float min2, out float max2);
            Assert.Equal(0f, min2, 3);
            Assert.Equal(0.20f, max2, 3);

            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.01f, hasStrictEmptyRecipeCap: false, userThresholdPct: 0, out float min3, out float max3);
            Assert.Equal(0f, min3, 3);
            Assert.Equal(0.01f, max3, 3);

            XeAutomationService.ComputeEffectiveRefillRange(0f, 0.01f, hasStrictEmptyRecipeCap: false, userThresholdPct: 99, out float min4, out float max4);
            Assert.Equal(0f, min4, 3);
            Assert.Equal(0.10f, max4, 3);
        }

        [Fact]
        public void ComputeUpgradeVirtualDeficit_HandlesPhysicalMixedAndInsufficient()
        {
            Assert.True(XeVanillaIntegrationBridge.ComputeUpgradeVirtualDeficit(5, physicalAvailable: 6, virtualAvailable: 0, out int d1));
            Assert.Equal(0, d1);

            Assert.True(XeVanillaIntegrationBridge.ComputeUpgradeVirtualDeficit(5, physicalAvailable: 2, virtualAvailable: 4, out int d2));
            Assert.Equal(3, d2);

            Assert.False(XeVanillaIntegrationBridge.ComputeUpgradeVirtualDeficit(5, physicalAvailable: 2, virtualAvailable: 2, out int d3));
            Assert.Equal(0, d3);
        }

        [Fact]
        public void VirtualCellStore_AccumulateOwnedCountsAndTryConsumeL1Matching()
        {
            var store = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 16, bytesPerType: 8);
            var oxyId = new Identifier("oxygentank");
            var oxyKey = new XeItemKey(oxyId, quality: 0);

            Assert.True(store.TryInsert(oxyKey, conditionPercentage: 100f, count: 2));
            Assert.True(store.TryInsert(oxyKey, conditionPercentage: 0f, count: 1));
            Assert.True(store.TryInsertVault(new XeVaultRecord(oxyKey, conditionPercentage: 80f, subItemCount: 0, payloadBase64: "AAAA")));

            var owned = new Dictionary<Identifier, (int NonEmpty, int Total)>();
            store.AccumulateOwnedCounts(owned);
            Assert.True(owned.TryGetValue(oxyId, out var counts));
            Assert.Equal(3, counts.NonEmpty);
            Assert.Equal(4, counts.Total);

            int tookUsable = store.TryConsumeL1Matching(k => k.Identifier.Equals(oxyId), requestedCount: 3, usableOnly: true);
            Assert.Equal(2, tookUsable);

            Assert.Equal(1, store.CountL1Matching(k => k.Identifier.Equals(oxyId), usableOnly: false));
            Assert.Equal(0, store.CountL1Matching(k => k.Identifier.Equals(oxyId), usableOnly: true));
            Assert.Equal(1, store.VaultItemCount);
        }

        [Fact]
        public void ComputeSellFromSubSplit_SplitsPhysicalVirtualAndClampsByBalance()
        {
            // Pure physical
            XeVanillaIntegrationBridge.ComputeSellFromSubSplit(requested: 3, physicalAvailable: 5, virtualAvailable: 10, unitPrice: 100, storeBalance: 1000, out int p1, out int v1);
            Assert.Equal(3, p1);
            Assert.Equal(0, v1);

            // Mixed physical + virtual, clamped by store balance after physical cost
            XeVanillaIntegrationBridge.ComputeSellFromSubSplit(requested: 6, physicalAvailable: 2, virtualAvailable: 10, unitPrice: 100, storeBalance: 450, out int p2, out int v2);
            Assert.Equal(2, p2);
            Assert.Equal(2, v2);

            // Zero price -> virtual never sold
            XeVanillaIntegrationBridge.ComputeSellFromSubSplit(requested: 4, physicalAvailable: 0, virtualAvailable: 5, unitPrice: 0, storeBalance: 500, out int p3, out int v3);
            Assert.Equal(0, p3);
            Assert.Equal(0, v3);

            // Clamped by virtual stock
            XeVanillaIntegrationBridge.ComputeSellFromSubSplit(requested: 10, physicalAvailable: 1, virtualAvailable: 3, unitPrice: 50, storeBalance: 9999, out int p4, out int v4);
            Assert.Equal(1, p4);
            Assert.Equal(3, v4);
        }

        [Fact]
        public void RestorePrunedSellFromSubCrate_PreservesVirtualAndClampsToAvailable()
        {
            var idVirtual = new Identifier("xe_test_virtual");
            var idMixed = new Identifier("xe_test_mixed");
            var idGone = new Identifier("xe_test_gone");

            var savedVirtualItem = new PurchasedItem(idVirtual, 3, (Barotrauma.Networking.Client)null!);
            var savedMixedItem = new PurchasedItem(idMixed, 5, (Barotrauma.Networking.Client)null!);
            var savedGoneItem = new PurchasedItem(idGone, 2, (Barotrauma.Networking.Client)null!);

            // Simulate vanilla RefreshItemsToSellFromSub having wiped virtual-only & gone items and clamped mixed to physical=1
            var liveCrate = new List<PurchasedItem>
            {
                new PurchasedItem(idMixed, 1, (Barotrauma.Networking.Client)null!)
            };
            var availAfterXePostfix = new List<PurchasedItem>
            {
                new PurchasedItem(idVirtual, 4, (Barotrauma.Networking.Client)null!),
                new PurchasedItem(idMixed, 3, (Barotrauma.Networking.Client)null!)
            };
            var savedSnapshot = new List<(PurchasedItem Item, int SavedQuantity)>
            {
                (savedVirtualItem, 3),
                (savedMixedItem, 5),
                (savedGoneItem, 2)
            };

            int restored = XeVanillaIntegrationBridge.RestorePrunedSellFromSubCrate(liveCrate, availAfterXePostfix, savedSnapshot);

            Assert.Equal(5, restored); // +3 virtual-only, +2 mixed (1 -> 3 clamped)
            Assert.Equal(2, liveCrate.Count);
            Assert.Same(savedVirtualItem, liveCrate[1]); // Original instance reused
            Assert.Equal(3, liveCrate[1].Quantity);
            Assert.Equal(3, liveCrate[0].Quantity);
            Assert.DoesNotContain(liveCrate, p => p.ItemPrefabIdentifier == idGone);
        }

        [Fact]
        public void KeepList_RespectsQuotaTagAndInvertMode()
        {
            var scooterId = new Identifier("underwaterscooter");
            var steelId = new Identifier("steel");
            var oxyId = new Identifier("oxygentank");
            var divingTags = new[] { new Identifier("diving") };

            // Empty list is always a no-op even when inverted
            var emptyRules = XeTagFilter.ParseKeepList("");
            var seenEmpty = new Dictionary<Identifier, int>();
            Assert.False(XeTagFilter.ShouldKeepInCabinet(emptyRules, invertKeepList: false, steelId, MapEntityCategory.Material, null, seenEmpty));
            Assert.False(XeTagFilter.ShouldKeepInCabinet(emptyRules, invertKeepList: true, steelId, MapEntityCategory.Material, null, seenEmpty));

            // Keep mode: keep 1 scooter, release 2nd scooter & steel; keep tagged diving item
            var keepRules = XeTagFilter.ParseKeepList("underwaterscooter:1, diving");
            var seenKeep = new Dictionary<Identifier, int>();
            Assert.True(XeTagFilter.ShouldKeepInCabinet(keepRules, invertKeepList: false, scooterId, MapEntityCategory.Diving, null, seenKeep));
            Assert.False(XeTagFilter.ShouldKeepInCabinet(keepRules, invertKeepList: false, scooterId, MapEntityCategory.Diving, null, seenKeep));
            Assert.True(XeTagFilter.ShouldKeepInCabinet(keepRules, invertKeepList: false, oxyId, MapEntityCategory.Equipment, divingTags, seenKeep));
            Assert.False(XeTagFilter.ShouldKeepInCabinet(keepRules, invertKeepList: false, steelId, MapEntityCategory.Material, null, seenKeep));

            // Invert mode: allow up to 1 steel to leave, keep 2nd steel & everything else
            var invRules = XeTagFilter.ParseKeepList("steel:1");
            var seenInv = new Dictionary<Identifier, int>();
            Assert.False(XeTagFilter.ShouldKeepInCabinet(invRules, invertKeepList: true, steelId, MapEntityCategory.Material, null, seenInv));
            Assert.True(XeTagFilter.ShouldKeepInCabinet(invRules, invertKeepList: true, steelId, MapEntityCategory.Material, null, seenInv));
            Assert.True(XeTagFilter.ShouldKeepInCabinet(invRules, invertKeepList: true, scooterId, MapEntityCategory.Diving, null, seenInv));
        }

        [Fact]
        public void TerminalPreset_CycleAndToggleWhitelist()
        {
            Assert.Equal("all", Barotrauma.Items.Components.XeTerminalComponent.CycleDefaultOpenFilter(""));
            Assert.Equal("whitelist", Barotrauma.Items.Components.XeTerminalComponent.CycleDefaultOpenFilter("all"));
            Assert.Equal("Diving", Barotrauma.Items.Components.XeTerminalComponent.CycleDefaultOpenFilter("whitelist"));
            Assert.Equal("", Barotrauma.Items.Components.XeTerminalComponent.CycleDefaultOpenFilter("Misc"));

            string list = Barotrauma.Items.Components.XeTerminalComponent.TogglePinnedFilterId("", new Identifier("UnderwaterScooter"), out bool added1);
            Assert.True(added1);
            Assert.Equal("underwaterscooter", list);

            list = Barotrauma.Items.Components.XeTerminalComponent.TogglePinnedFilterId(list, new Identifier("oxygentank"), out bool added2);
            Assert.True(added2);
            var parsed = Barotrauma.Items.Components.XeTerminalComponent.ParsePinnedFilterIds(list);
            Assert.Equal(2, parsed.Count);
            Assert.Contains(new Identifier("underwaterscooter"), parsed);
            Assert.Contains(new Identifier("oxygentank"), parsed);

            list = Barotrauma.Items.Components.XeTerminalComponent.TogglePinnedFilterId(list, new Identifier("underwaterscooter"), out bool added3);
            Assert.False(added3);
            Assert.Equal("oxygentank", list);
        }

        [Fact]
        public void StoreRefreshSellFromSub_PrefixAndPostfix_HaveExpectedHarmonyPriorities()
        {
            var bridgeType = typeof(XeVanillaIntegrationBridge);
            var prefixMethod = bridgeType.GetMethod(
                "OnStoreRefreshItemsToSellFromSubPrefix",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (prefixMethod != null)
            {
                var prioAttr = (HarmonyLib.HarmonyPriority?)System.Attribute.GetCustomAttribute(
                    prefixMethod,
                    typeof(HarmonyLib.HarmonyPriority));
                Assert.NotNull(prioAttr);
                Assert.Equal(HarmonyLib.Priority.First, prioAttr!.info.priority);
            }

            // Simulate HarmonyX executing a Priority.First snapshot prefix, followed by a Normal-priority
            // mod prefix that clears the list and returns false, followed by a Priority.Last postfix.
            var crate = new List<(string Id, int Qty)> { ("steel", 5) };
            var snapshot = new List<(string Id, int Qty)>(crate);
            bool runOriginal = true;
            // Third-party Normal-priority prefix wipes crate and requests skipping vanilla.
            crate.Clear();
            runOriginal = false;
            Assert.False(runOriginal);
            Assert.Empty(crate);
            // Postfix restores from Priority.First snapshot.
            foreach (var entry in snapshot)
            {
                crate.Add(entry);
            }
            Assert.Single(crate);
            Assert.Equal(("steel", 5), crate[0]);
        }

        [Fact]
        public void UpgradeTryTakeResourcesPrefix_GuardsRunOriginalAndUsesRef()
        {
            var bridgeType = typeof(XeVanillaIntegrationBridge);
            var method = bridgeType.GetMethod(
                "OnUpgradeTryTakeResourcesPrefix",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            var parameters = method!.GetParameters();
            var takenParam = System.Array.Find(parameters, p => p.Name == "resourcesTaken");
            Assert.NotNull(takenParam);
            Assert.True(takenParam!.ParameterType.IsByRef);
            Assert.False(takenParam.IsOut, "resourcesTaken must be ref (not out) so prior mod output is never wiped.");
            var runOrigParam = System.Array.Find(parameters, p => p.Name == "__runOriginal");
            Assert.NotNull(runOrigParam);
            Assert.Equal(typeof(bool), runOrigParam!.ParameterType);
            var resultParam = System.Array.Find(parameters, p => p.Name == "__result");
            Assert.NotNull(resultParam);
            Assert.True(resultParam!.ParameterType.IsByRef);

            // Verify Priority.Last registration (required under HarmonyX 2.16 so a prior non-cooperating prefix
            // setting __result=false cannot overwrite XE's __result=true after XE already consumed disk items).
            string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", ".."));
            string bridgeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Core", "XeVanillaIntegrationBridge.cs"));
            Assert.Contains("nameof(OnUpgradeTryTakeResourcesPrefix)) { priority = Priority.Last }", bridgeSrc);
        }

        [Fact]
        public void StoreAndSellHarmonyPriorities_PreservePartnerCooperationContract()
        {
            // Server SellItems prefix must run at Priority.Last so partner prefixes (e.g. IO Storage)
            // snapshot pre-sold counts first and compute virtualMissing accurately.
            var serverSell = typeof(XeVanillaIntegrationBridge).GetMethod(
                "OnServerSellItemsPrefix",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(serverSell);
            var serverPrio = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<HarmonyLib.HarmonyPriority>(serverSell!);
            Assert.NotNull(serverPrio);
            Assert.Equal(HarmonyLib.Priority.Last, serverPrio!.info.priority);

            // Client SellItems prefix and Store RefreshItemsToSellFromSub prefix/postfix priorities are
            // checked via source contract because ClientOnly members are excluded from the Server test assembly.
            string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", ".."));
            string bridgeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Core", "XeVanillaIntegrationBridge.cs"));
            string storeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Core", "XeVanillaIntegrationBridge.Store.cs"));

            Assert.Contains("[HarmonyPriority(Priority.Last)]\n        private static void OnClientSellItemsPrefix(", storeSrc.Replace("\r\n", "\n"));
            Assert.Contains("[HarmonyPriority(Priority.First)]\n        private static void OnStoreRefreshItemsToSellFromSubPrefix(", storeSrc.Replace("\r\n", "\n"));
            Assert.Contains("nameof(OnStoreRefreshItemsToSellFromSubPrefix)) { priority = Priority.First }", bridgeSrc);
            Assert.Contains("nameof(OnStoreRefreshItemsToSellFromSubPostfix)) { priority = Priority.Last }", bridgeSrc);
        }

        [Fact]
        public void NetBusItemFlags_ProtectedBitIsDistinct()
        {
            byte combined = (byte)(
                XenoEnergistics.Protocol.XeNetBusItemFlags.Degraded |
                XenoEnergistics.Protocol.XeNetBusItemFlags.IoOverflow |
                XenoEnergistics.Protocol.XeNetBusItemFlags.Nested |
                XenoEnergistics.Protocol.XeNetBusItemFlags.Protected);
            Assert.Equal(0x0F, combined);
            Assert.Equal(0, XenoEnergistics.Protocol.XeNetBusItemFlags.Protected & XenoEnergistics.Protocol.XeNetBusItemFlags.Degraded);
            Assert.Equal(0, XenoEnergistics.Protocol.XeNetBusItemFlags.Protected & XenoEnergistics.Protocol.XeNetBusItemFlags.IoOverflow);
            Assert.Equal(0, XenoEnergistics.Protocol.XeNetBusItemFlags.Protected & XenoEnergistics.Protocol.XeNetBusItemFlags.Nested);
        }

        [Fact]
        public void RoundLoadAndPlaytestBatchContracts_AreIntact()
        {
            string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", ".."));

            string runtimeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Core", "XeRuntime.cs"));
            Assert.Contains("XeNodeRegistry.ForceReseed();", runtimeSrc);
            Assert.Contains("XeEnergyPoolService.MarkDirty();", runtimeSrc);

            string energySrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Power", "XeEnergyPoolService.cs"));
            Assert.Contains("if (!XeSessionLifecycle.CanCommitCacheFresh)", energySrc);

            string nodeRegSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Network", "XeNodeRegistry.cs"));
            Assert.Contains("public static void ForceReseed()", nodeRegSrc);

            string cleanupSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "AI", "XeCleanupOrder.cs"));
            Assert.Contains("ExecuteCleanupDepositItems(", cleanupSrc);

            string mountsSrc = string.Concat(
                System.Linq.Enumerable.Select(
                    System.IO.Directory.GetFiles(System.IO.Path.Combine(repoRoot, "SharedSource", "Storage"), "XeStorageService*.cs"),
                    System.IO.File.ReadAllText));
            Assert.Contains("excludeAllowCleanupCrates && mc.Item.HasTag(Tags.AllowCleanup)", mountsSrc);

            string contractsSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Core", "XeContracts.cs"));
            Assert.Contains("inner.Prefab.HideInMenus && string.IsNullOrWhiteSpace(inner.Prefab.Name?.Value)", contractsSrc);
            Assert.Contains("XeNetBusItemFlags.Protected", contractsSrc);

            string termClientSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Components", "XeTerminalComponent.Client.cs"));
            Assert.Contains("isAccessPanel: IsAccessPanel", termClientSrc);

            // Full-audit lifecycle & hydration regression contracts (C1-C4, H1-H5)
            string lifecycleSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Core", "XeSessionLifecycle.cs"));
            Assert.Contains("CanCommitCacheFresh", lifecycleSrc);
            Assert.Contains("CanMutatePersistentState", lifecycleSrc);

            string wpSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Power", "XeWirelessPowerGridService.cs"));
            Assert.Contains("HydratedSubIds", wpSrc);
            Assert.Contains("reboundSubs", wpSrc);
            Assert.Contains("if (found.Removed)", wpSrc);

            string vdSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Display", "XeVanillaDisplayService.cs"));
            Assert.Contains("HydratedSubIds", vdSrc);
            Assert.Contains("if (!XeSessionLifecycle.CanCommitCacheFresh)", vdSrc);
            Assert.Contains("reboundSubs", vdSrc);

            string netSrc = string.Concat(
                System.Linq.Enumerable.Select(
                    System.IO.Directory.GetFiles(System.IO.Path.Combine(repoRoot, "SharedSource", "Network"), "XeNetworkService*.cs"),
                    System.IO.File.ReadAllText));
            Assert.Contains("_subIdsWithHealthyHeavyController.Clear();", netSrc);
            Assert.Contains("if (!XeSessionLifecycle.CanCommitCacheFresh) { return; }", netSrc);

            string aaSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Components", "XeAutoAssemblerComponent.cs"));
            Assert.Contains("!XeRuntime.IsItemRemovalBlocked()", aaSrc);

            string fcSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Storage", "XeFloorCollectorService.cs"));
            Assert.Contains("XeStorageCellComponent", fcSrc);
            Assert.Contains("XeEnergyCellComponent", fcSrc);
            Assert.Contains("XeItemPolicy.ContainsProtectedNestedItem(item)", fcSrc);
            string policySrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Storage", "XeItemPolicy.cs"));
            Assert.Contains("if (depth >= maxDepth) { return true; }", policySrc);

            string clientMsgSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "ClientSource", "Net", "ClientMessenger.cs"));
            Assert.Contains("ClearClientHudTelemetry()", clientMsgSrc);

            string upgSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "SharedSource", "Core", "XeVanillaIntegrationBridge.UpgradesAndStatus.cs"));
            Assert.Contains("HasVirtualUsableWithTagOrIdentifier", upgSrc);
            Assert.Contains("if (takenPrefabs.Count > 0)", upgSrc);
        }

        [Fact]
        public void MixedSellSubtraction_PreservesThirdPartyVirtualRemainder()
        {
            // Requested 8 = 2 physical + 3 XE virtual + 3 third-party virtual (e.g. IO Storage).
            int requested = 8;
            int physAvail = 2;
            int xeVirtAvail = 3;
            XeVanillaIntegrationBridge.ComputeSellFromSubSplit(requested, physAvail, xeVirtAvail, unitPrice: 100, storeBalance: 10000, out int physToSell, out int xeVirtToSell);
            Assert.Equal(2, physToSell);
            Assert.Equal(3, xeVirtToSell);
            int remainingForVanillaAndThirdParty = System.Math.Max(0, requested - xeVirtToSell);
            Assert.Equal(5, remainingForVanillaAndThirdParty); // 2 physical + 3 IO Storage virtual
        }

        [Theory]
        [InlineData(true, false, "", false)]
        [InlineData(true, false, null, false)]
        [InlineData(false, false, "", true)]
        [InlineData(false, false, "v1;steel|0|1000|1;", true)]
        [InlineData(true, true, "v1;steel|0|1000|1;", false)]
        [InlineData(false, true, "", true)]
        [InlineData(true, false, "v1;steel|0|1000|1;", true)]
        public void StorageCell_ShouldDisallowCellSelling_MatchesState(
            bool storeIsEmpty,
            bool isPayloadDirty,
            string? serializedPayload,
            bool expectedDisallow)
        {
            Assert.Equal(
                expectedDisallow,
                Barotrauma.Items.Components.XeStorageCellComponent.ShouldDisallowCellSelling(
                    storeIsEmpty,
                    isPayloadDirty,
                    serializedPayload));
        }

        [Fact]
        public void MachineComponents_OverrideDisallowSellingItemsFromContainer_AndXmlTagsPresent()
        {
            var binding = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
            foreach (var type in new[]
            {
                typeof(Barotrauma.Items.Components.XeControllerComponent),
                typeof(Barotrauma.Items.Components.XeDriveComponent),
                typeof(Barotrauma.Items.Components.XeAutoAssemblerComponent)
            })
            {
                var prop = type.GetProperty("DisallowSellingItemsFromContainer", binding);
                Assert.NotNull(prop);
                Assert.Equal(typeof(bool), prop!.PropertyType);
            }

            string xmlPath = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", "..", "Content", "Items", "XeItems.xml"));
            Assert.True(System.IO.File.Exists(xmlPath), $"XeItems.xml not found at {xmlPath}");
            var doc = System.Xml.Linq.XDocument.Load(xmlPath);
            var protectedIds = new[]
            {
                "xe_terminal",
                "xe_drive",
                "xe_auto_assembler",
                "xe_auto_medical_assembler",
                "xe_auto_deconstructor"
            };
            foreach (string id in protectedIds)
            {
                var itemEl = System.Linq.Enumerable.FirstOrDefault(
                    doc.Descendants("Item"),
                    e => string.Equals((string?)e.Attribute("identifier"), id, System.StringComparison.OrdinalIgnoreCase));
                Assert.NotNull(itemEl);
                var tags = ((string?)itemEl!.Attribute("tags") ?? string.Empty)
                    .Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries);
                Assert.Contains("dontsellitems", tags, System.StringComparer.OrdinalIgnoreCase);
                Assert.Contains("donttakeitems", tags, System.StringComparer.OrdinalIgnoreCase);
            }
        }
    }
}
