#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    internal static class XeRoomFilterPopover
    {
        public sealed class Config
        {
            public required ushort TerminalId { get; init; }
            public required Vector2 Size { get; init; }
            public required Vector2 Offset { get; init; }
            public required LocalizedString Title { get; init; }
            public required Color TitleColor { get; init; }
            public required LocalizedString Hint { get; init; }
            public required Color HintColor { get; init; }
            public string? TooltipWithNodesKey { get; init; }
            public string? TooltipEmptyKey { get; init; }
            public required Action<string> OnRoomClicked { get; init; }
            public required Action OnClearAllClicked { get; init; }
            public required Action OnCloseClicked { get; init; }
        }

        public static (GUIFrame Popover, XeSubmarineMinimapWidget Map) Build(GUIFrame root, Config config)
        {
            var popover = new GUIFrame(new RectTransform(config.Size, root.RectTransform, Anchor.TopLeft), "GUIFrame")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };
            popover.RectTransform.RelativeOffset = config.Offset;

            // Solid dark matte backing plate inside vanilla GUIFrame bezel to prevent underlying content bleeding through
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.972f), popover.RectTransform, Anchor.Center), null)
            {
                Color = XeUiPalette.PanelDark,
                CanBeFocused = false
            };

            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.93f), popover.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.024f
            };

            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.105f), layout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.61f, 1f), hdr.RectTransform),
                config.Title,
                config.TitleColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var allRoomsBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.27f, 0.88f), hdr.RectTransform),
                TextManager.Get("xe.net.room.all").Fallback("All Rooms"),
                Alignment.Center,
                "GUIButtonSmallFreeScale"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    config.OnClearAllClicked();
                    return true;
                };
            });
            allRoomsBtn.TextBlock.AutoScaleHorizontal = true;

            XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Vector2(0.84f, 0.84f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                Alignment.Center,
                "GUICancelButton"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    config.OnCloseClicked();
                    return true;
                };
            });

            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform),
                config.Hint,
                config.HintColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var mapHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.78f), layout.RectTransform), null)
            {
                CanBeFocused = false
            };
            var map = new XeSubmarineMinimapWidget(config.TerminalId)
            {
                RoomSelectionMode = true,
                OnRoomClicked = config.OnRoomClicked
            };
            if (!string.IsNullOrEmpty(config.TooltipWithNodesKey))
            {
                map.TooltipWithNodesKey = config.TooltipWithNodesKey;
            }
            if (!string.IsNullOrEmpty(config.TooltipEmptyKey))
            {
                map.TooltipEmptyKey = config.TooltipEmptyKey;
            }
            map.Build(mapHost, 1f, showHeader: false);
            return (popover, map);
        }
    }
}
#endif
