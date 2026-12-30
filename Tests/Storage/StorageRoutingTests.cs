using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class StorageRoutingTests
    {
        [Fact]
        public void DirtyContainerQueue_DeduplicatesAndPollsOnlyRechargingAtHalfSecond()
        {
            var queue = new DirtyContainerQueue();

            Assert.True(queue.Enqueue(10));
            Assert.False(queue.Enqueue(10)); // deduplicated
            Assert.True(queue.Enqueue(20));
            Assert.Equal(2, queue.PendingCount);

            var drained = new List<ushort>();
            queue.Drain(drained);
            Assert.Equal(new ushort[] { 10, 20 }, drained);
            Assert.Equal(0, queue.PendingCount);

            // Normal containers: zero polling even after > 0.5s
            Assert.Equal(0, queue.TickRecharging(1.0f));
            Assert.Equal(0, queue.PendingCount);

            // Recharging container: refreshed every 0.5s
            queue.SetRecharging(30, true);
            Assert.Equal(0, queue.TickRecharging(0.3f));
            Assert.Equal(1, queue.TickRecharging(0.25f));

            drained.Clear();
            queue.Drain(drained);
            Assert.Equal(new ushort[] { 30 }, drained);

            // Removing recharging flag stops polling
            queue.SetRecharging(30, false);
            Assert.Equal(0, queue.TickRecharging(1.0f));
        }

        [Fact]
        public void ContainerAccounting_TracksTwoTierUsableDegradedAndDeltaUpdates()
        {
            var accounting = new ContainerAccounting();
            var bandage = new Identifier("bandage");
            var oxyTank = new Identifier("oxygentank");

            var keyBandageQ0 = new XeItemKey(bandage, 0);
            var keyBandageQ2 = new XeItemKey(bandage, 2);
            var keyOxyQ0 = new XeItemKey(oxyTank, 0);

            // Container 100 on Grid 1
            accounting.UpdateContainer(new ContainerSnapshot(
                containerId: 100,
                gridId: 1,
                usedSlots: 2,
                totalSlots: 12,
                items: new[]
                {
                    new ItemSnapshot(keyBandageQ0, 100f, 8),
                    new ItemSnapshot(keyBandageQ0, 10f, 8), // degraded (< 20%)
                    new ItemSnapshot(keyBandageQ2, 80f, 8),
                    new ItemSnapshot(keyOxyQ0, 0f, 1) // empty/degraded
                }));

            // Container 101 on Grid 1
            accounting.UpdateContainer(new ContainerSnapshot(
                containerId: 101,
                gridId: 1,
                usedSlots: 1,
                totalSlots: 8,
                items: new[]
                {
                    new ItemSnapshot(keyBandageQ0, 50f, 8)
                }));

            var cap = accounting.GetGridCapacity(1);
            Assert.Equal(3, cap.UsedSlots);
            Assert.Equal(20, cap.TotalSlots);
            Assert.Equal(2, cap.LinkedCabinetCount);

            var entries = accounting.GetAggregatedEntries(1).ToDictionary(e => e.Key);
            Assert.Equal(2, entries[keyBandageQ0].UsableCount);
            Assert.Equal(1, entries[keyBandageQ0].DegradedCount);
            Assert.Equal(3, entries[keyBandageQ0].TotalCount);
            Assert.Equal(1, entries[keyBandageQ2].UsableCount);
            Assert.Equal(0, entries[keyBandageQ2].DegradedCount);
            Assert.Equal(0, entries[keyOxyQ0].UsableCount);
            Assert.Equal(1, entries[keyOxyQ0].DegradedCount);

            ulong revBefore = accounting.GetGridRevision(1);

            // Update only Container 100: remove oxygen tank, recharge bandage Q0
            accounting.UpdateContainer(new ContainerSnapshot(
                containerId: 100,
                gridId: 1,
                usedSlots: 2,
                totalSlots: 12,
                items: new[]
                {
                    new ItemSnapshot(keyBandageQ0, 100f, 8),
                    new ItemSnapshot(keyBandageQ0, 100f, 8),
                    new ItemSnapshot(keyBandageQ2, 80f, 8)
                }));

            var delta = accounting.CollectDeltaSince(1, revBefore);
            Assert.Contains(delta.Removed, k => k == keyOxyQ0);
            Assert.Contains(delta.Upserted, e => e.Key == keyBandageQ0 && e.UsableCount == 3 && e.DegradedCount == 0);

            // Unmount Container 101 -> Grid 1 loses 1 usable bandage Q0
            accounting.UnmountContainer(101);
            var afterUnmount = accounting.GetAggregatedEntries(1).ToDictionary(e => e.Key);
            Assert.Equal(2, afterUnmount[keyBandageQ0].UsableCount);
            Assert.Equal(12, accounting.GetGridCapacity(1).TotalSlots);
        }

        [Fact]
        public void ContainerAccounting_ReassignContainerGrid_MovesCountsBetweenGrids()
        {
            var accounting = new ContainerAccounting();
            var steelKey = new XeItemKey(new Identifier("steel"), 0);

            accounting.UpdateContainer(new ContainerSnapshot(
                containerId: 50,
                gridId: 1,
                usedSlots: 1,
                totalSlots: 6,
                items: new[] { new ItemSnapshot(steelKey, 100f, 8) }));

            accounting.ReassignContainerGrid(50, 2);

            Assert.Empty(accounting.GetAggregatedEntries(1));
            Assert.Equal(0, accounting.GetGridCapacity(1).TotalSlots);
            Assert.Single(accounting.GetAggregatedEntries(2));
            Assert.Equal(6, accounting.GetGridCapacity(2).TotalSlots);
        }

        [Fact]
        public void SmartItemPicker_ExtractPrefersUsableLowPriorityAndHighCondition()
        {
            var candidates = new[]
            {
                new ExtractCandidate<string>("highPrio_100", busPriority: 10, busId: 1, containerId: 10, slotIndex: 0, itemId: 101, conditionPercentage: 100f),
                new ExtractCandidate<string>("lowPrio_0", busPriority: -5, busId: 2, containerId: 11, slotIndex: 0, itemId: 102, conditionPercentage: 0f), // degraded
                new ExtractCandidate<string>("lowPrio_60", busPriority: 0, busId: 3, containerId: 12, slotIndex: 0, itemId: 103, conditionPercentage: 60f),
                new ExtractCandidate<string>("lowPrio_95", busPriority: 0, busId: 4, containerId: 13, slotIndex: 0, itemId: 104, conditionPercentage: 95f)
            };

            var picked = SmartItemPicker.PickForExtract(candidates, 4);

            Assert.Equal(new[] { "lowPrio_95", "lowPrio_60", "highPrio_100", "lowPrio_0" }, picked);
        }

        [Fact]
        public void SmartItemPicker_InsertOrdersHighPriorityFirstAndTwoPassWithinSamePriority()
        {
            var candidates = new[]
            {
                new InsertBusSlotCandidate<string>("prio0_general", priority: 0, busId: 1, containerId: 10, isPreferredStorage: false),
                new InsertBusSlotCandidate<string>("prio0_preferred", priority: 0, busId: 2, containerId: 11, isPreferredStorage: true),
                new InsertBusSlotCandidate<string>("prio5_general", priority: 5, busId: 3, containerId: 12, isPreferredStorage: false),
                new InsertBusSlotCandidate<string>("prio5_preferred", priority: 5, busId: 4, containerId: 13, isPreferredStorage: true),
                new InsertBusSlotCandidate<string>("prioMinus1_preferred", priority: -1, busId: 5, containerId: 14, isPreferredStorage: true)
            };

            var ordered = SmartItemPicker.OrderInsertCandidates(candidates).Select(c => c.Container).ToArray();

            Assert.Equal(
                new[]
                {
                    "prio5_preferred",
                    "prio5_general",
                    "prio0_preferred",
                    "prio0_general",
                    "prioMinus1_preferred"
                },
                ordered);
        }

        [Fact]
        public void SmartItemPicker_InsertOrdersMultiTierPreferenceWithinSamePriority()
        {
            var candidates = new[]
            {
                new InsertBusSlotCandidate<string>("tier0_wrongSpecial", priority: 0, busId: 1, containerId: 10, preferenceTier: 0),
                new InsertBusSlotCandidate<string>("tier2_genericSame", priority: 0, busId: 1, containerId: 11, preferenceTier: 2),
                new InsertBusSlotCandidate<string>("tier4_vanillaPrimary", priority: 0, busId: 1, containerId: 12, preferenceTier: 4),
                new InsertBusSlotCandidate<string>("tier1_genericEmpty", priority: 0, busId: 1, containerId: 13, preferenceTier: 1),
                new InsertBusSlotCandidate<string>("tier3_vanillaSecondary", priority: 0, busId: 1, containerId: 14, preferenceTier: 3),
                new InsertBusSlotCandidate<string>("tier5_explicitBus", priority: 0, busId: 1, containerId: 15, preferenceTier: 5),
                new InsertBusSlotCandidate<string>("tier6_refillStation", priority: 0, busId: 1, containerId: 16, preferenceTier: 6),
                new InsertBusSlotCandidate<string>("highPrio_tier0", priority: 10, busId: 2, containerId: 17, preferenceTier: 0)
            };

            var ordered = SmartItemPicker.OrderInsertCandidates(candidates).Select(c => c.Container).ToArray();

            Assert.Equal(
                new[]
                {
                    "highPrio_tier0",
                    "tier6_refillStation",
                    "tier5_explicitBus",
                    "tier4_vanillaPrimary",
                    "tier3_vanillaSecondary",
                    "tier2_genericSame",
                    "tier1_genericEmpty",
                    "tier0_wrongSpecial"
                },
                ordered);
        }

        [Fact]
        public void AutoZoningService_FollowsThreeTierCascade()
        {
            // Tier 1: ContainerTags / ContainableIdentifiers / Category
            var medInput = new[]
            {
                new AutoZoneContainerInput(
                    "medcabinet",
                    "Medical",
                    new[] { "container", "medcontainer" },
                    Array.Empty<string>(),
                    Array.Empty<AutoZoneItemSample>())
            };
            Assert.Equal("geneticdevice,healthscanner,Medical,prosthetic", AutoZoningService.ComputeTags(medInput));

            // Tier 2: PreferredContainers when Tier 1 has no domain-specific tag
            var genericEngCab = new[]
            {
                new AutoZoneContainerInput(
                    "eng_locker_custom",
                    "Misc",
                    new[] { "container" },
                    Array.Empty<string>(),
                    Array.Empty<AutoZoneItemSample>())
            };
            var hints = new[]
            {
                new AutoZonePrefabHint("fpgacircuit", "Electrical", new[] { "eng_locker_custom" }, new[] { "smallitem", "electrical" }),
                new AutoZonePrefabHint("wire", "Electrical", new[] { "eng_locker_custom" }, new[] { "smallitem", "wire" })
            };
            Assert.Equal("fpgacircuit,wire", AutoZoningService.ComputeTags(genericEngCab, hints));

            // Tier 3: Existing items vote when Tier 1 & Tier 2 yield nothing
            var voteCab = new[]
            {
                new AutoZoneContainerInput(
                    "steelcabinet",
                    "Misc",
                    new[] { "container", "locker" },
                    Array.Empty<string>(),
                    new[]
                    {
                        new AutoZoneItemSample("oxygentank", "Diving", new[] { "oxygentank" }),
                        new AutoZoneItemSample("oxygentank", "Diving", new[] { "oxygentank" }),
                        new AutoZoneItemSample("divingmask", "Diving", new[] { "diving" })
                    })
            };
            Assert.Equal("Diving", AutoZoningService.ComputeTags(voteCab, Array.Empty<AutoZonePrefabHint>()));
        }

        [Fact]
        public void AutoZoning_VanillaContainerTagsMapCleanlyAndNeverLeakUnknownTags()
        {
            static AutoZoneContainerInput MakeCab(string id, params string[] tags) =>
                new(id, "Misc", tags, Array.Empty<string>(), Array.Empty<AutoZoneItemSample>());

            // Real Content/ContainerTags.xml tags map to expected domain filters (sorted & deduplicated case-insensitively)
            Assert.Equal("geneticdevice,healthscanner,Medical,prosthetic", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "medcab") }));
            Assert.Equal("ammobox,armor,defensebotammo,defensiveitem,handlocker,helmet,Weapon", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "armcab") }));
            string toxTags = AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "toxcabinet") });
            Assert.Contains("poison", toxTags);
            Assert.Contains("huskeggs", toxTags);
            Assert.DoesNotContain("toxin", toxTags);
            Assert.Equal("oxygensource,weldingfuel", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "oxygentankshelf") }));
            Assert.Equal("railgunammo", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "railgunshellrack") }));
            Assert.Equal("Electrical,tool,weldingfuel", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "engcab") }));
            Assert.Equal("fertilizer,plantitem,seed", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "plantcontainer") }));
            Assert.Equal("Diving", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "divingcab") }));
            Assert.Equal("Fuel,fuelrod", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "reactorcab") }));
            Assert.Equal("Material,ore", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "mineralcab") }));
            Assert.Equal("edibleplantitem,monsterfood,vanillafooditem", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "foodcontainer") }));
            Assert.Contains("hammerheadribs", AutoZoningService.ComputeTags(new[] { MakeCab("custom_cab", "container", "fishcontainer") }));

            // Catch-all submarine tags are ignored
            Assert.Equal(string.Empty, AutoZoningService.ComputeTags(new[] { MakeCab("steelcabinet", "container", "crewcab", "storagecab", "supplycab") }));

            // Unknown custom cabinet tag must never leak raw into AllowTags
            Assert.Equal(string.Empty, AutoZoningService.ComputeTags(new[] { MakeCab("mod_box", "container", "my_custom_locker_xyz") }));
        }

        [Fact]
        public void ShouldReclaimInNonPickupRebalance_RespectsRoleAndFilters()
        {
            // BufferIn always drains non-kept items
            var buffer = new XeBusConfig { Role = XeBusRole.BufferIn };
            Assert.True(XeStorageService.ShouldReclaimInNonPickupRebalance(buffer, matchedKeepRule: false, matchesCabinetFilter: true));
            Assert.False(XeStorageService.ShouldReclaimInNonPickupRebalance(buffer, matchedKeepRule: true, matchesCabinetFilter: false));

            // Plain unfiltered Storage cabinet without KeepList never drains
            var plainStorage = new XeBusConfig { Role = XeBusRole.Storage };
            Assert.False(XeStorageService.ShouldReclaimInNonPickupRebalance(plainStorage, matchedKeepRule: false, matchesCabinetFilter: true));

            // Filtered Storage cabinet only reclaims misplaced items (not matching filter and not kept)
            var medStorage = new XeBusConfig { Role = XeBusRole.Storage, AllowTags = "Medical" };
            Assert.False(XeStorageService.ShouldReclaimInNonPickupRebalance(medStorage, matchedKeepRule: false, matchesCabinetFilter: true));
            Assert.True(XeStorageService.ShouldReclaimInNonPickupRebalance(medStorage, matchedKeepRule: false, matchesCabinetFilter: false));
            Assert.False(XeStorageService.ShouldReclaimInNonPickupRebalance(medStorage, matchedKeepRule: true, matchesCabinetFilter: false));

            // Keep-Only Storage cabinet (no filter) reclaims items not on KeepList
            var keepOnly = new XeBusConfig { Role = XeBusRole.Storage, KeepList = "wrench:1" };
            Assert.True(XeStorageService.ShouldReclaimInNonPickupRebalance(keepOnly, matchedKeepRule: false, matchesCabinetFilter: true));
            Assert.False(XeStorageService.ShouldReclaimInNonPickupRebalance(keepOnly, matchedKeepRule: true, matchesCabinetFilter: true));
        }

        [Fact]
        public void TerminalInterestTracker_ThrottlesDeltasAt100msAndTracksPerViewer()
        {
            var accounting = new ContainerAccounting();
            var tracker = new TerminalInterestTracker();
            var ironKey = new XeItemKey(new Identifier("iron"), 0);

            accounting.UpdateContainer(new ContainerSnapshot(10, 1, 1, 8, new[] { new ItemSnapshot(ironKey, 100f, 8) }));

            var grid1 = new XeGridSnapshot
            {
                GridId = 1,
                ControllerId = 2,
                Status = XeNetworkStatus.Online,
                BandwidthUsed = 1,
                BandwidthMax = 16
            };

            var snapshots = new List<(ulong Client, XeNetTerminalSnapshot Snap)>();
            var deltas = new List<(ulong Client, XeNetTerminalDelta Delta)>();

            tracker.SetViewer(1UL, terminalId: 500, isViewing: true);
            tracker.Flush(0.016f, _ => grid1, accounting, (c, s) => snapshots.Add((c, s)), (c, d) => deltas.Add((c, d)));

            Assert.Single(snapshots);
            Assert.Empty(deltas);

            // Mutate storage, advance < 100ms -> throttled
            accounting.UpdateContainer(new ContainerSnapshot(10, 1, 2, 8, new[]
            {
                new ItemSnapshot(ironKey, 100f, 8),
                new ItemSnapshot(ironKey, 100f, 8)
            }));
            tracker.Flush(0.05f, _ => grid1, accounting, (c, s) => snapshots.Add((c, s)), (c, d) => deltas.Add((c, d)));
            Assert.Empty(deltas);

            // Advance past 100ms -> delta emitted
            tracker.Flush(0.06f, _ => grid1, accounting, (c, s) => snapshots.Add((c, s)), (c, d) => deltas.Add((c, d)));
            Assert.Single(deltas);
            Assert.Single(deltas[0].Delta.Upserted);
            Assert.Equal(2, deltas[0].Delta.Upserted[0].UsableCount);

            // Remove viewer stops further pushes
            tracker.RemoveViewer(1UL);
            accounting.UpdateContainer(new ContainerSnapshot(10, 1, 0, 8, Array.Empty<ItemSnapshot>()));
            tracker.Flush(0.2f, _ => grid1, accounting, (c, s) => snapshots.Add((c, s)), (c, d) => deltas.Add((c, d)));
            Assert.Single(deltas);
        }

        [Fact]
        public void BusTagMatching_RespectsDenyOverridesAndCategories()
        {
            var allow = XeTagFilter.ParseTokens("Medical, oxygentank");
            var deny = XeTagFilter.ParseTokens("cyanide, poison");

            Assert.True(XeTagFilter.MatchesTokens(
                "bandage",
                "Medical",
                new[] { new Identifier("medical") },
                allow,
                deny));

            Assert.True(XeTagFilter.MatchesTokens(
                "oxygentank",
                "Equipment",
                new[] { new Identifier("oxygensource") },
                allow,
                deny));

            // Deny overrides Allow (same item has Medical category + poison tag)
            Assert.False(XeTagFilter.MatchesTokens(
                "cyanide",
                "Medical, Misc",
                new[] { new Identifier("poison") },
                allow,
                deny));

            // Empty allow accepts everything not denied
            Assert.True(XeTagFilter.MatchesTokens(
                "steel",
                "Material",
                Array.Empty<Identifier>(),
                Array.Empty<string>(),
                deny));
        }

        [Fact]
        public void MountReentrancyGuard_DefersMutationsUntilOutermostScopeExits()
        {
            var guard = new MountReentrancyGuard();
            var log = new List<string>();

            guard.Enter();
            guard.Enter();
            Assert.Equal(2, guard.MountsInUse);

            guard.RunOrQueue(() => log.Add("unmount:10"));
            guard.RunOrQueue(() => log.Add("mount:20"));
            Assert.Empty(log);
            Assert.Equal(2, guard.QueuedCount);

            guard.Exit();
            Assert.Equal(1, guard.MountsInUse);
            Assert.Empty(log); // Still inside outer scope

            guard.Exit();
            Assert.Equal(0, guard.MountsInUse);
            Assert.Equal(0, guard.QueuedCount);
            Assert.Equal(new[] { "unmount:10", "mount:20" }, log);
        }

        [Fact]
        public void TerminalInterestTracker_MarkAllViewersNeedSnapshot_EmitsUpdatedDebugHeaderImmediately()
        {
            var accounting = new ContainerAccounting();
            var tracker = new TerminalInterestTracker();
            var steelKey = new XeItemKey(new Identifier("steel"), 0);
            accounting.UpdateContainer(new ContainerSnapshot(10, 1, 1, 8, new[] { new ItemSnapshot(steelKey, 100f, 8) }));

            var grid = new XeGridSnapshot
            {
                GridId = 1,
                ControllerId = 0,
                Status = XeNetworkStatus.Online,
                BandwidthUsed = 1,
                BandwidthMax = 999,
                IsDebugGrid = false
            };

            var snapshots = new List<(ulong Client, XeNetTerminalSnapshot Snap)>();
            var deltas = new List<(ulong Client, XeNetTerminalDelta Delta)>();

            tracker.SetViewer(1UL, terminalId: 500, isViewing: true);
            tracker.Flush(0.016f, _ => grid, accounting, (c, s) => snapshots.Add((c, s)), (c, d) => deltas.Add((c, d)));
            Assert.Single(snapshots);
            Assert.False(snapshots[0].Snap.Header.IsDebugMode);

            grid.IsDebugGrid = true;
            tracker.MarkAllViewersNeedSnapshot();
            tracker.Flush(0.016f, _ => grid, accounting, (c, s) => snapshots.Add((c, s)), (c, d) => deltas.Add((c, d)));

            Assert.Equal(2, snapshots.Count);
            Assert.True(snapshots[1].Snap.Header.IsDebugMode);
        }

        [Fact]
        public void CabinetRuleCodec_RoundTripsRemapsAndDropsDefaults()
        {
            var rules = new Dictionary<ushort, XeBusConfig>
            {
                [421] = new XeBusConfig(), // default -> omitted
                [422] = new XeBusConfig
                {
                    Priority = 5,
                    Role = XeBusRole.PickupOut,
                    AccessMode = XeAccessMode.WriteOnly,
                    AllowTags = "oxygentank",
                    DenyTags = "poison",
                    EvictEmptyItems = true,
                    AutoCraftMissing = true,
                    StockQuota = "oxygentank:4"
                }
            };

            string json = XeCabinetRuleCodec.Serialize(rules);
            var parsed = XeCabinetRuleCodec.Deserialize(json);
            Assert.Single(parsed);
            Assert.False(parsed.ContainsKey(421));
            Assert.Equal(5, parsed[422].Priority);
            Assert.Equal(XeBusRole.PickupOut, parsed[422].Role);
            Assert.Equal(XeAccessMode.WriteOnly, parsed[422].AccessMode);
            Assert.Equal("oxygentank", parsed[422].AllowTags);
            Assert.Equal("poison", parsed[422].DenyTags);
            Assert.True(parsed[422].EvictEmptyItems);
            Assert.True(parsed[422].AutoCraftMissing);
            Assert.Equal("oxygentank:4", parsed[422].StockQuota);

            string remappedJson = XeCabinetRuleCodec.RemapSerializedRules(json, oldId => oldId == 422 ? (ushort)900 : (ushort)0);
            var remapped = XeCabinetRuleCodec.Deserialize(remappedJson);
            Assert.Single(remapped);
            Assert.True(remapped.ContainsKey(900));
            Assert.Equal(5, remapped[900].Priority);

            Assert.Empty(XeCabinetRuleCodec.Deserialize("{broken"));
        }

        [Fact]
        public void XeCabinetRuleCodec_RemapWithAnchors_PreservesUnmappedCrossSubRulesSafely()
        {
            var rules = new Dictionary<ushort, XeBusConfig>
            {
                [10] = new XeBusConfig { AllowTags = "medical", Priority = 2 },
                [20] = new XeBusConfig { AllowTags = "deepdiving", Priority = 4 }
            };
            var anchors = new Dictionary<ushort, XeCabinetRuleAnchor>
            {
                [10] = new XeCabinetRuleAnchor("medcabinet", "Barsuk", 100f, 50f),
                [20] = new XeCabinetRuleAnchor("divingsuitlocker", "Shuttle", -40f, 12f)
            };

            string json = XeCabinetRuleCodec.SerializeWithAnchors(rules, anchors, null);
            string remappedJson = XeCabinetRuleCodec.RemapSerializedRulesWithAnchors(
                json,
                oldId => oldId == 10 ? (ushort)510 : (ushort)0,
                out var liveRules,
                out var liveAnchors,
                out var pendingExternal);

            Assert.Single(liveRules);
            Assert.Equal("medical", liveRules[510].AllowTags);
            Assert.Equal("medcabinet", liveAnchors[510].PrefabId);

            // Cross-sub container (ID 20) is absent from this submarine's IdRemap: must NOT collide
            // into liveRules under stale ID 20, yet must survive in pendingExternal and re-serialize.
            Assert.False(liveRules.ContainsKey(20));
            Assert.Single(pendingExternal);
            Assert.Equal((ushort)0, pendingExternal[0].CabinetId);
            Assert.Equal("divingsuitlocker", pendingExternal[0].PrefabId);
            Assert.Equal("Shuttle", pendingExternal[0].SubName);
            Assert.Equal("deepdiving", pendingExternal[0].Config.AllowTags);

            var reEntries = XeCabinetRuleCodec.DeserializeEntries(remappedJson);
            Assert.Equal(2, reEntries.Count);
        }

        [Fact]
        public void IsHardLinkSecurityViolation_SeparatesCrossTeamFromTransientDisconnects()
        {
            Assert.True(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.FriendlyNPC, XeLinkFailReason.OutpostProtected));
            Assert.True(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.Team2, XeLinkFailReason.NotSameTeam));
            Assert.True(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.FriendlyNPC, XeLinkFailReason.NotSameTeam));

            // Temporary undock (same team), loading transition (None team), and transient interactable flags stay non-destructive.
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.Team1, XeLinkFailReason.NotSameTeam));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.None, XeLinkFailReason.NotSameTeam));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.None, CharacterTeamType.Team1, XeLinkFailReason.InvalidEntity));
            Assert.False(XenoEnergistics.Network.XeNetworkService.IsHardLinkSecurityViolation(
                CharacterTeamType.Team1, CharacterTeamType.Team1, XeLinkFailReason.None));
        }

        [Fact]
        public void ParseAllowedSlotCombinations_HandlesHandsCombosAndDefaults()
        {
            Assert.Empty(XeItemPolicy.ParseAllowedSlotCombinations(null));
            Assert.Empty(XeItemPolicy.ParseAllowedSlotCombinations(""));
            Assert.Equal(new[] { InvSlotType.Any }, XeItemPolicy.ParseAllowedSlotCombinations("Any"));
            Assert.Equal(new[] { InvSlotType.RightHand, InvSlotType.LeftHand }, XeItemPolicy.ParseAllowedSlotCombinations("RightHand,LeftHand"));
            Assert.Equal(new[] { InvSlotType.RightHand | InvSlotType.LeftHand }, XeItemPolicy.ParseAllowedSlotCombinations("RightHand+LeftHand"));
            Assert.Equal(new[] { InvSlotType.LeftHand | InvSlotType.RightHand }, XeItemPolicy.ParseAllowedSlotCombinations("BothHands"));
            Assert.Equal(new[] { InvSlotType.OuterClothes }, XeItemPolicy.ParseAllowedSlotCombinations("OuterClothes"));
        }

        [Fact]
        public void ContainerAccounting_CollectDeltaSince_PreservesPayloadSummary()
        {
            var accounting = new ContainerAccounting();
            var key = new XeItemKey(new Identifier("smg"), 1, "load:1");
            accounting.UpdateContainer(new ContainerSnapshot(10, 1, 1, 4, new[]
            {
                new ItemSnapshot(key, 100f, 1, payloadSummary: "ammo:18")
            }));

            var delta = accounting.CollectDeltaSince(1, 0UL);
            Assert.Single(delta.Upserted);
            Assert.Equal("ammo:18", delta.Upserted[0].PayloadSummary);
        }
    }
}
