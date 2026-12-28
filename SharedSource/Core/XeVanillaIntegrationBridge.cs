using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;
#if CLIENT
using XenoEnergistics.Net;
using XenoEnergistics.UI;
#endif
using XenoEnergistics.Storage;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Lightweight, on-demand hooks bridging vanilla Barotrauma inventory readers with XE virtual ME cells:
    /// - Store "Owned" counts (Client, zero fake items, zero double-count of linked physical cabinets)
    /// - Outpost Store "Sell from Sub" (SP + MP unified via vanilla SoldItem(ID=0, Origin=Submarine), zero custom net packets, marks Removed=true to block buyback exploits)
    /// - Outpost Mechanic submarine/item upgrades (HasResources + TryTakeResources atomically on SP/Server)
    /// - Submarine.CheckFuel() and AI missing-resource chatter (fuel rods, oxygen tanks, welding fuel, ammo boxes)
    /// Zero per-frame overhead: runs only when those vanilla UI panels, purchases, or rare checks execute.
    /// </summary>
    public static partial class XeVanillaIntegrationBridge
    {
        private static readonly Identifier ReactorFuelTag = new("reactorfuel");
        private static readonly Identifier OxygenSourceTag = new("oxygensource");
        private static readonly Identifier WeldingFuelTag = new("weldingtoolfuel");
        private static readonly Identifier AmmoBoxTag = new("ammobox");
        private static readonly Identifier XeCellTag = new("xe_storage_cell");

        private static readonly MethodInfo? UpgradeGetAppliesMethod =
            AccessTools.Method(typeof(UpgradeResourceCost), nameof(UpgradeResourceCost.AppliesForLevel), new[] { typeof(int) });
        private static readonly MethodInfo? UpgradeMatchesItemMethod =
            AccessTools.Method(typeof(UpgradeResourceCost), nameof(UpgradeResourceCost.MatchesItem), new[] { typeof(Item) });
        private static readonly MethodInfo? UpgradeMatchesPrefabMethod =
            AccessTools.Method(typeof(UpgradeResourceCost), nameof(UpgradeResourceCost.MatchesItem), new[] { typeof(ItemPrefab) });
        private static readonly FieldInfo? UpgradeAmountField =
            AccessTools.Field(typeof(UpgradeResourceCost), "Amount");
        private static readonly MethodInfo? FindAllAllowedSubItemsMethod =
            AccessTools.Method(typeof(CargoManager), "FindAllItemsOnPlayerAndAllowedSubs");
        private static readonly FieldInfo? CargoCampaignField =
            AccessTools.Field(typeof(CargoManager), "campaign");
        private static readonly FieldInfo? CargoOnSoldItemsChangedField =
            AccessTools.Field(typeof(CargoManager), "OnSoldItemsChanged");
        private static readonly MethodInfo? LocationNotifyStoresChangedMethod =
            AccessTools.Method(typeof(Location), "NotifyStoresChanged", Type.EmptyTypes);
        private static readonly MethodInfo? CargoItemSpawnedMethod =
            AccessTools.Method(typeof(CargoManager), "ItemSpawned", new[] { typeof(PurchasedItem), typeof(Item), typeof(CargoManager) });

        private static readonly Dictionary<byte, (Identifier StoreId, double ExpiresAt)> PendingDeliverToXeIntents = new();
        private static List<ushort>? _activeDeliverToXeGridIds;
        private static Client? _activeDeliverToXeClient;

        public static Action<Client, int, int>? ServerNotifyStoreDeliverResult;

#if CLIENT
        private static readonly MethodInfo? CargoGetSoldEntitiesMethod =
            AccessTools.PropertyGetter(typeof(CargoManager), "SoldEntities");
        private static readonly Type? SoldEntityType =
            typeof(CargoManager).GetNestedType("SoldEntity", BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly Type? SellStatusType =
            SoldEntityType?.GetNestedType("SellStatus", BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly ConstructorInfo? SoldEntityPrefabCtor =
            SellStatusType != null ? SoldEntityType?.GetConstructor(new[] { typeof(ItemPrefab), SellStatusType }) : null;
        private static readonly object? SellStatusLocalValue =
            SellStatusType != null && Enum.TryParse(SellStatusType, "Local", out var parsedSellStatus)
                ? parsedSellStatus
                : null;
#endif

        private static int GetMinSellCondition10(Identifier id)
        {
            return ItemPrefab.Prefabs.TryGet(id, out var pf) && pf != null && pf.AllowSellingWhenBroken ? 0 : 900;
        }

        /// <summary>
        /// Validates that every cached reflection binding against Barotrauma.dll / DedicatedServer.dll
        /// exists with the expected static/instance signature. Returns an empty list when all bindings are healthy.
        /// </summary>
        public static IReadOnlyList<string> ValidateReflectionBindings()
        {
            var errors = new List<string>();
            static void Check(List<string> list, string name, object? member, bool? expectStatic = null)
            {
                if (member == null)
                {
                    list.Add($"Missing reflection target: {name}");
                    return;
                }
                if (expectStatic.HasValue)
                {
                    bool? actualStatic = member switch
                    {
                        MethodInfo mi => mi.IsStatic,
                        FieldInfo fi => fi.IsStatic,
                        ConstructorInfo ci => ci.IsStatic,
                        _ => null
                    };
                    if (actualStatic.HasValue && actualStatic.Value != expectStatic.Value)
                    {
                        list.Add($"Static mismatch on {name}: expected IsStatic={expectStatic.Value}, got {actualStatic.Value}");
                    }
                }
            }

            Check(errors, "UpgradeResourceCost.AppliesForLevel", UpgradeGetAppliesMethod, expectStatic: false);
            Check(errors, "UpgradeResourceCost.MatchesItem(Item)", UpgradeMatchesItemMethod, expectStatic: false);
            Check(errors, "UpgradeResourceCost.MatchesItem(ItemPrefab)", UpgradeMatchesPrefabMethod, expectStatic: false);
            Check(errors, "UpgradeResourceCost.Amount", UpgradeAmountField, expectStatic: false);
            Check(errors, "CargoManager.FindAllItemsOnPlayerAndAllowedSubs", FindAllAllowedSubItemsMethod, expectStatic: true);
            Check(errors, "CargoManager.campaign", CargoCampaignField, expectStatic: false);
            Check(errors, "CargoManager.OnSoldItemsChanged", CargoOnSoldItemsChangedField, expectStatic: false);
            Check(errors, "Location.NotifyStoresChanged", LocationNotifyStoresChangedMethod, expectStatic: false);
            Check(errors, "CargoManager.ItemSpawned", CargoItemSpawnedMethod, expectStatic: true);
#if CLIENT
            Check(errors, "CargoManager.get_SoldEntities", CargoGetSoldEntitiesMethod, expectStatic: false);
            Check(errors, "CargoManager+SoldEntity", SoldEntityType);
            Check(errors, "CargoManager+SoldEntity+SellStatus", SellStatusType);
            Check(errors, "CargoManager+SoldEntity(ItemPrefab, SellStatus)", SoldEntityPrefabCtor, expectStatic: false);
            Check(errors, "CargoManager+SoldEntity+SellStatus.Local", SellStatusLocalValue);
            Check(errors, "Store.get_OwnedItems", StoreGetOwnedItemsMethod, expectStatic: false);
            Check(errors, "Store.get_ActiveStore", StoreGetActiveStoreMethod, expectStatic: false);
            Check(errors, "Store.get_CargoManager", StoreGetCargoManagerMethod, expectStatic: false);
            Check(errors, "Store.deliveryPrompt", StoreDeliveryPromptField, expectStatic: false);
            Check(errors, "Store.itemsToSellFromSub", StoreItemsToSellFromSubField, expectStatic: false);
            Check(errors, "Store.ownedItemsUpdateTimer", StoreOwnedItemsUpdateTimerField, expectStatic: false);
            Check(errors, "Store+ItemQuantity", StoreItemQuantityType);
            Check(errors, "Store+ItemQuantity.Add", ItemQuantityAddMethod, expectStatic: false);
            Check(errors, "Store+ItemQuantity(int, bool)", ItemQuantityCtor, expectStatic: false);
#endif
            errors.AddRange(XenoEnergistics.AI.XeCleanupBridge.ValidateReflectionBindings());
            return errors;
        }

#if CLIENT
        private static readonly MethodInfo? StoreGetOwnedItemsMethod =
            AccessTools.PropertyGetter(typeof(Store), "OwnedItems");
        private static readonly MethodInfo? StoreGetActiveStoreMethod =
            AccessTools.PropertyGetter(typeof(Store), "ActiveStore");
        private static readonly MethodInfo? StoreGetCargoManagerMethod =
            AccessTools.PropertyGetter(typeof(Store), "CargoManager");
        private static readonly FieldInfo? StoreDeliveryPromptField =
            AccessTools.Field(typeof(Store), "deliveryPrompt");
        private static readonly FieldInfo? StoreItemsToSellFromSubField =
            AccessTools.Field(typeof(Store), "itemsToSellFromSub");
        private static readonly FieldInfo? StoreOwnedItemsUpdateTimerField =
            AccessTools.Field(typeof(Store), "ownedItemsUpdateTimer");
        private static readonly Type? StoreItemQuantityType =
            typeof(Store).GetNestedType("ItemQuantity", BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo? ItemQuantityAddMethod =
            StoreItemQuantityType?.GetMethod("Add", new[] { typeof(int), typeof(bool) });
        private static readonly ConstructorInfo? ItemQuantityCtor =
            StoreItemQuantityType?.GetConstructor(new[] { typeof(int), typeof(bool) });
#endif

        private static bool TryPatch(Harmony harmony, MethodBase? original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null, HarmonyMethod? finalizer = null)
        {
            return XeHarmonyPatchRunner.TryPatch(harmony, original, prefix: prefix, postfix: postfix, finalizer: finalizer);
        }

        public static void ApplyPatches(Harmony harmony)
        {
            if (harmony == null) { return; }

            var checkFuel = AccessTools.Method(typeof(Submarine), nameof(Submarine.CheckFuel), Type.EmptyTypes);
            TryPatch(harmony, checkFuel, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnSubmarineCheckFuelPostfix)));

            // Upgrade material checks & atomic deduction (Server + SP; HasResources also runs on Client UI preview)
            var hasRes = AccessTools.Method(
                typeof(UpgradeResourceCost),
                nameof(UpgradeResourceCost.HasResources),
                new[] { typeof(IEnumerable<UpgradeResourceCost>), typeof(Character), typeof(int?), typeof(IEnumerable<Item>) });
            TryPatch(harmony, hasRes, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnUpgradeHasResourcesPostfix)));

            var tryTake = AccessTools.Method(
                typeof(UpgradeResourceCost),
                nameof(UpgradeResourceCost.TryTakeResources),
                new[]
                {
                    typeof(IEnumerable<UpgradeResourceCost>),
                    typeof(Character),
                    typeof(IReadOnlyList<ItemPrefab>).MakeByRefType(),
                    typeof(int?)
                });
            // Run at Priority.Last because HarmonyX (0Harmony 2.16) still invokes lower-priority prefixes
            // after an earlier prefix returns false; checking (!__runOriginal && __result) avoids double-consume
            // while still rescuing upgrades when another mod (e.g. IO Storage) sets __result=false on miss.
            TryPatch(
                harmony,
                tryTake,
                prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnUpgradeTryTakeResourcesPrefix)) { priority = Priority.Last });

            // Suppress false AI chatter when virtual ME disks hold ample fuel/oxygen/welding fuel/ammo
            PatchAiReportMethod(harmony, "Barotrauma.AIObjectiveFindDivingGear", "ReportOxygenTankCount", nameof(OnReportOxygenTankCountPrefix));
            PatchAiReportNestedMethod(harmony, "Barotrauma.AIObjectiveFixLeak", "ReportWeldingFuelTankCount", nameof(OnReportWeldingFuelPrefix));
            PatchAiReportNestedMethod(harmony, "Barotrauma.Items.Components.ReactorBase", "ReportFuelRodCount", nameof(OnReportFuelRodPrefix));
            PatchAiReportNestedMethod(harmony, "Barotrauma.Items.Components.Turret", "CheckRemainingAmmo", nameof(OnCheckRemainingAmmoPrefix));

            var serverSellItems = AccessTools.Method(
                typeof(CargoManager),
                nameof(CargoManager.SellItems),
                new[] { typeof(Identifier), typeof(List<SoldItem>), typeof(Client) });
            TryPatch(harmony, serverSellItems, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnServerSellItemsPrefix)));

            var purchaseItems = AccessTools.Method(
                typeof(CargoManager),
                nameof(CargoManager.PurchaseItems),
                new[] { typeof(Identifier), typeof(List<PurchasedItem>), typeof(bool), typeof(Client) });
            TryPatch(
                harmony,
                purchaseItems,
                prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnCargoPurchaseItemsPrefix)),
                finalizer: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnCargoPurchaseItemsFinalizer)));

            var deliverToChar = AccessTools.Method(
                typeof(CargoManager),
                nameof(CargoManager.DeliverItemsToCharacter),
                new[] { typeof(IEnumerable<PurchasedItem>), typeof(Character), typeof(CargoManager) });
            TryPatch(harmony, deliverToChar, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnDeliverItemsToCharacterPrefix)));

#if CLIENT
            var updateOwned = AccessTools.Method(typeof(Store), "UpdateOwnedItems", Type.EmptyTypes);
            TryPatch(harmony, updateOwned, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnStoreUpdateOwnedItemsPostfix)));

            var refreshSellSub = AccessTools.Method(typeof(Store), "RefreshItemsToSellFromSub", Type.EmptyTypes);
            TryPatch(
                harmony,
                refreshSellSub,
                prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnStoreRefreshItemsToSellFromSubPrefix)) { priority = Priority.First },
                postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnStoreRefreshItemsToSellFromSubPostfix)) { priority = Priority.Last });

            var storeBuyItems = AccessTools.Method(typeof(Store), "BuyItems", Type.EmptyTypes);
            TryPatch(harmony, storeBuyItems, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnStoreBuyItemsPostfix)));

            var clientSellItems = AccessTools.Method(
                typeof(CargoManager),
                nameof(CargoManager.SellItems),
                new[] { typeof(Identifier), typeof(List<PurchasedItem>), typeof(Store.StoreTab) });
            TryPatch(harmony, clientSellItems, prefix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnClientSellItemsPrefix)));

            var createMatCosts = AccessTools.Method(
                typeof(UpgradeStore),
                nameof(UpgradeStore.CreateMaterialCostsElement),
                new[] { typeof(GUIListBox), typeof(IEnumerable<UpgradeResourceCost>), typeof(int?), typeof(bool) });
            TryPatch(harmony, createMatCosts, postfix: new HarmonyMethod(typeof(XeVanillaIntegrationBridge), nameof(OnUpgradeCreateMaterialCostsElementPostfix)));
#endif
        }

        private static readonly Dictionary<Identifier, (int NonEmpty, int Total)> ClientVirtualOwnedCache = new();
        private static readonly Dictionary<Identifier, int> ClientVirtualSellableCache = new();
        private static readonly Dictionary<Identifier, int> ClientVirtualUpgradeL1Cache = new();
        private static double _nextClientVirtualStockRequestTime;
        private static bool _hasClientVirtualStockSnapshot;

        internal static event Action? ClientVirtualStockSynced;

        public static bool HasClientVirtualStockSnapshot => _hasClientVirtualStockSnapshot;

        public static void ClearEventHandlers()
        {
            ClientVirtualStockSynced = null;
        }

        public static void ApplyClientVirtualStockSync(XenoEnergistics.Protocol.XeNetStoreVirtualStockSync packet)
        {
            ClientVirtualOwnedCache.Clear();
            if (packet.OwnedEntries != null)
            {
                for (int i = 0; i < packet.OwnedEntries.Length; i++)
                {
                    var e = packet.OwnedEntries[i];
                    if (!e.ItemIdentifier.IsEmpty)
                    {
                        ClientVirtualOwnedCache[e.ItemIdentifier] = (e.NonEmpty, e.Total);
                    }
                }
            }

            ClientVirtualSellableCache.Clear();
            if (packet.SellableEntries != null)
            {
                for (int i = 0; i < packet.SellableEntries.Length; i++)
                {
                    var e = packet.SellableEntries[i];
                    if (!e.ItemIdentifier.IsEmpty && e.Count > 0)
                    {
                        ClientVirtualSellableCache[e.ItemIdentifier] = e.Count;
                    }
                }
            }

            ClientVirtualUpgradeL1Cache.Clear();
            if (packet.UpgradeL1Entries != null)
            {
                for (int i = 0; i < packet.UpgradeL1Entries.Length; i++)
                {
                    var e = packet.UpgradeL1Entries[i];
                    if (!e.ItemIdentifier.IsEmpty && e.Count > 0)
                    {
                        ClientVirtualUpgradeL1Cache[e.ItemIdentifier] = e.Count;
                    }
                }
            }

            _hasClientVirtualStockSnapshot = true;
            try
            {
                ClientVirtualStockSynced?.Invoke();
            }
            catch (Exception ex)
            {
                XeLog.Error($"[XeApi] ClientVirtualStockSynced handler error: {ex.Message}");
            }
        }

        public static bool RequestClientVirtualStockRefresh(bool includeSellable = false)
        {
            if (!Authority.IsClientOnly || XeCommandBus.ClientSendStoreVirtualStockRequest == null)
            {
                return false;
            }
            double now = Timing.TotalTime;
            if (now < _nextClientVirtualStockRequestTime)
            {
                return false;
            }
            _nextClientVirtualStockRequestTime = now + 1.0;
            XeCommandBus.ClientSendStoreVirtualStockRequest.Invoke(includeSellable);
            return true;
        }

        public static bool TryGetClientVirtualOwnedCount(Identifier itemIdentifier, out int totalCount, out int usableCount)
        {
            totalCount = 0;
            usableCount = 0;
            if (itemIdentifier.IsEmpty) { return false; }
            RequestClientVirtualStockIfStale(includeSellable: false);
            if (!_hasClientVirtualStockSnapshot) { return false; }
            if (ClientVirtualOwnedCache.TryGetValue(itemIdentifier, out var pair))
            {
                usableCount = pair.NonEmpty;
                totalCount = pair.Total;
            }
            return true;
        }

        public static IReadOnlyList<XenoEnergistics.Api.XeItemStockSummary> CopyClientVirtualOwnedCounts()
        {
            RequestClientVirtualStockIfStale(includeSellable: false);
            if (!_hasClientVirtualStockSnapshot || ClientVirtualOwnedCache.Count == 0)
            {
                return Array.Empty<XenoEnergistics.Api.XeItemStockSummary>();
            }
            var list = new List<XenoEnergistics.Api.XeItemStockSummary>(ClientVirtualOwnedCache.Count);
            foreach (var kv in ClientVirtualOwnedCache)
            {
                if (kv.Key.IsEmpty || kv.Value.Total <= 0) { continue; }
                list.Add(new XenoEnergistics.Api.XeItemStockSummary(kv.Key, kv.Value.Total, kv.Value.NonEmpty));
            }
            return list;
        }

        private static void RequestClientVirtualStockIfStale(bool includeSellable)
        {
            RequestClientVirtualStockRefresh(includeSellable);
        }

        public static void Reset()
        {
            PendingDeliverToXeIntents.Clear();
            _activeDeliverToXeGridIds = null;
            _activeDeliverToXeClient = null;
            ClientVirtualOwnedCache.Clear();
            ClientVirtualSellableCache.Clear();
            ClientVirtualUpgradeL1Cache.Clear();
            _nextClientVirtualStockRequestTime = 0;
            _hasClientVirtualStockSnapshot = false;
        }

        public static void ArmDeliverToXeIntent(byte clientKey, Identifier storeIdentifier)
        {
            if (storeIdentifier.IsEmpty) { return; }
            PendingDeliverToXeIntents[clientKey] = (storeIdentifier, Timing.TotalTime + 10.0);
        }

        public static void ClearDeliverToXeIntent(byte clientKey)
        {
            PendingDeliverToXeIntents.Remove(clientKey);
        }

        private static bool TryConsumeDeliverToXeIntent(byte clientKey, Identifier storeIdentifier)
        {
            if (!PendingDeliverToXeIntents.TryGetValue(clientKey, out var entry))
            {
                return false;
            }
            PendingDeliverToXeIntents.Remove(clientKey);
            return entry.ExpiresAt >= Timing.TotalTime && entry.StoreId == storeIdentifier;
        }

        /// <summary>
        /// Pure test-friendly helper that restores sell-from-sub crate entries erroneously pruned by
        /// vanilla Store.RefreshItemsToSellFromSub before XE virtual stock was appended.
        /// Reuses the original PurchasedItem instance when re-adding to preserve BuyerCharacterInfoIdentifier.
        /// </summary>
        public static int RestorePrunedSellFromSubCrate(
            IList<PurchasedItem>? liveCrate,
            IReadOnlyList<PurchasedItem>? availableSellList,
            IReadOnlyList<(PurchasedItem Item, int SavedQuantity)>? savedCrate)
        {
            if (liveCrate == null || availableSellList == null || savedCrate == null || savedCrate.Count == 0)
            {
                return 0;
            }

            int restored = 0;
            for (int i = 0; i < savedCrate.Count; i++)
            {
                var (savedItem, savedQty) = savedCrate[i];
                if (savedItem == null || savedItem.ItemPrefabIdentifier.IsEmpty || savedQty <= 0) { continue; }

                int avail = 0;
                for (int a = 0; a < availableSellList.Count; a++)
                {
                    var p = availableSellList[a];
                    if (p != null && p.ItemPrefabIdentifier == savedItem.ItemPrefabIdentifier && p.Quantity > 0)
                    {
                        avail += p.Quantity;
                    }
                }

                int targetQty = Math.Min(savedQty, avail);
                if (targetQty <= 0) { continue; }

                PurchasedItem? live = null;
                for (int l = 0; l < liveCrate.Count; l++)
                {
                    var candidate = liveCrate[l];
                    if (candidate != null && candidate.ItemPrefabIdentifier == savedItem.ItemPrefabIdentifier)
                    {
                        live = candidate;
                        break;
                    }
                }

                if (live != null)
                {
                    if (live.Quantity < targetQty)
                    {
                        restored += targetQty - live.Quantity;
                        live.Quantity = targetQty;
                    }
                }
                else
                {
                    savedItem.Quantity = targetQty;
                    liveCrate.Add(savedItem);
                    restored += targetQty;
                }
            }

            return restored;
        }

        public static bool IsSafeVirtualL1SaleOrUpgradePrefab(ItemPrefab? prefab) => IsSafeVirtualSalePrefab(prefab);

        public static bool IsSafeVirtualSalePrefab(ItemPrefab? prefab)
        {
            if (prefab == null) { return false; }
            if (prefab.Tags.Contains(XeCellTag)) { return false; }
            if (prefab.Identifier.Value.StartsWith("xe_energy_cell", StringComparison.OrdinalIgnoreCase)) { return false; }
            if (prefab.Tags.Contains(Tags.CargoMissionItem)) { return false; }
            if (!prefab.CanBeSold) { return false; }
            return true;
        }

        public static bool IsSafeVirtualUpgradePrefab(ItemPrefab? prefab)
        {
            if (prefab == null) { return false; }
            if (prefab.Tags.Contains(XeCellTag)) { return false; }
            if (prefab.Identifier.Value.StartsWith("xe_energy_cell", StringComparison.OrdinalIgnoreCase)) { return false; }
            if (prefab.Tags.Contains(Tags.CargoMissionItem)) { return false; }
            return true;
        }

        /// <summary>
        /// Pure test-friendly helper checking whether combined physical + virtual quantities cover a required amount
        /// and returning the exact virtual deficit to deduct.
        /// </summary>
        public static bool ComputeUpgradeVirtualDeficit(int required, int physicalAvailable, int virtualAvailable, out int virtualDeficit)
        {
            virtualDeficit = 0;
            int safeReq = Math.Max(0, required);
            int safePhys = Math.Max(0, physicalAvailable);
            int safeVirt = Math.Max(0, virtualAvailable);
            if (safePhys >= safeReq)
            {
                return true;
            }
            int neededFromVirtual = safeReq - safePhys;
            if (safeVirt < neededFromVirtual)
            {
                return false;
            }
            virtualDeficit = neededFromVirtual;
            return true;
        }

        /// <summary>
        /// Splits a requested SellFromSub quantity into physical items (handled by vanilla) and
        /// virtual L1 deficit (clamped by store balance and available L1 stock).
        /// </summary>
        public static void ComputeSellFromSubSplit(
            int requested,
            int physicalAvailable,
            int virtualAvailable,
            int unitPrice,
            int storeBalance,
            out int physToSell,
            out int virtToSell)
        {
            int safeReq = Math.Max(0, requested);
            int safePhys = Math.Max(0, physicalAvailable);
            int safeVirt = Math.Max(0, virtualAvailable);
            int safePrice = Math.Max(0, unitPrice);
            int safeBalance = Math.Max(0, storeBalance);

            physToSell = Math.Min(safeReq, safePhys);
            int maxByBalance = safePrice > 0 ? safeBalance / safePrice : 0;
            int remainingBalanceAfterPhys = Math.Max(0, safeBalance - physToSell * safePrice);
            int maxVirtByBalance = safePrice > 0 ? remainingBalanceAfterPhys / safePrice : 0;
            int remainingReq = safeReq - physToSell;
            virtToSell = Math.Min(remainingReq, Math.Min(safeVirt, Math.Min(maxByBalance, maxVirtByBalance)));
        }

    }
}
