using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Compat
{
    public sealed class ExternalStorageCompatTests
    {
        private sealed class FakePascalCaseConditionStorage
        {
            public int SlotIndex { get; set; } = 3;
            public int MaxItemCount { get; set; } = 512;
            public int CurrentItemCount { get; set; } = 42;
            public string ItemIdentifier { get; set; } = "titanium";
            public int QualityStacked { get; set; } = 2;
            public float ConditionStacked { get; set; } = 95f;
            public int SyncCalls { get; private set; }
            public void SyncItemCount() => SyncCalls++;
        }

        private readonly struct FakeLogicalSlotSnapshot
        {
            public readonly int SlotIndex;
            public readonly int PhysicalCount;
            public readonly int VirtualCount;
            public readonly Identifier ItemType;
            public readonly Item? RepresentativeItem;
            public readonly float Condition;
            public readonly int Quality;

            public FakeLogicalSlotSnapshot(
                int slotIndex,
                int physicalCount,
                int virtualCount,
                Identifier itemType,
                Item? representativeItem,
                float condition,
                int quality)
            {
                SlotIndex = slotIndex;
                PhysicalCount = physicalCount;
                VirtualCount = virtualCount;
                ItemType = itemType;
                RepresentativeItem = representativeItem;
                Condition = condition;
                Quality = quality;
            }
        }

        private sealed class FakeSlotStackManager
        {
            public int Capacity { get; set; } = 60;
            public int MaxPerSlot { get; set; } = 1024;
            public bool IsConversionLocked { get; set; }
            public readonly HashSet<int> HighRiskSlots = new();
            public readonly FakeLogicalSlotSnapshot[] Slots;
            public readonly List<(int Slot, string Tag)> FinalizedCalls = new();

            public FakeSlotStackManager()
            {
                Slots = new FakeLogicalSlotSnapshot[Capacity];
                Slots[0] = new FakeLogicalSlotSnapshot(0, 1, 249, "steel".ToIdentifier(), null, 92f, 2);
                Slots[15] = new FakeLogicalSlotSnapshot(15, 1, 0, "copper".ToIdentifier(), null, 100f, 0);
            }

            public FakeLogicalSlotSnapshot BuildLogicalSlotSnapshot(int slotIndex) => Slots[slotIndex];

            public bool HasHighRiskInFlightAtSlot(int slotIndex) => HighRiskSlots.Contains(slotIndex);

            public bool TryConsumeVirtualCount(int slotIndex, int amount, Identifier expectedType, string caller, string callerFile)
            {
                if (slotIndex < 0 || slotIndex >= Slots.Length || amount <= 0) { return false; }
                var cur = Slots[slotIndex];
                if (cur.ItemType != expectedType || cur.VirtualCount < amount) { return false; }
                Slots[slotIndex] = new FakeLogicalSlotSnapshot(
                    slotIndex, cur.PhysicalCount, cur.VirtualCount - amount, cur.ItemType, cur.RepresentativeItem, cur.Condition, cur.Quality);
                return true;
            }

            public bool TryRestoreVirtualCount(int slotIndex, int amount, Identifier itemType, float condition, int quality, string caller, string callerFile)
            {
                if (slotIndex < 0 || slotIndex >= Slots.Length || amount <= 0 || itemType.IsEmpty) { return false; }
                var cur = Slots[slotIndex];
                if (cur.VirtualCount + amount > MaxPerSlot) { return false; }
                Slots[slotIndex] = new FakeLogicalSlotSnapshot(
                    slotIndex, cur.PhysicalCount, cur.VirtualCount + amount, itemType, cur.RepresentativeItem, condition, quality);
                return true;
            }

            public void FinalizeSharedResourceBridgeMutation(IReadOnlyCollection<int> touchedSlots, string debugTag)
            {
                foreach (var s in touchedSlots)
                {
                    FinalizedCalls.Add((s, debugTag));
                }
            }
        }

        private sealed class FakeFieldConditionStorage
        {
            private int slotIndex = 5;
            private int maxItemCount = 1024;
            private int currentItemCount = 108;
            private string itemType = "copper";
            private int qualityStacked = 1;
            private float conditionStacked = 80f;

            public int LiveCount => currentItemCount;
            public int KeepUsed => slotIndex + maxItemCount + qualityStacked + (int)conditionStacked + itemType.Length;
        }

        private sealed class MockDrawerAdapter : IXeExternalStorageAdapter
        {
            public string ModKey => "mock_drawer_mod";
            public readonly Dictionary<object, int> Counts = new();

            public bool IsExternalStorageItem(Item item) => false;

            public void CollectSlots(Item hostItem, List<XeExternalStorageSlot> outSlots)
            {
            }

            public bool TryRefreshSlot(in XeExternalStorageSlot slot, out XeExternalStorageSlot liveSlot)
            {
                if (slot.SlotHandle != null && Counts.TryGetValue(slot.SlotHandle, out int count))
                {
                    liveSlot = new XeExternalStorageSlot(
                        this,
                        slot.HostItem,
                        slot.SlotHandle,
                        slot.PhysicalSlotIndex,
                        slot.MaxCount,
                        count,
                        slot.ItemPrefab,
                        slot.Key,
                        slot.ConditionPercentage,
                        slot.ConditionRaw);
                    return true;
                }
                liveSlot = default;
                return false;
            }

            public bool CanAcceptDeposit(in XeExternalStorageSlot slot, Item incomingItem) => false;
            public bool TryDeposit(in XeExternalStorageSlot slot, Item incomingItem) => false;

            public int TryConsume(in XeExternalStorageSlot slot, int requestedCount)
            {
                if (slot.SlotHandle == null || requestedCount <= 0) { return 0; }
                if (!Counts.TryGetValue(slot.SlotHandle, out int cur) || cur <= 0) { return 0; }
                int take = requestedCount < cur ? requestedCount : cur;
                Counts[slot.SlotHandle] = cur - take;
                return take;
            }
        }

        [Fact]
        public void ConditionStorageBridge_SupportsPascalCaseAndPrivateFields()
        {
            var pascal = new FakePascalCaseConditionStorage();
            Assert.True(XeConditionStorageBridge.TryReadComponentState(
                pascal, out int pSlot, out int pMax, out int pCur, out var pId, out int pQual, out float pCond));
            Assert.Equal(3, pSlot);
            Assert.Equal(512, pMax);
            Assert.Equal(42, pCur);
            Assert.Equal("titanium", pId.Value);
            Assert.Equal(2, pQual);
            Assert.Equal(95f, pCond);
            Assert.True(XeConditionStorageBridge.TrySetComponentCount(pascal, 999));
            Assert.Equal(512, pascal.CurrentItemCount);

            var fields = new FakeFieldConditionStorage();
            Assert.True(fields.KeepUsed > 0);
            Assert.True(XeConditionStorageBridge.TryReadComponentState(
                fields, out int fSlot, out int fMax, out int fCur, out var fId, out int fQual, out float fCond));
            Assert.Equal(5, fSlot);
            Assert.Equal(1024, fMax);
            Assert.Equal(108, fCur);
            Assert.Equal("copper", fId.Value);
            Assert.Equal(1, fQual);
            Assert.Equal(80f, fCond);
            Assert.True(XeConditionStorageBridge.TrySetComponentCount(fields, 73));
            Assert.Equal(73, fields.LiveCount);
            Assert.True(XeConditionStorageBridge.TrySetComponentCount(fields, -10));
            Assert.Equal(0, fields.LiveCount);
        }

        [Fact]
        public void ExternalStorageSlotKey_DistinguishesMultipleSlotsOnSameCabinet()
        {
            var handleA = new object();
            var handleB = new object();

            var keyA = new XeExternalStorageSlotKey(hostItemId: 100, slotHandle: handleA, physicalSlotIndex: 0);
            var keyB = new XeExternalStorageSlotKey(hostItemId: 100, slotHandle: handleB, physicalSlotIndex: 1);
            var keyADup = new XeExternalStorageSlotKey(hostItemId: 100, slotHandle: handleA, physicalSlotIndex: 0);

            Assert.NotEqual(keyA, keyB);
            Assert.Equal(keyA, keyADup);

            var reservations = new Dictionary<XeExternalStorageSlotKey, int>
            {
                [keyA] = 5,
                [keyB] = 17
            };
            Assert.Equal(5, reservations[keyADup]);
            Assert.Equal(17, reservations[keyB]);
            Assert.Equal(2, reservations.Count);
        }

        [Fact]
        public void ExternalStorageRegistry_SupportsRegisterRefreshConsumeAndUnregister()
        {
            var mock = new MockDrawerAdapter();
            var handle = new object();
            mock.Counts[handle] = 25;

            int baselineCount = XeExternalStorageRegistry.GetAdapters().Count;
            XeExternalStorageRegistry.Register(mock);
            try
            {
                Assert.Equal(baselineCount + 1, XeExternalStorageRegistry.GetAdapters().Count);
                Assert.Contains(XeExternalStorageRegistry.GetAdapters(), a => a.ModKey == "mock_drawer_mod");
                Assert.Contains(XeExternalStorageRegistry.GetAdapters(), a => a.ModKey == "item_io_framework");

                var slot = new XeExternalStorageSlot(
                    mock,
                    hostItem: null!,
                    slotHandle: handle,
                    physicalSlotIndex: 2,
                    maxCount: 100,
                    currentCount: 25,
                    itemPrefab: null,
                    key: new XeItemKey("steel".ToIdentifier(), 0),
                    conditionPercentage: 100f,
                    conditionRaw: null);

                int taken = XeExternalStorageRegistry.TryConsume(slot, 9);
                Assert.Equal(9, taken);
                Assert.Equal(16, mock.Counts[handle]);

                Assert.True(mock.TryRefreshSlot(slot, out var refreshed));
                Assert.Equal(16, refreshed.CurrentCount);
            }
            finally
            {
                Assert.True(XeExternalStorageRegistry.Unregister("mock_drawer_mod"));
                Assert.Equal(baselineCount, XeExternalStorageRegistry.GetAdapters().Count);
            }
        }

        [Fact]
        public void IoStorageSlotStackAdapter_ReadsMultiSlotSnapshotsAndMutatesWithSync()
        {
            var mgr = new FakeSlotStackManager();

            Assert.True(IoStorageSlotStackAdapter.TryReadManagerMetadata(mgr, out int cap, out int maxPerSlot, out bool locked));
            Assert.Equal(60, cap);
            Assert.Equal(1024, maxPerSlot);
            Assert.False(locked);

            Assert.True(IoStorageSlotStackAdapter.TryReadSlotSnapshot(
                mgr, 0, out int phys0, out int virt0, out var type0, out _, out float cond0, out int qual0, out bool risk0));
            Assert.Equal(1, phys0);
            Assert.Equal(249, virt0);
            Assert.Equal("steel", type0.Value);
            Assert.Equal(92f, cond0);
            Assert.Equal(2, qual0);
            Assert.False(risk0);

            Assert.True(IoStorageSlotStackAdapter.TryReadSlotSnapshot(
                mgr, 15, out int phys15, out int virt15, out var type15, out _, out float cond15, out int qual15, out _));
            Assert.Equal(1, phys15);
            Assert.Equal(0, virt15);
            Assert.Equal("copper", type15.Value);
            Assert.Equal(100f, cond15);
            Assert.Equal(0, qual15);

            Assert.True(IoStorageSlotStackAdapter.TryReadSlotSnapshot(
                mgr, 59, out int phys59, out int virt59, out var type59, out _, out _, out _, out _));
            Assert.Equal(0, phys59);
            Assert.Equal(0, virt59);
            Assert.True(type59.IsEmpty);

            // Consume virtual overflow and verify sync callback
            Assert.True(IoStorageSlotStackAdapter.TryInvokeConsumeVirtual(mgr, 0, 49, "steel".ToIdentifier()));
            Assert.Equal(200, mgr.Slots[0].VirtualCount);
            Assert.Single(mgr.FinalizedCalls);
            Assert.Equal(0, mgr.FinalizedCalls[0].Slot);

            // Restore virtual overflow, verify cap check and sync callback
            Assert.True(IoStorageSlotStackAdapter.TryInvokeRestoreVirtual(mgr, 0, 12, "steel".ToIdentifier(), 92f, 2));
            Assert.Equal(212, mgr.Slots[0].VirtualCount);
            Assert.Equal(2, mgr.FinalizedCalls.Count);
            Assert.False(IoStorageSlotStackAdapter.TryInvokeRestoreVirtual(mgr, 0, 999, "steel".ToIdentifier(), 92f, 2));
            Assert.Equal(212, mgr.Slots[0].VirtualCount);

            // Reject when high-risk in-flight or conversion-locked
            mgr.HighRiskSlots.Add(0);
            Assert.False(IoStorageSlotStackAdapter.TryInvokeConsumeVirtual(mgr, 0, 1, "steel".ToIdentifier()));
            Assert.False(IoStorageSlotStackAdapter.TryInvokeRestoreVirtual(mgr, 0, 1, "steel".ToIdentifier(), 92f, 2));
            mgr.HighRiskSlots.Clear();

            mgr.IsConversionLocked = true;
            Assert.False(IoStorageSlotStackAdapter.TryInvokeConsumeVirtual(mgr, 0, 1, "steel".ToIdentifier()));
            Assert.False(IoStorageSlotStackAdapter.TryInvokeRestoreVirtual(mgr, 0, 1, "steel".ToIdentifier(), 92f, 2));
            Assert.Equal(212, mgr.Slots[0].VirtualCount);
        }

        [Fact]
        public void ExternalStorageSlotKey_DistinguishesMultipleSlotsOnSingleSlotStackManager()
        {
            var singleManager = new object();
            var key0 = new XeExternalStorageSlotKey(hostItemId: 42, slotHandle: singleManager, physicalSlotIndex: 0);
            var key15 = new XeExternalStorageSlotKey(hostItemId: 42, slotHandle: singleManager, physicalSlotIndex: 15);
            var key59 = new XeExternalStorageSlotKey(hostItemId: 42, slotHandle: singleManager, physicalSlotIndex: 59);
            var key15Dup = new XeExternalStorageSlotKey(hostItemId: 42, slotHandle: singleManager, physicalSlotIndex: 15);

            Assert.NotEqual(key0, key15);
            Assert.NotEqual(key15, key59);
            Assert.NotEqual(key0, key59);
            Assert.Equal(key15, key15Dup);

            var map = new Dictionary<XeExternalStorageSlotKey, int>
            {
                [key0] = 10,
                [key15] = 20,
                [key59] = 30
            };
            Assert.Equal(3, map.Count);
            Assert.Equal(20, map[key15Dup]);
        }

        [Fact]
        public void ExternalStorageRegistry_IncludesIoStorageAndProtectsDataCarrierTags()
        {
            var adapters = XeExternalStorageRegistry.GetAdapters();
            Assert.Contains(adapters, a => a.ModKey == "item_io_framework");
            Assert.Contains(adapters, a => a.ModKey == "io_storage_slot_stack");

            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(false, new[] { "data_card" }));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(false, new[] { "disposable_data_card" }));
            Assert.True(XeVaultSerializer.IsExternalVirtualStorageSignature(false, new[] { "item_storage_box" }));
            Assert.False(XeVaultSerializer.IsExternalVirtualStorageSignature(false, new[] { "locker", "container" }));
        }

        [Fact]
        public void ConditionStorageBridge_SyncItemCountHelperInvokesMethodWhenPresent()
        {
            var pascal = new FakePascalCaseConditionStorage();
            Assert.Equal(0, pascal.SyncCalls);
            Assert.True(XeConditionStorageBridge.TryInvokeSyncItemCount(pascal));
            Assert.Equal(1, pascal.SyncCalls);

            var fields = new FakeFieldConditionStorage();
            Assert.False(XeConditionStorageBridge.TryInvokeSyncItemCount(fields));
        }

        private sealed class FakeStatefulThirdPartyComponent
        {
            [Serialize("", IsPropertySaveable.Yes)]
            public string CustomState { get; set; } = string.Empty;
        }

        private sealed class FakeStatelessThirdPartyComponent
        {
            [Serialize(0, IsPropertySaveable.No)]
            public int VisualOnly { get; set; }
        }

        [Fact]
        public void VaultSerializer_HasExtraRuntimeTags_IgnoresEmptyAndBenignAndDetectsModdedTags()
        {
            var prefabTags = new HashSet<Identifier> { "smallitem".ToIdentifier(), "medical".ToIdentifier() };

            Assert.False(XeVaultSerializer.HasExtraRuntimeTags(null, prefabTags));
            Assert.False(XeVaultSerializer.HasExtraRuntimeTags(System.Array.Empty<Identifier>(), prefabTags));
            Assert.False(XeVaultSerializer.HasExtraRuntimeTags(new[] { "smallitem".ToIdentifier() }, prefabTags));
            Assert.False(XeVaultSerializer.HasExtraRuntimeTags(new[] { "allowcleanup".ToIdentifier(), Tags.IgnoredByAI }, prefabTags));

            Assert.True(XeVaultSerializer.HasExtraRuntimeTags(new[] { "nt_blood_o_neg".ToIdentifier() }, prefabTags));
            Assert.True(XeVaultSerializer.HasExtraRuntimeTags(new[] { "smallitem".ToIdentifier(), "custom_mod_state".ToIdentifier() }, prefabTags));
        }

        [Fact]
        public void VaultSerializer_HasCustomRuntimeText_DetectsOverrideAndDescriptionTag()
        {
            Assert.False(XeVaultSerializer.HasCustomRuntimeText(null, null, null, null, "Vanilla desc"));
            Assert.False(XeVaultSerializer.HasCustomRuntimeText("", "", "", "", "Vanilla desc"));
            Assert.False(XeVaultSerializer.HasCustomRuntimeText("", "", "", "Vanilla desc", "Vanilla desc"));

            Assert.True(XeVaultSerializer.HasCustomRuntimeText("itemdescription.custom", null, null, "Vanilla desc", "Vanilla desc"));
            Assert.True(XeVaultSerializer.HasCustomRuntimeText(null, "Renamed Med", null, "Vanilla desc", "Vanilla desc"));
            Assert.True(XeVaultSerializer.HasCustomRuntimeText(null, null, "Overridden desc", "Vanilla desc", "Vanilla desc"));
            Assert.True(XeVaultSerializer.HasCustomRuntimeText(null, null, null, "Mutated desc", "Vanilla desc"));
        }

        [Fact]
        public void VaultSerializer_HasSaveableSerializedProperties_DistinguishesStatefulAndStatelessComponents()
        {
            Assert.False(XeVaultSerializer.HasSaveableSerializedProperties(null));
            Assert.True(XeVaultSerializer.HasSaveableSerializedProperties(typeof(FakeStatefulThirdPartyComponent)));
            Assert.False(XeVaultSerializer.HasSaveableSerializedProperties(typeof(FakeStatelessThirdPartyComponent)));
        }

        [Fact]
        public void VaultSerializer_CanAutoMigrateVaultNodeToL1_ProtectsCustomMetadataNodes()
        {
            var id = "bandage".ToIdentifier();
            var clean = new XElement("V", new XElement("Item", new XAttribute("identifier", "bandage")));
            Assert.True(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(clean, id, "seed_1"));

            var customMetaFlag = new XElement("V", new XAttribute("xe_custom_meta", "1"), new XElement("Item", new XAttribute("identifier", "bandage")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(customMetaFlag, id, "seed_1"));

            var customDesc = new XElement("V", new XAttribute("xe_desc", "Custom"), new XElement("Item", new XAttribute("identifier", "bandage")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(customDesc, id, "seed_1"));

            var ovName = new XElement("V", new XAttribute("xe_override_name", "CustomName"), new XElement("Item", new XAttribute("identifier", "bandage")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(ovName, id, "seed_1"));

            var ovDesc = new XElement("V", new XAttribute("xe_override_desc", "CustomDesc"), new XElement("Item", new XAttribute("identifier", "bandage")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(ovDesc, id, "seed_1"));

            var descTag = new XElement("V", new XElement("Item", new XAttribute("identifier", "bandage"), new XAttribute("descriptiontag", "custom.tag")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(descTag, id, "seed_1"));

            var healthMult = new XElement("V", new XElement("Item", new XAttribute("identifier", "bandage"), new XAttribute("healthmultiplier", "1.5")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(healthMult, id, "seed_1"));

            var pendingSwap = new XElement("V", new XElement("Item", new XAttribute("identifier", "bandage"), new XAttribute("pendingswap", "plastiseal")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(pendingSwap, id, "seed_1"));

            var upgraded = new XElement("V", new XElement("Item", new XAttribute("identifier", "bandage"), new XElement("Upgrade")));
            Assert.False(XeVaultSerializer.CanAutoMigrateVaultNodeToL1(upgraded, id, "seed_1"));
        }

        [Fact]
        public void PlanExcessReclaim_DrainsVirtualOverflowBeforePhysicalAnchor()
        {
            var duckQuota1 = XeContainerLogicalStock.PlanExcessReclaim(
                physicalUsable: 1, externalVirtual: 14, targetQuota: 1, isListed: true, reclaimUnlisted: true);
            Assert.Equal(14, duckQuota1.VirtualToReclaim);
            Assert.Equal(0, duckQuota1.PhysicalToReclaim);
            Assert.Equal(14, duckQuota1.TotalToReclaim);

            var duckQuota5 = XeContainerLogicalStock.PlanExcessReclaim(
                physicalUsable: 1, externalVirtual: 14, targetQuota: 5, isListed: true, reclaimUnlisted: true);
            Assert.Equal(10, duckQuota5.VirtualToReclaim);
            Assert.Equal(0, duckQuota5.PhysicalToReclaim);

            var duckQuota15 = XeContainerLogicalStock.PlanExcessReclaim(
                physicalUsable: 1, externalVirtual: 14, targetQuota: 15, isListed: true, reclaimUnlisted: true);
            Assert.Equal(0, duckQuota15.VirtualToReclaim);
            Assert.Equal(0, duckQuota15.PhysicalToReclaim);

            var unlistedClear = XeContainerLogicalStock.PlanExcessReclaim(
                physicalUsable: 1, externalVirtual: 14, targetQuota: 0, isListed: false, reclaimUnlisted: true);
            Assert.Equal(14, unlistedClear.VirtualToReclaim);
            Assert.Equal(1, unlistedClear.PhysicalToReclaim);

            var unlistedKeep = XeContainerLogicalStock.PlanExcessReclaim(
                physicalUsable: 1, externalVirtual: 14, targetQuota: 0, isListed: false, reclaimUnlisted: false);
            Assert.Equal(0, unlistedKeep.TotalToReclaim);

            var physicalOnlyExcess = XeContainerLogicalStock.PlanExcessReclaim(
                physicalUsable: 3, externalVirtual: 0, targetQuota: 1, isListed: true, reclaimUnlisted: true);
            Assert.Equal(0, physicalOnlyExcess.VirtualToReclaim);
            Assert.Equal(2, physicalOnlyExcess.PhysicalToReclaim);
        }

        [Fact]
        public void IoStorageSlotStackAdapter_CanAcceptDepositProfile_EnforcesVirtualizationInvariants()
        {
            // Non-stackable prefab must be rejected
            Assert.False(IoStorageSlotStackAdapter.CanAcceptDepositProfile(
                prefabMaxStackSize: 1, incomingCondPct: 100f, slotCondPct: 100f,
                currentVirtualCount: 5, physicalCount: 1, maxPerSlot: 1024, isLocked: false, hasHighRisk: false));

            // Slightly degraded oxygen tank (98.5%) must NOT be forced into a 100% virtual slot
            Assert.False(IoStorageSlotStackAdapter.CanAcceptDepositProfile(
                prefabMaxStackSize: 8, incomingCondPct: 98.5f, slotCondPct: 100f,
                currentVirtualCount: 5, physicalCount: 1, maxPerSlot: 1024, isLocked: false, hasHighRisk: false));

            // Full 100% stackable item accepted
            Assert.True(IoStorageSlotStackAdapter.CanAcceptDepositProfile(
                prefabMaxStackSize: 8, incomingCondPct: 100f, slotCondPct: 100f,
                currentVirtualCount: 5, physicalCount: 1, maxPerSlot: 1024, isLocked: false, hasHighRisk: false));

            // Empty 0% tank accepted into empty 0% slot template
            Assert.True(IoStorageSlotStackAdapter.CanAcceptDepositProfile(
                prefabMaxStackSize: 8, incomingCondPct: 0f, slotCondPct: 0f,
                currentVirtualCount: 5, physicalCount: 1, maxPerSlot: 1024, isLocked: false, hasHighRisk: false));

            // Reject when at capacity (virtual + physical >= maxPerSlot), locked, or high-risk in flight
            Assert.False(IoStorageSlotStackAdapter.CanAcceptDepositProfile(
                prefabMaxStackSize: 8, incomingCondPct: 100f, slotCondPct: 100f,
                currentVirtualCount: 1023, physicalCount: 1, maxPerSlot: 1024, isLocked: false, hasHighRisk: false));
            Assert.False(IoStorageSlotStackAdapter.CanAcceptDepositProfile(
                prefabMaxStackSize: 8, incomingCondPct: 100f, slotCondPct: 100f,
                currentVirtualCount: 5, physicalCount: 1, maxPerSlot: 1024, isLocked: true, hasHighRisk: false));
            Assert.False(IoStorageSlotStackAdapter.CanAcceptDepositProfile(
                prefabMaxStackSize: 8, incomingCondPct: 100f, slotCondPct: 100f,
                currentVirtualCount: 5, physicalCount: 1, maxPerSlot: 1024, isLocked: false, hasHighRisk: true));
        }

        [Fact]
        public void IoStorageRealDllMetadata_MatchesAdapterReflectionContract()
        {
            const string ioClientDllPath = @"E:\SteamLibrary\steamapps\common\Barotrauma\LocalMods\IO Storage\bin\Windows\Client\IOStorageClient.dll";
            if (!File.Exists(ioClientDllPath))
            {
                return;
            }

            using var fs = File.OpenRead(ioClientDllPath);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();

            var slotStackMethods = new HashSet<string>(System.StringComparer.Ordinal);
            bool foundType = false;
            foreach (var handle in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(handle);
                if (!string.Equals(md.GetString(td.Name), "SlotStackManager", System.StringComparison.Ordinal))
                {
                    continue;
                }
                foundType = true;
                foreach (var mh in td.GetMethods())
                {
                    slotStackMethods.Add(md.GetString(md.GetMethodDefinition(mh).Name));
                }
                break;
            }

            Assert.True(foundType, "SlotStackManager type not found in IOStorageClient.dll");
            Assert.Contains("BuildLogicalSlotSnapshot", slotStackMethods);
            Assert.Contains("TryConsumeVirtualCount", slotStackMethods);
            Assert.Contains("TryRestoreVirtualCount", slotStackMethods);
            Assert.Contains("HasHighRiskInFlightAtSlot", slotStackMethods);
            Assert.Contains("FinalizeSharedResourceBridgeMutation", slotStackMethods);
        }
    }
}
