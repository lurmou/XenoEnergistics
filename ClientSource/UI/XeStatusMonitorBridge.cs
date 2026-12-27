#if CLIENT
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Integrates XE ME Drive virtual storage into the vanilla Submarine Status Monitor Item Finder:
    /// merges ME virtual cell items into autocomplete and plots holding drive coordinates on the minimap.
    /// </summary>
    public static class XeStatusMonitorBridge
    {
        private static readonly FieldInfo? SearchBarField = AccessTools.Field(typeof(MiniMap), "searchBar");
        private static readonly FieldInfo? SearchedPrefabField = AccessTools.Field(typeof(MiniMap), "searchedPrefab");
        private static readonly FieldInfo? ItemsFoundOnSubField = AccessTools.Field(typeof(MiniMap), "itemsFoundOnSub");
        private static readonly FieldInfo? MiniMapFrameField = AccessTools.Field(typeof(MiniMap), "miniMapFrame");
        private static readonly FieldInfo? MiniMapBlipsField = AccessTools.Field(typeof(MiniMap), "MiniMapBlips");

        private static bool isSubscribed;
        private static readonly HashSet<Identifier> ClientCatalogCache = new();
        private static readonly Dictionary<Identifier, ushort[]> ClientDriveCache = new();
        private static WeakReference<MiniMap>? lastMiniMapRef;

        public static void Reset()
        {
            if (isSubscribed)
            {
                XeCommandBus.OnStatusMonitorSearchReady -= OnStatusMonitorSearchReady;
                isSubscribed = false;
            }
            ClientCatalogCache.Clear();
            ClientDriveCache.Clear();
            lastMiniMapRef = null;
        }

        private static void EnsureSubscribed()
        {
            if (!isSubscribed)
            {
                XeCommandBus.OnStatusMonitorSearchReady -= OnStatusMonitorSearchReady;
                XeCommandBus.OnStatusMonitorSearchReady += OnStatusMonitorSearchReady;
                isSubscribed = true;
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GUITextBox, object> HookedSearchBars = new();
        private static readonly object HookedMarker = new();

        public static void OnCreateGuiPostfix(MiniMap __instance)
        {
            if (__instance == null || __instance.Item == null || __instance.Item.Removed)
            {
                return;
            }

            EnsureSubscribed();
            if (SearchBarField?.GetValue(__instance) is GUITextBox searchBar && !HookedSearchBars.TryGetValue(searchBar, out _))
            {
                HookedSearchBars.AddOrUpdate(searchBar, HookedMarker);
                searchBar.OnSelected += delegate
                {
                    lastMiniMapRef = new WeakReference<MiniMap>(__instance);
                    if (Authority.IsClientOnly)
                    {
                        XeCommandBus.ClientSendStatusMonitorSearchRequest?.Invoke(Identifier.Empty, true);
                    }
                    AppendVirtualCellItemsToFoundSet(__instance);
                };
            }
        }

        public static void OnSearchItemsPostfix(MiniMap __instance)
        {
            if (__instance == null ||
                __instance.Item == null ||
                __instance.Item.Removed ||
                __instance.Item.Submarine == null)
            {
                return;
            }

            EnsureSubscribed();
            if (SearchedPrefabField?.GetValue(__instance) is not ItemPrefab searchedPrefab ||
                MiniMapFrameField?.GetValue(__instance) is not GUIComponent miniMapFrame)
            {
                return;
            }

            lastMiniMapRef = new WeakReference<MiniMap>(__instance);

            if (Authority.IsClientOnly)
            {
                XeCommandBus.ClientSendStatusMonitorSearchRequest?.Invoke(searchedPrefab.Identifier, false);
                if (ClientDriveCache.TryGetValue(searchedPrefab.Identifier, out var cachedDrives) && cachedDrives.Length > 0)
                {
                    PlotDriveBlips(__instance, __instance.Item.Submarine, miniMapFrame, cachedDrives);
                }
                return;
            }

            if (XeServices.Storage == null) { return; }
            var sub = __instance.Item.Submarine;
            var drives = XeServices.Storage.FindDrivesHoldingItem(sub, searchedPrefab.Identifier);
            if (drives.Count == 0) { return; }
            PlotDriveBlips(__instance, sub, miniMapFrame, drives);
        }

        private static void OnStatusMonitorSearchReady(XeNetStatusMonitorSearchResult packet)
        {
            if (packet.ItemIdentifier.IsEmpty)
            {
                ClientCatalogCache.Clear();
                if (packet.CatalogItemIds != null)
                {
                    for (int i = 0; i < packet.CatalogItemIds.Length; i++)
                    {
                        if (!packet.CatalogItemIds[i].IsEmpty)
                        {
                            ClientCatalogCache.Add(packet.CatalogItemIds[i]);
                        }
                    }
                }
                if (lastMiniMapRef != null && lastMiniMapRef.TryGetTarget(out var map) && map.Item != null && !map.Item.Removed)
                {
                    AppendVirtualCellItemsToFoundSet(map);
                }
                return;
            }

            ushort[] ids = packet.DriveEntityIds ?? Array.Empty<ushort>();
            ClientDriveCache[packet.ItemIdentifier] = ids;
            if (ids.Length > 0 &&
                lastMiniMapRef != null &&
                lastMiniMapRef.TryGetTarget(out var targetMap) &&
                targetMap.Item != null &&
                !targetMap.Item.Removed &&
                targetMap.Item.Submarine != null &&
                SearchedPrefabField?.GetValue(targetMap) is ItemPrefab searchedPrefab &&
                searchedPrefab.Identifier == packet.ItemIdentifier &&
                MiniMapFrameField?.GetValue(targetMap) is GUIComponent frame)
            {
                PlotDriveBlips(targetMap, targetMap.Item.Submarine, frame, ids);
            }
        }

        private static void PlotDriveBlips(MiniMap miniMap, Submarine sub, GUIComponent miniMapFrame, IReadOnlyList<ushort> drives)
        {
            var existingBlips = MiniMapBlipsField?.GetValue(miniMap) as ImmutableHashSet<Vector2>
                ?? ImmutableHashSet<Vector2>.Empty;
            var builder = existingBlips.ToBuilder();

            RectangleF worldBorders = sub.GetDockedBorders(allowDifferentTeam: false);
            worldBorders.Location += sub.WorldPosition;
            RectangleF frame = miniMapFrame.Rect;

            for (int i = 0; i < drives.Count; i++)
            {
                if (Entity.FindEntityByID(drives[i]) is Item driveItem && !driveItem.Removed)
                {
                    var rel = new RelativeEntityRect(worldBorders, driveItem.WorldRect);
                    Vector2 pos = rel.PositionRelativeTo(frame, skipOffset: true) + rel.SizeRelativeTo(frame) / 2f;
                    builder.Add(pos);
                }
            }

            MiniMapBlipsField?.SetValue(miniMap, builder.ToImmutable());
        }

        private static void AppendVirtualCellItemsToFoundSet(MiniMap miniMap)
        {
            var sub = miniMap.Item?.Submarine;
            if (sub == null || ItemsFoundOnSubField == null)
            {
                return;
            }

            IEnumerable<Identifier> ids;
            if (Authority.IsClientOnly)
            {
                if (ClientCatalogCache.Count == 0) { return; }
                ids = ClientCatalogCache;
            }
            else
            {
                if (XeServices.Storage == null) { return; }
                var localIds = new HashSet<Identifier>();
                XeServices.Storage.CollectVirtualCellItemIdentifiers(sub, localIds);
                if (localIds.Count == 0) { return; }
                ids = localIds;
            }

            var current = ItemsFoundOnSubField.GetValue(miniMap) as ImmutableHashSet<ItemPrefab>
                ?? ImmutableHashSet<ItemPrefab>.Empty;
            var builder = current.ToBuilder();

            foreach (var id in ids)
            {
                if (ItemPrefab.Prefabs.TryGet(id, out var prefab) && prefab != null)
                {
                    builder.Add(prefab);
                }
            }

            ItemsFoundOnSubField.SetValue(miniMap, builder.ToImmutable());
        }
    }
}
#endif
