#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Rendering;

namespace XenoEnergistics.UI
{
    public readonly struct XeMinimapBeacon
    {
        public ushort EntityId { get; init; }
        public Color Color { get; init; }
        public string Label { get; init; }
        public float FillRatio { get; init; }
    }

    /// <summary>
    /// Interactive submarine hull blueprint radar widget for the Storage &amp; Buses tab.
    /// Renders hull geometry and storage/node beacons; supports hover tooltip, click HUD highlight,
    /// and Hold-to-Pan camera focus onto any beacon.
    /// </summary>
    public sealed class XeSubmarineMinimapWidget
    {
        private readonly struct DrawnHullInfo
        {
            public readonly Rectangle Rect;
            public readonly string RoomName;
            public readonly int NodeCount;

            public DrawnHullInfo(Rectangle rect, string roomName, int nodeCount)
            {
                Rect = rect;
                RoomName = roomName;
                NodeCount = nodeCount;
            }
        }

        private readonly ushort terminalId;
        private readonly List<XeMinimapBeacon> beacons = new();
        private readonly List<(Rectangle HitRect, XeMinimapBeacon Beacon)> drawnBeacons = new();
        private readonly List<DrawnHullInfo> drawnHulls = new();
        private readonly Dictionary<string, int> roomNodeCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Rectangle> roomPrimaryRects = new(StringComparer.OrdinalIgnoreCase);

        private GUIFrame? containerFrame;
        private GUICustomComponent? canvas;
        private ushort selectedEntityId;
        private ushort pressedEntityId;
        private string pressedLabel = string.Empty;
        private string hoveredRoomName = string.Empty;

        public Action<ushort>? OnBeaconClicked { get; set; }
        public Action<string>? OnRoomClicked { get; set; }
        public bool RoomSelectionMode { get; set; }
        public string SelectedRoomName { get; set; } = string.Empty;

        public bool Visible
        {
            get => containerFrame?.Visible ?? false;
            set
            {
                if (containerFrame != null)
                {
                    containerFrame.Visible = value;
                }
            }
        }

        public XeSubmarineMinimapWidget(ushort terminalId)
        {
            this.terminalId = terminalId;
        }

        public static string ResolveHullRoomName(Hull? hull)
        {
            if (hull == null) { return string.Empty; }
            string? raw = hull.DisplayName?.Value;
            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = hull.RoomName;
            }
            if (string.IsNullOrWhiteSpace(raw)) { return string.Empty; }
            string trimmed = raw.Trim();
            if (trimmed.StartsWith("roomname.", StringComparison.OrdinalIgnoreCase))
            {
                return TextManager.Get(trimmed).Fallback(trimmed).Value;
            }
            return trimmed;
        }

        public GUIFrame Build(GUIComponent parent, float heightRatio, bool showHeader = true)
        {
            containerFrame = new GUIFrame(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), "InnerFrameDark");
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), containerFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };

            if (showHeader)
            {
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.14f), layout.RectTransform), TextManager.Get("xe.minimap.title").Fallback("Submarine Spatial Radar"), Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }

            canvas = new GUICustomComponent(new RectTransform(new Vector2(1f, showHeader ? 0.83f : 1f), layout.RectTransform), Draw, Update)
            {
                CanBeFocused = true
            };

            return containerFrame;
        }

        public void SetBeacons(IReadOnlyList<XeMinimapBeacon> items, ushort selectedId = 0)
        {
            beacons.Clear();
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].EntityId != 0)
                    {
                        beacons.Add(items[i]);
                    }
                }
            }
            selectedEntityId = selectedId;
        }

        private void Update(float deltaTime, GUICustomComponent component)
        {
            if (component == null || !component.Visible)
            {
                hoveredRoomName = string.Empty;
                return;
            }

            Vector2 mouse = PlayerInput.MousePosition;
            if (!component.Rect.Contains(mouse))
            {
                hoveredRoomName = string.Empty;
                component.ToolTip = string.Empty;
                if (PlayerInput.PrimaryMouseButtonReleased())
                {
                    pressedEntityId = 0;
                    pressedLabel = string.Empty;
                }
                return;
            }

            // Resolve hovered room from drawn hull polygons
            string hitRoom = string.Empty;
            int hitRoomNodes = 0;
            for (int i = drawnHulls.Count - 1; i >= 0; i--)
            {
                var h = drawnHulls[i];
                if (h.Rect.Contains(mouse))
                {
                    hitRoom = h.RoomName;
                    hitRoomNodes = h.NodeCount;
                    break;
                }
            }
            hoveredRoomName = hitRoom;

            // In RoomSelectionMode (side room-picker popover), clicking anywhere in a room filters to that room
            if (RoomSelectionMode)
            {
                if (!string.IsNullOrEmpty(hitRoom))
                {
                    component.ToolTip = FormatRoomTooltip(hitRoom, hitRoomNodes);
                    if (PlayerInput.PrimaryMouseButtonClicked())
                    {
                        OnRoomClicked?.Invoke(hitRoom);
                    }
                }
                else
                {
                    component.ToolTip = string.Empty;
                }
                return;
            }

            // Embedded radar mode: prioritize clicking a specific node beacon, fallback to clicking a room
            XeMinimapBeacon? hovered = null;
            float bestDistSq = 16f * 16f;
            for (int i = 0; i < drawnBeacons.Count; i++)
            {
                var (r, b) = drawnBeacons[i];
                float dx = mouse.X - r.Center.X;
                float dy = mouse.Y - r.Center.Y;
                float d2 = dx * dx + dy * dy;
                if (d2 <= bestDistSq)
                {
                    bestDistSq = d2;
                    hovered = b;
                }
            }

            if (hovered.HasValue)
            {
                var b = hovered.Value;
                component.ToolTip = b.Label;

                if (PlayerInput.PrimaryMouseButtonDown())
                {
                    pressedEntityId = b.EntityId;
                    pressedLabel = b.Label;
                    XeCabinetLocatorOverlay.BeginHoldPan(b.EntityId, b.Label);
                }
                else if (PlayerInput.PrimaryMouseButtonClicked() || (pressedEntityId == b.EntityId && PlayerInput.PrimaryMouseButtonReleased()))
                {
                    selectedEntityId = b.EntityId;
                    XeCabinetLocatorOverlay.Highlight(new[] { b.EntityId }, b.Label);
                    TerminalViewModel.Instance.SetFeedback(terminalId, Core.XeCommandResult.Ok(1, "xe.msg.located"));
                    OnBeaconClicked?.Invoke(b.EntityId);
                    pressedEntityId = 0;
                    pressedLabel = string.Empty;
                }
            }
            else
            {
                if (PlayerInput.PrimaryMouseButtonReleased())
                {
                    pressedEntityId = 0;
                    pressedLabel = string.Empty;
                }

                if (!string.IsNullOrEmpty(hitRoom))
                {
                    component.ToolTip = FormatRoomTooltip(hitRoom, hitRoomNodes);
                    if (PlayerInput.PrimaryMouseButtonClicked())
                    {
                        OnRoomClicked?.Invoke(hitRoom);
                    }
                }
                else
                {
                    component.ToolTip = string.Empty;
                }
            }
        }

        private static string FormatRoomTooltip(string roomName, int nodeCount)
        {
            if (nodeCount > 0)
            {
                return TextManager.GetWithVariables("xe.net.room.tipnodes", ("%1", roomName), ("%2", nodeCount.ToString()))
                    .Fallback($"{roomName} · {nodeCount} storage node(s)").Value;
            }
            return TextManager.GetWithVariable("xe.net.room.tipempty", "%1", roomName)
                .Fallback($"{roomName} · No linked containers").Value;
        }

        private void Draw(SpriteBatch sb, GUICustomComponent component)
        {
            drawnBeacons.Clear();
            drawnHulls.Clear();
            roomNodeCounts.Clear();
            roomPrimaryRects.Clear();

            var rect = component.Rect;
            if (rect.Width <= 20 || rect.Height <= 20) { return; }

            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), new Color(7, 13, 20, 245), isFilled: true);
            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), new Color(48, 80, 102, 200), isFilled: false);

            var termItem = Entity.FindEntityByID(terminalId) as Item;
            Submarine? sub = termItem?.Submarine;
            if (sub == null)
            {
                DrawCenteredEmpty(sb, rect);
                return;
            }

            var hulls = sub.GetHulls(alsoFromConnectedSubs: false);
            if (hulls == null || hulls.Count == 0)
            {
                DrawCenteredEmpty(sb, rect);
                return;
            }

            // Count storage nodes per localized room name
            for (int i = 0; i < beacons.Count; i++)
            {
                if (Entity.FindEntityByID(beacons[i].EntityId) is not Item bItem || bItem.Removed || bItem.Submarine != sub)
                {
                    continue;
                }
                string rn = ResolveHullRoomName(bItem.CurrentHull);
                if (!string.IsNullOrEmpty(rn))
                {
                    roomNodeCounts.TryGetValue(rn, out int prev);
                    roomNodeCounts[rn] = prev + 1;
                }
            }

            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minY = float.MaxValue;
            float maxY = float.MinValue;
            for (int i = 0; i < hulls.Count; i++)
            {
                var h = hulls[i];
                if (h == null) { continue; }
                Rectangle r = h.Rect; // Submarine-local Y-up (Y is top, Y - Height is bottom)
                if (r.X < minX) { minX = r.X; }
                if (r.Right > maxX) { maxX = r.Right; }
                float bottomY = r.Y - r.Height;
                if (bottomY < minY) { minY = bottomY; }
                if (r.Y > maxY) { maxY = r.Y; }
            }

            if (maxX <= minX || maxY <= minY)
            {
                DrawCenteredEmpty(sb, rect);
                return;
            }

            const float pad = 12f;
            float availW = Math.Max(10f, rect.Width - pad * 2f);
            float availH = Math.Max(10f, rect.Height - pad * 2f);
            float scale = Math.Min(availW / (maxX - minX), availH / (maxY - minY));
            float drawW = (maxX - minX) * scale;
            float drawH = (maxY - minY) * scale;
            float originX = rect.X + (rect.Width - drawW) * 0.5f;
            float originY = rect.Y + (rect.Height - drawH) * 0.5f;

            Vector2 ToScreen(Vector2 localPos)
            {
                float sx = originX + (localPos.X - minX) * scale;
                float sy = originY + (maxY - localPos.Y) * scale;
                return new Vector2(sx, sy);
            }

            Vector2 mouse = PlayerInput.MousePosition;
            string currentHover = string.Empty;

            // Project all hulls first so multi-hull rooms highlight as one unified room
            for (int i = 0; i < hulls.Count; i++)
            {
                var h = hulls[i];
                if (h == null) { continue; }
                Rectangle hr = h.Rect;
                Vector2 tl = ToScreen(new Vector2(hr.X, hr.Y));
                Vector2 br = ToScreen(new Vector2(hr.Right, hr.Y - hr.Height));
                var box = new Rectangle((int)tl.X, (int)tl.Y, Math.Max(2, (int)(br.X - tl.X)), Math.Max(2, (int)(br.Y - tl.Y)));
                string rn = ResolveHullRoomName(h);
                roomNodeCounts.TryGetValue(rn, out int nodeCount);
                drawnHulls.Add(new DrawnHullInfo(box, rn, nodeCount));

                if (!string.IsNullOrEmpty(rn))
                {
                    if (!roomPrimaryRects.TryGetValue(rn, out var bestRect) ||
                        (long)box.Width * box.Height > (long)bestRect.Width * bestRect.Height)
                    {
                        roomPrimaryRects[rn] = box;
                    }
                    if (rect.Contains(mouse) && box.Contains(mouse))
                    {
                        currentHover = rn;
                    }
                }
            }

            if (string.IsNullOrEmpty(currentHover))
            {
                currentHover = hoveredRoomName;
            }

            // Draw hull blueprint rooms
            for (int i = 0; i < drawnHulls.Count; i++)
            {
                var h = drawnHulls[i];
                bool isFilteredRoom = !string.IsNullOrEmpty(SelectedRoomName) &&
                                      !string.IsNullOrEmpty(h.RoomName) &&
                                      string.Equals(h.RoomName, SelectedRoomName, StringComparison.OrdinalIgnoreCase);
                bool isHoveredRoom = !string.IsNullOrEmpty(currentHover) &&
                                     !string.IsNullOrEmpty(h.RoomName) &&
                                     string.Equals(h.RoomName, currentHover, StringComparison.OrdinalIgnoreCase);
                bool hasNodes = h.NodeCount > 0;

                Color fill;
                Color border;
                float thickness = 1f;
                if (isFilteredRoom)
                {
                    fill = new Color(40, 88, 92, 225);
                    border = new Color(245, 205, 95, 245);
                    thickness = 2f;
                }
                else if (isHoveredRoom)
                {
                    fill = new Color(34, 78, 98, 220);
                    border = new Color(135, 225, 240, 240);
                    thickness = 1.5f;
                }
                else if (hasNodes)
                {
                    fill = new Color(24, 56, 70, 210);
                    border = new Color(85, 168, 195, 210);
                }
                else
                {
                    fill = new Color(13, 24, 32, 185);
                    border = new Color(44, 78, 96, 150);
                }

                GUI.DrawRectangle(sb, h.Rect, fill, isFilled: true);
                GUI.DrawRectangle(sb, h.Rect, border, isFilled: false, thickness: thickness);
            }

            // Draw terminal position marker
            if (termItem != null && !termItem.Removed && termItem.Submarine == sub)
            {
                Vector2 tp = ToScreen(termItem.Position);
                var tr = new Rectangle((int)tp.X - 4, (int)tp.Y - 4, 8, 8);
                GUI.DrawRectangle(sb, tr, Color.White, isFilled: false, thickness: 1.5f);
            }

            // Draw storage / bus / node beacons
            float pulse = 0.65f + 0.35f * MathF.Sin((float)Timing.TotalTime * 5f);

            for (int i = 0; i < beacons.Count; i++)
            {
                var b = beacons[i];
                if (Entity.FindEntityByID(b.EntityId) is not Item item || item.Removed || item.Submarine != sub)
                {
                    continue;
                }

                Vector2 sp = ToScreen(item.Position);
                bool isSel = b.EntityId == selectedEntityId;
                int size = isSel ? 9 : 7;
                var box = new Rectangle((int)(sp.X - size * 0.5f), (int)(sp.Y - size * 0.5f), size, size);
                bool hovered = !RoomSelectionMode && (box.Contains(mouse) || (Math.Abs(mouse.X - sp.X) <= 7f && Math.Abs(mouse.Y - sp.Y) <= 7f));

                Color c = isSel ? Color.Gold : (hovered ? Color.White : b.Color * pulse);
                GUI.DrawRectangle(sb, box, c, isFilled: true);
                if (isSel || hovered)
                {
                    GUI.DrawRectangle(sb, new Rectangle(box.X - 2, box.Y - 2, box.Width + 4, box.Height + 4), Color.Cyan, isFilled: false, thickness: 1.5f);
                }

                drawnBeacons.Add((box, b));
            }

            // Draw clean room name labels on rooms large enough to fit comfortably
            foreach (var kv in roomPrimaryRects)
            {
                string rn = kv.Key;
                Rectangle r = kv.Value;
                if (r.Width < 52 || r.Height < 24) { continue; }

                roomNodeCounts.TryGetValue(rn, out int cnt);
                string label = cnt > 0 ? $"{rn} ({cnt})" : rn;
                Vector2 sz = GUIStyle.SmallFont.MeasureString(label);
                if (sz.X > r.Width - 6)
                {
                    label = rn;
                    sz = GUIStyle.SmallFont.MeasureString(label);
                }
                if (sz.X > r.Width - 6 || sz.Y > r.Height - 4) { continue; }

                bool isFilteredRoom = !string.IsNullOrEmpty(SelectedRoomName) &&
                                      string.Equals(rn, SelectedRoomName, StringComparison.OrdinalIgnoreCase);
                bool isHoveredRoom = !string.IsNullOrEmpty(currentHover) &&
                                     string.Equals(rn, currentHover, StringComparison.OrdinalIgnoreCase);
                Color textColor = isFilteredRoom
                    ? Color.LightGoldenrodYellow
                    : (isHoveredRoom ? Color.White : (cnt > 0 ? new Color(190, 232, 240, 230) : new Color(120, 150, 165, 175)));

                Vector2 pos = new Vector2(r.Center.X - sz.X * 0.5f, r.Y + 4f);
                GUI.DrawString(sb, pos + Vector2.One, label, new Color(0, 0, 0, 180), font: GUIStyle.SmallFont);
                GUI.DrawString(sb, pos, label, textColor, font: GUIStyle.SmallFont);
            }
        }

        private static void DrawCenteredEmpty(SpriteBatch sb, Rectangle rect)
        {
            string msg = TextManager.Get("xe.minimap.empty").Fallback("No submarine hull layout").Value;
            Vector2 sz = GUIStyle.SmallFont.MeasureString(msg);
            GUI.DrawString(sb, new Vector2(rect.Center.X - sz.X * 0.5f, rect.Center.Y - sz.Y * 0.5f), msg, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
        }
    }
}
#endif
