#if CLIENT
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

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

        public static void OnCreateGuiPostfix(MiniMap __instance)
        {
            if (__instance == null || __instance.Item == null || __instance.Item.Removed)
            {
                return;
            }

            if (SearchBarField?.GetValue(__instance) is GUITextBox searchBar)
            {
                searchBar.OnSelected += delegate
                {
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

            if (XeServices.Storage == null ||
                SearchedPrefabField?.GetValue(__instance) is not ItemPrefab searchedPrefab ||
                MiniMapFrameField?.GetValue(__instance) is not GUIComponent miniMapFrame)
            {
                return;
            }

            var sub = __instance.Item.Submarine;
            var drives = XeServices.Storage.FindDrivesHoldingItem(sub, searchedPrefab.Identifier);
            if (drives.Count == 0)
            {
                return;
            }

            var existingBlips = MiniMapBlipsField?.GetValue(__instance) as ImmutableHashSet<Vector2>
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

            MiniMapBlipsField?.SetValue(__instance, builder.ToImmutable());
        }

        private static void AppendVirtualCellItemsToFoundSet(MiniMap miniMap)
        {
            var sub = miniMap.Item?.Submarine;
            if (sub == null || XeServices.Storage == null || ItemsFoundOnSubField == null)
            {
                return;
            }

            var ids = new HashSet<Identifier>();
            XeServices.Storage.CollectVirtualCellItemIdentifiers(sub, ids);
            if (ids.Count == 0)
            {
                return;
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
