#if CLIENT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.Storage;

namespace XenoEnergistics.UI
{
    public sealed partial class XeNetworkManagerTab
    {
        private bool[] ResolveNestedGroupExpansion(
            List<(XeNetBusItemSummary Entry, string NodeKey, List<XeNetBusItemSummary> Children)> treeGroups,
            int extraTypes,
            int rowH,
            int childRowH,
            int rowGap,
            int visibleH)
        {
            var expanded = new bool[treeGroups.Count];
            int usedH = extraTypes > 0 ? (26 + rowGap) : 0;

            for (int g = 0; g < treeGroups.Count; g++)
            {
                var grp = treeGroups[g];
                usedH += rowH + rowGap;
                if (grp.Children.Count > 0 && nestedExpandOverrides.TryGetValue(grp.NodeKey, out bool manual) && manual)
                {
                    expanded[g] = true;
                    usedH += grp.Children.Count * (childRowH + rowGap);
                }
            }

            for (int g = 0; g < treeGroups.Count; g++)
            {
                var grp = treeGroups[g];
                if (grp.Children.Count == 0 || nestedExpandOverrides.ContainsKey(grp.NodeKey)) { continue; }
                int expandDeltaH = grp.Children.Count * (childRowH + rowGap);
                if (visibleH > 0 && usedH + expandDeltaH <= visibleH)
                {
                    expanded[g] = true;
                    usedH += expandDeltaH;
                }
            }

            return expanded;
        }

        private static XeNetBusItemSummary[] CollectLocalBusPreview(
            ushort[] cabIds,
            out int usedSlots,
            out int totalSlots,
            out int extraTypes,
            out int validCabs)
        {
            usedSlots = 0;
            totalSlots = 0;
            extraTypes = 0;
            validCabs = 0;

            if (cabIds.Length == 1)
            {
                if (Entity.FindEntityByID(cabIds[0]) is Item singleCab && !singleCab.Removed)
                {
                    validCabs = 1;
                    return XeCommandBus.BuildBusContentPreview(singleCab, out usedSlots, out totalSlots, out extraTypes, maxPreviewEntries: 40);
                }
                return Array.Empty<XeNetBusItemSummary>();
            }

            var merged = new Dictionary<(Identifier PrefabId, byte Flags), int>();
            for (int c = 0; c < cabIds.Length; c++)
            {
                if (Entity.FindEntityByID(cabIds[c]) is not Item cabItem || cabItem.Removed) { continue; }
                validCabs++;
                var part = XeCommandBus.BuildBusContentPreview(cabItem, out int u, out int t, out _, maxPreviewEntries: 128);
                usedSlots += u;
                totalSlots += t;
                for (int i = 0; i < part.Length; i++)
                {
                    var key = (part[i].PrefabId, part[i].Flags);
                    merged.TryGetValue(key, out int prev);
                    merged[key] = prev + part[i].Count;
                }
            }

            if (merged.Count == 0) { return Array.Empty<XeNetBusItemSummary>(); }

            var list = new List<XeNetBusItemSummary>(merged.Count);
            foreach (var kv in merged)
            {
                list.Add(new XeNetBusItemSummary { PrefabId = kv.Key.PrefabId, Flags = kv.Key.Flags, Count = kv.Value });
            }
            list.Sort((a, b) =>
            {
                static int Rank(byte f) => (f & XeNetBusItemFlags.IoOverflow) != 0 ? 0 : ((f & XeNetBusItemFlags.Nested) != 0 ? 2 : 1);
                int rCmp = Rank(a.Flags).CompareTo(Rank(b.Flags));
                if (rCmp != 0) { return rCmp; }
                int cCmp = b.Count.CompareTo(a.Count);
                return cCmp != 0 ? cCmp : string.Compare(a.PrefabId.Value, b.PrefabId.Value, StringComparison.OrdinalIgnoreCase);
            });

            if (list.Count <= 40) { return list.ToArray(); }
            extraTypes = list.Count - 40;
            return list.GetRange(0, 40).ToArray();
        }

        private static string ResolvePrefabDisplayName(Identifier prefabId)
        {
            if (!prefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) && !string.IsNullOrEmpty(prefab.Name?.Value))
            {
                return prefab.Name.Value;
            }
            return prefabId.Value;
        }

        private void RebuildVirtualDetails(XeNetGridDirectorySync dir, bool force)
        {
            var virt = dir.VirtualContainerIds ?? Array.Empty<ushort>();
            string sig = $"VIRT:{virt.Length}";
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = $"{TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted")} ({virt.Length})";
            }

            string targetKey = "VIRT";
            bool sameTarget = string.Equals(targetKey, lastDetailsTargetKey, StringComparison.Ordinal);
            float prevScroll = sameTarget ? detailsListBox!.BarScroll : 0f;
            lastDetailsTargetKey = targetKey;
            lastDetailsStructureSignature = string.Empty;

            detailsListBox!.ClearChildren();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();
            int width = Math.Max(220, detailsListBox.Content.Rect.Width - 10);
            int limit = Math.Min(virt.Length, 48);
            for (int i = 0; i < limit; i++)
            {
                ushort cabId = virt[i];
                var row = new GUILayoutGroup(new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform, isFixedSize: true), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true
                };
                string label = $"[{GetRoomName(cabId)}] {GetEntityName(cabId, "Container")}";
                new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), row.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var locBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.24f, 0.88f), row.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate"), Alignment.Center, "GUIButtonSmallFreeScale"), _w =>
                {
                    _w.OnClicked = (_, _) =>
                    {
                        LocateEntityById(cabId);
                        return true;
                    };
                });
                locBtn.TextBlock.AutoScaleHorizontal = true;
                XeCabinetLocatorOverlay.AttachHoldPan(locBtn, () => cabId, () => label);
            }

            XeUiKit.FlushListBox(detailsListBox, prevScroll);
        }

        private void UpdateMinimapBeacons()
        {
            bool radarVisible = minimapWidget != null && minimapWidget.Visible;
            bool pickerVisible = roomPickerPopover != null && roomPickerPopover.Visible && roomPickerMap != null;
            if ((!radarVisible && !pickerVisible) || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;
            var beacons = new List<XeMinimapBeacon>();

            if (dir.Drives != null)
            {
                for (int i = 0; i < dir.Drives.Length; i++)
                {
                    var d = dir.Drives[i];
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = d.DriveId,
                        Color = Color.Cyan,
                        Label = GetEntityName(d.DriveId, "Drive"),
                        FillRatio = 0.5f
                    });
                }
            }

            if (dir.Buses != null)
            {
                for (int i = 0; i < dir.Buses.Length; i++)
                {
                    var b = dir.Buses[i];
                    GetBusSlotSummary(b, out int used, out int cap);
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = b.BusId,
                        Color = b.Rule.Role == XeBusRole.PickupOut ? Color.LightGreen : (b.Rule.Role == XeBusRole.BufferIn ? Color.Yellow : Color.LightBlue),
                        Label = GetBusDisplayName(b),
                        FillRatio = cap > 0 ? Math.Clamp((float)used / cap, 0f, 1f) : 0f
                    });
                }
            }

            var driveIdSet = BuildDriveIdSet(dir.Drives);
            if (dir.WirelessApIds != null)
            {
                for (int i = 0; i < dir.WirelessApIds.Length; i++)
                {
                    ushort apId = dir.WirelessApIds[i];
                    if (driveIdSet.Contains(apId)) { continue; }
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = apId,
                        Color = Color.Cyan,
                        Label = GetEntityName(apId, "Wireless AP"),
                        FillRatio = 0.5f
                    });
                }
            }
            if (dir.WirelessBridges != null)
            {
                for (int i = 0; i < dir.WirelessBridges.Length; i++)
                {
                    var br = dir.WirelessBridges[i];
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = br.BridgeId,
                        Color = XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 255),
                        Label = GetEntityName(br.BridgeId, "Wireless Bridge"),
                        FillRatio = 0.5f
                    });
                }
            }
            if (dir.VirtualContainerIds != null)
            {
                for (int i = 0; i < dir.VirtualContainerIds.Length; i++)
                {
                    ushort vid = dir.VirtualContainerIds[i];
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = vid,
                        Color = XeUiPalette.TextSlateCyan,
                        Label = GetEntityName(vid, "Auto-Mounted"),
                        FillRatio = 0.35f
                    });
                }
            }

            if (radarVisible)
            {
                minimapWidget!.SelectedRoomName = leftRoomFilter;
                minimapWidget.SetBeacons(beacons, selectedEntityId);
            }
            if (pickerVisible)
            {
                roomPickerMap!.SelectedRoomName = leftRoomFilter;
                roomPickerMap.SetBeacons(beacons, selectedEntityId);
            }
        }

        // Helpers

        private int GetTerminalSubmarineId()
        {
            return XeGridAnchor.ResolveForTerminal(terminalId, Character.Controlled?.TeamID ?? CharacterTeamType.None).ControllerSubmarine?.ID ?? 0;
        }

        private static bool IsEnergyCellSummary(XeNetCellSummary sum)
        {
            return !sum.PrefabId.IsEmpty &&
                   sum.PrefabId.Value.Contains("energy", StringComparison.OrdinalIgnoreCase);
        }

        private static float ResolveEnergyCellCapacityWMin(Identifier prefabId)
        {
            if (!prefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) && prefab?.ConfigElement != null)
            {
                foreach (var child in prefab.ConfigElement.Elements())
                {
                    if (string.Equals(child.Name.LocalName, "XeEnergyCellComponent", StringComparison.OrdinalIgnoreCase))
                    {
                        return child.GetAttributeFloat("CapacityWMin", 2500f);
                    }
                }
            }
            return 2500f;
        }

        private static Color GetUtilizationColor(float ratio)
        {
            if (ratio >= 0.90f) { return XeUiPalette.WithAlpha(XeUiPalette.StatusRedBorder, 255); }
            if (ratio >= 0.70f) { return XeUiPalette.StatusAmber; }
            return XeUiPalette.AccentTealMid;
        }

        private static int GetEffectiveDriveCapacity(Item driveItem, Inventory inv)
        {
            return driveItem.GetComponent<XeTerminalComponent>() != null
                ? Math.Min(inv.Capacity, 6)
                : inv.Capacity;
        }

        private static void GetDriveSlotUsage(XeNetDriveDirectoryEntry drive, out int occupied, out int cap)
        {
            if (Entity.FindEntityByID(drive.DriveId) is Item driveItem && !driveItem.Removed &&
                driveItem.GetComponent<ItemContainer>()?.Inventory is { } inv)
            {
                cap = GetEffectiveDriveCapacity(driveItem, inv);
                occupied = 0;
                for (int i = 0; i < cap; i++)
                {
                    var it = inv.GetItemAt(i);
                    if (it != null && !it.Removed) { occupied++; }
                }
                return;
            }

            cap = 10;
            occupied = drive.Cells?.Length ?? 0;
        }

        private static void GetBusSlotSummary(XeNetBusDirectoryEntry bus, out int usedSlots, out int totalSlots)
        {
            if (!Authority.IsServerAuthority && (bus.TotalSlots > 0 || bus.UsedSlots > 0))
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
                return;
            }

            usedSlots = 0;
            totalSlots = 0;
            ushort[] ids = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };

            for (int i = 0; i < ids.Length; i++)
            {
                if (Entity.FindEntityByID(ids[i]) is not Item item || item.Removed) { continue; }
                foreach (var ic in item.GetComponents<ItemContainer>())
                {
                    var inv = ic?.Inventory;
                    if (inv == null) { continue; }
                    totalSlots += inv.Capacity;
                    for (int s = 0; s < inv.Capacity; s++)
                    {
                        if (inv.GetItemAt(s) != null) { usedSlots++; }
                    }
                }
            }

            if (totalSlots == 0 && (bus.TotalSlots > 0 || bus.UsedSlots > 0))
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
            }
        }

        private static string GetBusDisplayName(XeNetBusDirectoryEntry bus)
        {
            if (bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 1)
            {
                return $"{GetEntityName(bus.BusId, "Bus")} ({bus.LinkedContainerIds.Length})";
            }
            return GetEntityName(bus.BusId, "Cabinet");
        }

        private static string GetEntityName(ushort entityId, string fallback) => XeUiPalette.GetEntityName(entityId, fallback);

        private static string GetRoomName(ushort entityId) => XeUiPalette.GetRoomName(entityId);

        private static string FormatSignedPriority(int priority)
        {
            return priority > 0 ? $"+{priority}" : priority.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatPriorityBadge(int priority)
        {
            string val = FormatSignedPriority(priority);
            return TextManager.GetWithVariable("xe.net.priorityval", "%1", val).Fallback($"Pri {val}").Value;
        }

        private static string FormatAccessBadge(XeAccessMode mode)
        {
            return mode switch
            {
                XeAccessMode.ReadOnly => TextManager.Get("xe.net.badge.ro").Fallback("Read").Value,
                XeAccessMode.WriteOnly => TextManager.Get("xe.net.badge.wo").Fallback("Write").Value,
                _ => TextManager.Get("xe.net.badge.rw").Fallback("R/W").Value
            };
        }

        private static string FormatBusRoleBadge(XeNetBusDirectoryEntry bus)
        {
            return bus.Rule.Role switch
            {
                XeBusRole.BufferIn => TextManager.Get("xe.net.badge.buffer").Fallback("Buffer").Value,
                XeBusRole.PickupOut => TextManager.Get("xe.net.badge.pickup").Fallback("Restock").Value,
                _ => !string.IsNullOrWhiteSpace(bus.Rule.AllowTags) || !string.IsNullOrWhiteSpace(bus.Rule.DenyTags)
                    ? TextManager.Get("xe.net.badge.filtered").Fallback("Filter").Value
                    : TextManager.Get("xe.net.badge.storage").Fallback("Store").Value
            };
        }

        private static string FormatChannel(int channel)
        {
            string num = Math.Clamp(channel, 1, 99).ToString("D2", CultureInfo.InvariantCulture);
            return TextManager.GetWithVariable("xe.net.channel", "%1", num).Fallback($"CH {num}").Value;
        }

        private static string BuildDriveSummaryText(XeDriveConfig cfg)
        {
            if (cfg.AccessMode == XeAccessMode.ReadOnly)
            {
                return TextManager.Get("xe.drive.summary.ro").Value;
            }
            string priStr = FormatSignedPriority(cfg.Priority);
            if (cfg.Priority < 0)
            {
                return TextManager.GetWithVariable("xe.drive.summary.lockersfirst", "%1", priStr).Value;
            }
            if (cfg.Priority > 0)
            {
                return TextManager.GetWithVariable("xe.drive.summary.disksfirst", "%1", priStr).Value;
            }
            return TextManager.Get("xe.drive.summary.default").Value;
        }

        private static string BuildBusSummaryText(XeBusConfig cfg)
        {
            string priStr = FormatSignedPriority(cfg.Priority);
            if (cfg.Role == XeBusRole.BufferIn)
            {
                return TextManager.GetWithVariable("xe.bus.summary.bufferin", "%1", priStr).Value;
            }
            if (cfg.Role == XeBusRole.PickupOut)
            {
                return TextManager.GetWithVariable("xe.bus.summary.pickupout", "%1", priStr).Value;
            }

            string acc = FormatAccessBadge(cfg.AccessMode);
            bool hasFilter = !string.IsNullOrWhiteSpace(cfg.AllowTags) || !string.IsNullOrWhiteSpace(cfg.DenyTags);
            string key = hasFilter ? "xe.bus.summary.storagefiltered" : "xe.bus.summary.storage";
            return TextManager.GetWithVariables(key, ("%1", priStr), ("%2", acc)).Value;
        }

        private static bool FindDriveEntry(XeNetGridDirectorySync dir, ushort driveId, out XeNetDriveDirectoryEntry entry)
        {
            var arr = dir.Drives;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].DriveId == driveId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static bool FindBusEntry(XeNetGridDirectorySync dir, ushort busId, out XeNetBusDirectoryEntry entry)
        {
            var arr = dir.Buses;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].BusId == busId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static bool FindBridgeEntry(XeNetGridDirectorySync dir, ushort bridgeId, out XeNetWirelessBridgeEntry entry)
        {
            var arr = dir.WirelessBridges;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].BridgeId == bridgeId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }



        private GUITextBox CreateAutoCommitTextBox(GUILayoutGroup parent, float widthRatio, string tipKey, Action<string> onCommit)
        {
            var box = XeUiKit.Init(XeUiKit.CreateTextBox(
                new RectTransform(new Vector2(widthRatio, 1f), parent.RectTransform),
                string.Empty,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true), _w =>
            {
                _w.OverflowClip = true;
                _w.ToolTip = string.IsNullOrEmpty(tipKey) ? string.Empty : TextManager.Get(tipKey);
            });
            XeUiKit.BindAutoCommitTextBox(box, () => suppressControlEvents, onCommit);
            return box;
        }
    }
}
#endif
