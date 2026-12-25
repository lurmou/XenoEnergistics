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
    public static partial class XeVanillaIntegrationBridge
    {
        private static List<ushort> CollectPlayerSubOnlineGridIds(Character? actor = null)
        {
            var result = new List<(ushort GridId, int FreeSlots)>();
            Submarine? anchorSub = actor?.Submarine ?? Submarine.MainSub;
            if (!Authority.IsServerAuthority || anchorSub == null || XeServices.Network == null)
            {
                return new List<ushort>();
            }

            CharacterTeamType team = actor?.TeamID is { } t && t != CharacterTeamType.None
                ? t
                : anchorSub.TeamID;
            var allowedSubs = new HashSet<Submarine>(anchorSub.GetConnectedSubs());
            var grids = XeServices.Network.GetAllGrids();
            for (int i = 0; i < grids.Count; i++)
            {
                var grid = grids[i];
                if (grid.Status != XeNetworkStatus.Online) { continue; }
                if (actor != null && !XeServices.Network.HasStoragePermission(actor, grid.GridId)) { continue; }
                if (Entity.FindEntityByID(grid.ControllerId) is not Item ctrlItem ||
                    ctrlItem.Removed ||
                    ctrlItem.Submarine == null ||
                    !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(ctrlItem.Submarine, team) ||
                    !allowedSubs.Contains(ctrlItem.Submarine))
                {
                    continue;
                }
                int freeSlots = Math.Max(0, grid.TotalSlots - grid.UsedSlots);
                result.Add((grid.GridId, freeSlots));
            }

            result.Sort((a, b) => b.FreeSlots.CompareTo(a.FreeSlots));
            var ids = new List<ushort>(result.Count);
            for (int i = 0; i < result.Count; i++)
            {
                ids.Add(result[i].GridId);
            }
            return ids;
        }

        private static void OnCargoPurchaseItemsPrefix(
            Identifier storeIdentifier,
            List<PurchasedItem>? itemsToPurchase,
            bool removeFromCrate,
            Client? client)
        {
            _ = removeFromCrate;
            _activeDeliverToXeGridIds = null;
            _activeDeliverToXeClient = null;
            if (!Authority.IsServerAuthority || itemsToPurchase == null || itemsToPurchase.Count == 0) { return; }

            bool hasImmediate = false;
            for (int i = 0; i < itemsToPurchase.Count; i++)
            {
                if (itemsToPurchase[i] is { DeliverImmediately: true, Quantity: > 0 })
                {
                    hasImmediate = true;
                    break;
                }
            }
            if (!hasImmediate) { return; }

            byte clientKey = client?.SessionId ?? 0;
            if (!TryConsumeDeliverToXeIntent(clientKey, storeIdentifier)) { return; }

            var gridIds = CollectPlayerSubOnlineGridIds(client?.Character);
            if (gridIds.Count == 0) { return; }

            _activeDeliverToXeGridIds = gridIds;
            _activeDeliverToXeClient = client;
        }

        private static void OnCargoPurchaseItemsFinalizer()
        {
            _activeDeliverToXeGridIds = null;
            _activeDeliverToXeClient = null;
        }

        private static bool OnDeliverItemsToCharacterPrefix(
            IEnumerable<PurchasedItem>? itemsToSpawn,
            Character? character,
            CargoManager? cargoManager)
        {
            if (!Authority.IsServerAuthority ||
                _activeDeliverToXeGridIds == null ||
                _activeDeliverToXeGridIds.Count == 0 ||
                XeServices.Storage is not XeStorageService storage ||
                itemsToSpawn == null ||
                character == null ||
                character.Removed)
            {
                return true;
            }

            var gridIds = _activeDeliverToXeGridIds;
            Submarine spawnSub = character.Submarine ?? Submarine.MainSub;
            Vector2 spawnPos = character.Position;
            if (XeServices.Network != null)
            {
                var grids = XeServices.Network.GetAllGrids();
                for (int i = 0; i < grids.Count; i++)
                {
                    if (grids[i].GridId == gridIds[0] &&
                        Entity.FindEntityByID(grids[i].ControllerId) is Item ctrlItem &&
                        !ctrlItem.Removed)
                    {
                        spawnSub = ctrlItem.Submarine ?? spawnSub;
                        spawnPos = ctrlItem.Position;
                        break;
                    }
                }
            }

            int depositedCount = 0;
            int overflowCount = 0;

            foreach (var pi in itemsToSpawn)
            {
                if (pi == null || pi.ItemPrefab == null || pi.Quantity <= 0) { continue; }
                pi.Delivered = true;

                for (int i = 0; i < pi.Quantity; i++)
                {
                    var item = new Item(pi.ItemPrefab, spawnPos, spawnSub, 0);
                    if (item.GetComponent<Holdable>() is { Attached: true })
                    {
                        item.Drop(null);
                    }

                    CargoItemSpawnedMethod?.Invoke(null, new object?[] { pi, item, cargoManager });

                    bool deposited = false;
                    for (int g = 0; g < gridIds.Count; g++)
                    {
                        if (storage.TryDepositMachineOutput(gridIds[g], item, out _))
                        {
                            deposited = true;
                            break;
                        }
                    }

                    if (deposited)
                    {
                        depositedCount++;
#if SERVER
                        if (!item.Removed && !item.IsInRemoveQueue)
                        {
                            EmitServerSpawnTree(item);
                        }
#endif
                    }
                    else
                    {
                        overflowCount++;
                        if (!item.Removed)
                        {
                            item.SetTransform(character.SimPosition, 0f, findNewHull: true, setPrevTransform: true, forceSubmarine: character.Submarine);
                            PlaceOverflowItemOnCharacter(item, character);
#if SERVER
                            EmitServerSpawnTree(item);
#endif
                        }
                    }
                }
            }

            if (_activeDeliverToXeClient != null)
            {
                ServerNotifyStoreDeliverResult?.Invoke(_activeDeliverToXeClient, depositedCount, overflowCount);
            }
#if CLIENT
            else
            {
                ShowStoreDeliverNotification(depositedCount, overflowCount);
            }
#endif
            return false;
        }

        private static void PlaceOverflowItemOnCharacter(Item item, Character character)
        {
            if (item == null || item.Removed || character?.Inventory == null) { return; }
            var allowedSlots = item.AllowedSlots.ToList();
            allowedSlots.RemoveAll(slot =>
                (InvSlotType.HealthInterface | InvSlotType.RightHandProsthetic | InvSlotType.LeftHandProsthetic | InvSlotType.RightLegProsthetic | InvSlotType.LeftLegProsthetic).HasFlag(slot));
            if (character.Inventory.TryPutItem(item, null, allowedSlots))
            {
                return;
            }
            foreach (var carried in character.Inventory.AllItemsMod)
            {
                var ic = carried?.OwnInventory?.Container;
                if (ic != null && ic.DrawInventory && ic.IsAccessible() && carried!.OwnInventory!.TryPutItem(item, null, item.AllowedSlots))
                {
                    return;
                }
            }
        }

#if SERVER
        private static void EmitServerSpawnTree(Item root)
        {
            if (root == null || root.Removed || Entity.Spawner == null) { return; }
            Entity.Spawner.CreateNetworkEvent(new EntitySpawner.SpawnEntity(root));
            var ownInv = root.OwnInventory;
            if (ownInv == null) { return; }
            foreach (var child in ownInv.AllItems)
            {
                if (child != null && !child.Removed)
                {
                    EmitServerSpawnTree(child);
                }
            }
        }
#endif

        private static void CollectAvailableVirtualOwnedCounts(Dictionary<Identifier, (int NonEmpty, int Total)> dest)
        {
            dest.Clear();
            if (Authority.IsServerAuthority && XeServices.Storage is XeStorageService storage)
            {
                storage.AccumulatePlayerSubVirtualOwnedCounts(dest);
                return;
            }

            // Pure MP client fallback: read synced cell payloads on player's current/connected subs (no double-count of physical lockers)
            Submarine? anchorSub = Character.Controlled?.Submarine ?? Submarine.MainSub;
            if (anchorSub == null || Item.ItemList == null) { return; }
            CharacterTeamType team = Character.Controlled?.TeamID ?? anchorSub.TeamID;
            var allowedSubs = anchorSub.GetConnectedSubs();
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it == null || it.Removed || it.Submarine == null || !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(it.Submarine, team) || !allowedSubs.Contains(it.Submarine)) { continue; }
                var cell = it.GetComponent<XeStorageCellComponent>();
                if (cell == null) { continue; }
                cell.Store.AccumulateOwnedCounts(dest);
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void OnServerSellItemsPrefix(
            CargoManager __instance,
            Identifier storeIdentifier,
            List<SoldItem>? itemsToSell,
            Client? client)
        {
            if (!Authority.IsServerAuthority || itemsToSell == null || itemsToSell.Count == 0) { return; }
            if (XeServices.Storage is not XeStorageService storage) { return; }

            bool hasCandidate = false;
            for (int i = 0; i < itemsToSell.Count; i++)
            {
                var si = itemsToSell[i];
                if (si != null && !si.Removed && si.ID == 0 && si.Origin == SoldItem.SellOrigin.Submarine)
                {
                    hasCandidate = true;
                    break;
                }
            }
            if (!hasCandidate) { return; }

            var store = GameMain.GameSession?.Campaign?.CurrentLocation?.GetStore(storeIdentifier);
            var campaign = CargoCampaignField?.GetValue(__instance) as CampaignMode;
            if (store == null || campaign == null) { return; }

            var physicalCounts = new Dictionary<ItemPrefab, int>();
            foreach (var phys in __instance.GetSellableItemsFromSub())
            {
                if (phys?.Prefab == null) { continue; }
                physicalCounts.TryGetValue(phys.Prefab, out int prev);
                physicalCounts[phys.Prefab] = prev + 1;
            }

            var sellValues = __instance.GetSellValuesAtCurrentLocation(
                storeIdentifier,
                itemsToSell.Where(s => s?.ItemPrefab != null).Select(s => s.ItemPrefab));
            var soldList = __instance.GetSoldItems(storeIdentifier, true);
            var wallet = campaign.GetWallet(client);
            if (wallet == null) { return; }
            bool anyVirtualSold = false;

            for (int i = 0; i < itemsToSell.Count; i++)
            {
                var si = itemsToSell[i];
                if (si == null || si.Removed || si.ID != 0 || si.Origin != SoldItem.SellOrigin.Submarine || si.ItemPrefab == null)
                {
                    continue;
                }

                if (physicalCounts.TryGetValue(si.ItemPrefab, out int physAvail) && physAvail > 0)
                {
                    physicalCounts[si.ItemPrefab] = physAvail - 1;
                    continue;
                }

                if (!IsSafeVirtualL1SaleOrUpgradePrefab(si.ItemPrefab)) { continue; }
                if (!sellValues.TryGetValue(si.ItemPrefab, out int unitPrice) || unitPrice <= 0) { continue; }
                if (store.Balance < unitPrice) { continue; }

                int consumed = storage.TryConsumePlayerSubVirtualSellableMatching(
                    pf => pf == si.ItemPrefab,
                    1,
                    playerTeam: client?.Character?.TeamID ?? CharacterTeamType.None,
                    excludeOutposts: true,
                    actor: client?.Character);
                if (consumed <= 0) { continue; }

                // Mark Removed=true immediately so BuyBackSoldItems cannot refund marks without restoring virtual stock.
                si.Removed = true;
                soldList?.Add(si);
                store.Balance = Math.Max(0, store.Balance - unitPrice);
                wallet?.Give(unitPrice);

                itemsToSell.RemoveAt(i);
                i--;
                anyVirtualSold = true;
            }

            if (anyVirtualSold)
            {
                if (GameMain.GameSession?.Campaign?.CurrentLocation is { } loc)
                {
                    LocationNotifyStoresChangedMethod?.Invoke(loc, null);
                }
                if (itemsToSell.Count == 0 && CargoOnSoldItemsChangedField?.GetValue(__instance) is NamedEvent<CargoManager> ev)
                {
                    ev.Invoke(__instance);
                }
            }
        }

#if CLIENT
        private static void CollectAvailableVirtualSellableCounts(Dictionary<Identifier, int> dest)
        {
            dest.Clear();
            if (Authority.IsServerAuthority && XeServices.Storage is XeStorageService storage)
            {
                storage.CollectPlayerSubVirtualSellableCounts(
                    dest,
                    playerTeam: Character.Controlled?.TeamID ?? CharacterTeamType.None,
                    excludeOutposts: true,
                    actor: Character.Controlled);
                return;
            }

            // Pure MP client fallback: read synced L1 payloads + clean stateless L2 items on connected player subs.
            Submarine? anchorSub = Character.Controlled?.Submarine ?? Submarine.MainSub;
            if (anchorSub == null || Item.ItemList == null) { return; }
            CharacterTeamType team = Character.Controlled?.TeamID ?? anchorSub.TeamID;
            var allowedSubs = anchorSub.GetConnectedSubs();
            string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it == null || it.Removed || it.Submarine == null || !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(it.Submarine, team) || !allowedSubs.Contains(it.Submarine)) { continue; }
                var cell = it.GetComponent<XeStorageCellComponent>();
                if (cell == null) { continue; }
                cell.Store.CollectL1CountsByIdentifier(dest, keyPredicate: null, usableOnly: true, minCondition10ById: GetMinSellCondition10);
                cell.Store.CollectSellableStatelessVaultCounts(dest, keyPredicate: null, minCondition10ById: GetMinSellCondition10, currentLevelSeed: currentLevelSeed);
            }
        }

        private static bool HasPendingRemovedPlayerOwnedItem()
        {
            if (Submarine.MainSub != null)
            {
                var subItems = Submarine.MainSub.GetItems(alsoFromConnectedSubs: true);
                for (int i = 0; i < subItems.Count; i++)
                {
                    var it = subItems[i];
                    if (it != null && !it.Removed && it.IsInRemoveQueue) { return true; }
                }
            }

            var crew = GameMain.GameSession?.CrewManager?.GetCharacters();
            if (crew != null)
            {
                foreach (var c in crew)
                {
                    var invItems = c?.Inventory?.AllItems;
                    if (invItems == null) { continue; }
                    foreach (var it in invItems)
                    {
                        if (it != null && !it.Removed && it.IsInRemoveQueue) { return true; }
                    }
                }
            }

            return false;
        }

        private static void OnStoreUpdateOwnedItemsPostfix(Store __instance)
        {
            if (__instance == null) { return; }

            if (StoreGetOwnedItemsMethod?.Invoke(__instance, null) is IDictionary ownedDict &&
                StoreItemQuantityType != null &&
                ItemQuantityCtor != null &&
                ItemQuantityAddMethod != null)
            {
                var virtualCounts = new Dictionary<Identifier, (int NonEmpty, int Total)>();
                CollectAvailableVirtualOwnedCounts(virtualCounts);
                foreach (var kvp in virtualCounts)
                {
                    if (!ItemPrefab.Prefabs.TryGet(kvp.Key, out var prefab) || prefab == null) { continue; }
                    int empty = Math.Max(0, kvp.Value.Total - kvp.Value.NonEmpty);
                    int nonEmpty = kvp.Value.NonEmpty;

                    if (ownedDict.Contains(prefab) && ownedDict[prefab] is { } existingQty)
                    {
                        if (nonEmpty > 0) { ItemQuantityAddMethod.Invoke(existingQty, new object[] { nonEmpty, true }); }
                        if (empty > 0) { ItemQuantityAddMethod.Invoke(existingQty, new object[] { empty, false }); }
                    }
                    else
                    {
                        object? qtyObj = null;
                        if (nonEmpty > 0)
                        {
                            qtyObj = ItemQuantityCtor.Invoke(new object[] { nonEmpty, true });
                            if (empty > 0) { ItemQuantityAddMethod.Invoke(qtyObj, new object[] { empty, false }); }
                        }
                        else if (empty > 0)
                        {
                            qtyObj = ItemQuantityCtor.Invoke(new object[] { empty, false });
                        }
                        if (qtyObj != null)
                        {
                            ownedDict[prefab] = qtyObj;
                        }
                    }
                }
            }

            if (GameMain.IsSingleplayer && StoreOwnedItemsUpdateTimerField != null && HasPendingRemovedPlayerOwnedItem())
            {
                // Vanilla Store.Update() triggers UpdateOwnedItems() once ownedItemsUpdateTimer >= 1.5f.
                // Physical items sold via CargoManager are queued for removal and remain visible during the
                // same-frame refresh, so re-arm the timer so the count settles on the very next frame.
                StoreOwnedItemsUpdateTimerField.SetValue(__instance, 1.5f);
            }
        }

        private static bool HasPlayerSubOnlineXeGrid()
        {
            if (Authority.IsServerAuthority)
            {
                return CollectPlayerSubOnlineGridIds().Count > 0;
            }
            if (ClientMessenger.HasAnyCachedOnlineGrid())
            {
                return true;
            }
            Submarine? anchorSub = Character.Controlled?.Submarine ?? Submarine.MainSub;
            if (anchorSub == null || Item.ItemList == null) { return false; }
            CharacterTeamType team = Character.Controlled?.TeamID ?? anchorSub.TeamID;
            var allowedSubs = new HashSet<Submarine>(anchorSub.GetConnectedSubs());
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it == null || it.Removed || it.Submarine == null || !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(it.Submarine, team) || !allowedSubs.Contains(it.Submarine))
                {
                    continue;
                }
                if (it.GetComponent<XeControllerComponent>() is { } ctrl && (ctrl.HasPower || ctrl.IsSupplyingWirelessPower))
                {
                    return true;
                }
            }
            return false;
        }

        public static void ShowStoreDeliverNotification(int depositedCount, int overflowCount)
        {
            if (depositedCount <= 0 && overflowCount <= 0) { return; }
            LocalizedString msg = overflowCount > 0
                ? TextManager.GetWithVariables(
                    "xe.store.delivertoxe.partial",
                    ("%1", depositedCount.ToString()),
                    ("%2", overflowCount.ToString()))
                    .Fallback($"Delivered {depositedCount} item(s) to the XE Terminal; {overflowCount} overflow item(s) moved to inventory")
                : TextManager.GetWithVariable("xe.store.delivertoxe.done", "%1", depositedCount.ToString())
                    .Fallback($"Delivered {depositedCount} purchased item(s) directly to the XE Terminal");

            new GUIMessageBox(
                string.Empty,
                msg,
                Array.Empty<LocalizedString>(),
                null,
                null,
                Alignment.TopLeft,
                GUIMessageBox.Type.InGame,
                string.Empty,
                null,
                "StoreShoppingCrateIcon");
        }

        private static void OnStoreBuyItemsPostfix(Store __instance)
        {
            if (__instance == null) { return; }
            if (StoreDeliveryPromptField?.GetValue(__instance) is not GUIMessageBox prompt) { return; }
            if (prompt.Buttons == null || prompt.Buttons.Count != 2) { return; }
            if (StoreGetActiveStoreMethod?.Invoke(__instance, null) is not Location.StoreInfo activeStore) { return; }
            if (Character.Controlled == null || !HasPlayerSubOnlineXeGrid()) { return; }
            if (prompt.Buttons[0]?.Parent is not GUILayoutGroup buttonLayout) { return; }

            var origDeliverNow = prompt.Buttons[0].OnClicked;
            var origDeliverSub = prompt.Buttons[1].OnClicked;
            Identifier storeId = activeStore.Identifier;

            prompt.Buttons[0].OnClicked = (btn, ud) =>
            {
                ClearDeliverToXeIntent(0);
                return origDeliverNow?.Invoke(btn, ud) ?? true;
            };
            prompt.Buttons[1].OnClicked = (btn, ud) =>
            {
                ClearDeliverToXeIntent(0);
                return origDeliverSub?.Invoke(btn, ud) ?? true;
            };

            int newBtnCount = 3;
            int btnH = GUIStyle.GetComponentStyle("GUIButton")?.Height ?? 35;
            int deltaH = btnH + buttonLayout.AbsoluteSpacing;
            float btnRelW = prompt.Buttons[0].RectTransform.RelativeSize.X;

            buttonLayout.RectTransform.IsFixedSize = false;
            var newLayoutSize = new Point(buttonLayout.Rect.Width, (btnH + buttonLayout.AbsoluteSpacing) * newBtnCount);
            buttonLayout.RectTransform.NonScaledSize = newLayoutSize;
            buttonLayout.RectTransform.MinSize = newLayoutSize;
            buttonLayout.RectTransform.MaxSize = newLayoutSize;
            buttonLayout.RectTransform.IsFixedSize = true;

            int newContentH = prompt.Content.Rect.Height + deltaH;
            prompt.Content.RectTransform.NonScaledSize = new Point(prompt.Content.Rect.Width, newContentH);
            int newInnerH = (int)Math.Max(
                newContentH / Math.Max(0.1f, prompt.Content.RectTransform.RelativeSize.Y),
                newContentH + (int)(50f * GUI.yScale));
            prompt.InnerFrame.RectTransform.NonScaledSize = new Point(prompt.InnerFrame.Rect.Width, newInnerH);

            for (int i = 0; i < prompt.Buttons.Count; i++)
            {
                prompt.Buttons[i].RectTransform.RelativeSize = new Vector2(btnRelW, 1f / newBtnCount);
            }

            var deliverXeBtn = new GUIButton(
                new RectTransform(new Vector2(btnRelW, 1f / newBtnCount), buttonLayout.RectTransform),
                TextManager.Get("xe.store.delivertoxe").Fallback("Deliver to XE Terminal"))
            {
                ToolTip = TextManager.Get("xe.store.delivertoxe.tip")
                    .Fallback("Deposit purchased supplies directly into the submarine's online XE network (overflow goes to inventory)"),
                OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestStoreDeliverToXeIntent(storeId);
                    return origDeliverNow?.Invoke(prompt.Buttons[0], prompt.Buttons[0].UserData) ?? true;
                }
            };
            prompt.Buttons.Add(deliverXeBtn);

            XeUiChromeHelper.FlushLayout(prompt, commitVisible: false);
            if (prompt.Buttons.Any(b => b.TextBlock.TextSize.X > b.Rect.Width))
            {
                for (int i = 0; i < prompt.Buttons.Count; i++)
                {
                    prompt.Buttons[i].RectTransform.RelativeSize = new Vector2(0.95f, 1f / newBtnCount);
                }
            }
            GUITextBlock.AutoScaleAndNormalize(prompt.Buttons.Select(b => b.TextBlock));
            XeUiChromeHelper.FlushLayout(prompt, commitVisible: true);
        }

        [HarmonyPriority(Priority.First)]
        private static void OnStoreRefreshItemsToSellFromSubPrefix(
            Store __instance,
            out List<(PurchasedItem Item, int SavedQuantity)>? __state)
        {
            __state = null;
            if (__instance == null) { return; }
            if (StoreGetActiveStoreMethod?.Invoke(__instance, null) is not Location.StoreInfo activeStore) { return; }
            if (StoreGetCargoManagerMethod?.Invoke(__instance, null) is not CargoManager cargoManager) { return; }
            var crateItems = cargoManager.GetSubCrateItems(activeStore);
            if (crateItems == null || crateItems.Count == 0) { return; }

            var snapshot = new List<(PurchasedItem Item, int SavedQuantity)>(crateItems.Count);
            for (int i = 0; i < crateItems.Count; i++)
            {
                var ci = crateItems[i];
                if (ci != null && !ci.ItemPrefabIdentifier.IsEmpty && ci.Quantity > 0)
                {
                    snapshot.Add((ci, ci.Quantity));
                }
            }
            if (snapshot.Count > 0)
            {
                __state = snapshot;
            }
        }

        private static void OnStoreRefreshItemsToSellFromSubPostfix(
            Store __instance,
            List<(PurchasedItem Item, int SavedQuantity)>? __state)
        {
            if (__instance == null) { return; }
            if (StoreItemsToSellFromSubField?.GetValue(__instance) is not List<PurchasedItem> sellList) { return; }
            if (StoreGetActiveStoreMethod?.Invoke(__instance, null) is not Location.StoreInfo activeStore) { return; }

            var virtualCounts = new Dictionary<Identifier, int>();
            CollectAvailableVirtualSellableCounts(virtualCounts);
            if (virtualCounts.Count > 0)
            {
                var cargoForPrices = StoreGetCargoManagerMethod?.Invoke(__instance, null) as CargoManager;
                var candidatePrefabs = new List<ItemPrefab>();
                foreach (var kvp in virtualCounts)
                {
                    if (!ItemPrefab.Prefabs.TryGet(kvp.Key, out var pf) || pf == null) { continue; }
                    if (!IsSafeVirtualL1SaleOrUpgradePrefab(pf)) { continue; }
                    if (pf.GetPriceInfo(activeStore) is not { Price: > 0 }) { continue; }
                    candidatePrefabs.Add(pf);
                }
                var adjustedSellValues = cargoForPrices != null && candidatePrefabs.Count > 0
                    ? cargoForPrices.GetSellValuesAtCurrentLocation(activeStore.Identifier, candidatePrefabs)
                    : null;

                foreach (var kvp in virtualCounts)
                {
                    if (!ItemPrefab.Prefabs.TryGet(kvp.Key, out var prefab) || prefab == null) { continue; }
                    if (!IsSafeVirtualL1SaleOrUpgradePrefab(prefab)) { continue; }
                    if (prefab.GetPriceInfo(activeStore) is not { Price: > 0 }) { continue; }
                    if (adjustedSellValues != null &&
                        (!adjustedSellValues.TryGetValue(prefab, out int unitSellPrice) || unitSellPrice <= 0))
                    {
                        continue;
                    }

                    var existing = sellList.FirstOrDefault(p => p.ItemPrefab == prefab);
                    if (existing != null)
                    {
                        existing.Quantity += kvp.Value;
                    }
                    else
                    {
                        sellList.Add(new PurchasedItem(prefab, kvp.Value));
                    }
                }
            }

            if (__state != null && __state.Count > 0 &&
                StoreGetCargoManagerMethod?.Invoke(__instance, null) is CargoManager cargoManager)
            {
                var liveCrate = cargoManager.GetSubCrateItems(activeStore, create: true);
                RestorePrunedSellFromSubCrate(liveCrate, sellList, __state);
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void OnClientSellItemsPrefix(
            CargoManager __instance,
            Identifier storeIdentifier,
            List<PurchasedItem>? itemsToSell,
            Store.StoreTab sellingMode)
        {
            if (sellingMode != Store.StoreTab.SellSub || itemsToSell == null || itemsToSell.Count == 0) { return; }
            var store = GameMain.GameSession?.Campaign?.CurrentLocation?.GetStore(storeIdentifier);
            var campaign = CargoCampaignField?.GetValue(__instance) as CampaignMode;
            if (store == null || campaign == null) { return; }

            var virtualCounts = new Dictionary<Identifier, int>();
            CollectAvailableVirtualSellableCounts(virtualCounts);
            if (virtualCounts.Count == 0) { return; }

            var physicalCounts = new Dictionary<ItemPrefab, int>();
            foreach (var phys in __instance.GetSellableItemsFromSub())
            {
                if (phys?.Prefab == null) { continue; }
                physicalCounts.TryGetValue(phys.Prefab, out int prev);
                physicalCounts[phys.Prefab] = prev + 1;
            }

            var sellValues = __instance.GetSellValuesAtCurrentLocation(
                storeIdentifier,
                itemsToSell.Where(p => p?.ItemPrefab != null).Select(p => p.ItemPrefab));
            var soldList = __instance.GetSoldItems(storeIdentifier, true);
            var subCrate = __instance.GetSubCrateItems(storeIdentifier, false);
            byte sellerId = GameMain.IsSingleplayer ? (byte)0 : (GameMain.Client?.SessionId ?? (byte)0);
            bool anyVirtualQueued = false;

            for (int i = itemsToSell.Count - 1; i >= 0; i--)
            {
                var p = itemsToSell[i];
                if (p?.ItemPrefab == null || p.Quantity <= 0 || !IsSafeVirtualL1SaleOrUpgradePrefab(p.ItemPrefab)) { continue; }
                if (!virtualCounts.TryGetValue(p.ItemPrefab.Identifier, out int virtAvail) || virtAvail <= 0) { continue; }
                if (!sellValues.TryGetValue(p.ItemPrefab, out int unitPrice) || unitPrice <= 0) { continue; }

                physicalCounts.TryGetValue(p.ItemPrefab, out int physAvail);
                ComputeSellFromSubSplit(p.Quantity, physAvail, virtAvail, unitPrice, store.Balance, out int physToSell, out int virtToSell);
                if (virtToSell <= 0) { continue; }

                int soldVirt = 0;
                if (GameMain.IsSingleplayer)
                {
                    if (campaign.Bank == null || XeServices.Storage is not XeStorageService storage) { continue; }
                    soldVirt = storage.TryConsumePlayerSubVirtualSellableMatching(
                        pf => pf == p.ItemPrefab,
                        virtToSell);
                    if (soldVirt <= 0) { continue; }

                    for (int n = 0; n < soldVirt; n++)
                    {
                        soldList?.Add(new SoldItem(p.ItemPrefab, 0, true, sellerId, SoldItem.SellOrigin.Submarine));
                    }
                    int payout = soldVirt * unitPrice;
                    store.Balance = Math.Max(0, store.Balance - payout);
                    campaign.Bank.Give(payout);
                }
                else
                {
                    // Native Barotrauma MP SellFromSub packet: ID=0, Origin=Submarine -> resolved authoritatively on Server.
                    soldVirt = virtToSell;
                    var soldEntitiesList = CargoGetSoldEntitiesMethod?.Invoke(__instance, null) as IList;
                    object? localStatus = SellStatusLocalValue;
                    for (int n = 0; n < soldVirt; n++)
                    {
                        soldList?.Add(new SoldItem(p.ItemPrefab, 0, false, sellerId, SoldItem.SellOrigin.Submarine));
                        if (soldEntitiesList != null && SoldEntityPrefabCtor != null && localStatus != null)
                        {
                            soldEntitiesList.Add(SoldEntityPrefabCtor.Invoke(new[] { (object)p.ItemPrefab, localStatus }));
                        }
                    }
                    int payout = soldVirt * unitPrice;
                    store.Balance = Math.Max(0, store.Balance - payout);
                }

                // Decrement sub sell crate so no stale quantity remains in the shopping crate UI.
                if (subCrate != null)
                {
                    var crateItem = subCrate.Find(ci => ci.ItemPrefab == p.ItemPrefab);
                    if (crateItem != null)
                    {
                        crateItem.Quantity -= soldVirt;
                        if (crateItem.Quantity <= 0)
                        {
                            subCrate.Remove(crateItem);
                        }
                    }
                }

                // Subtract only the XE-fulfilled virtual portion so remaining physical + third-party
                // virtual counts (e.g., IO Storage) proceed through vanilla SellItems and partner postfixes.
                p.Quantity = Math.Max(0, p.Quantity - soldVirt);
                if (p.Quantity <= 0)
                {
                    itemsToSell.RemoveAt(i);
                }
                anyVirtualQueued = true;
            }

            if (anyVirtualQueued && itemsToSell.Count == 0 && CargoOnSoldItemsChangedField?.GetValue(__instance) is NamedEvent<CargoManager> ev)
            {
                ev.Invoke(__instance);
            }
        }
#endif
    }
}
