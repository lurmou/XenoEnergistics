#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Display;
using XenoEnergistics.HudOverlay;

namespace XenoEnergistics.UI
{
    public enum XeToastTone
    {
        Ok = 0,
        Undoable = 1,
        Error = 2
    }

    /// <summary>
    /// Compact Barotrauma-native notification pill modeled after vanilla GUIChatMessage bubbles:
    /// rounded translucent dark 9-slice, soft status color, inline Undo link, tiny close icon,
    /// hover-pause timer, and subtle bottom progress line. Position is configured via Alt+H HUD canvas.
    /// </summary>
    public static class XeToastOverlay
    {
        private static GUIFrame? cardFrame;
        private static GUIFrame? progressBarFill;
        private static int progressTrackMaxW;
        private static Action? pendingUndo;
        private static double remainingSeconds;
        private static double totalDurationSeconds;
        private static bool isHovered;

        public static bool IsVisible => cardFrame != null;

        public static void Show(
            string title,
            XeToastTone tone = XeToastTone.Ok,
            Action? undoAction = null,
            string? detail = null,
            double durationSeconds = 0.0)
        {
            if (GUI.Canvas == null || string.IsNullOrWhiteSpace(title)) { return; }

            Close();

            bool hasUndo = undoAction != null;
            bool hasDetail = !string.IsNullOrWhiteSpace(detail);
            pendingUndo = undoAction;
            totalDurationSeconds = durationSeconds > 0.1
                ? durationSeconds
                : (hasUndo ? 6.5 : 3.2);
            remainingSeconds = totalDurationSeconds;

            Color accent = tone switch
            {
                XeToastTone.Error => new Color(235, 108, 98, 255),
                XeToastTone.Undoable => new Color(232, 206, 112, 255),
                _ => new Color(148, 218, 178, 255)
            };
            Color textColor = tone switch
            {
                XeToastTone.Error => new Color(255, 176, 168, 255),
                XeToastTone.Undoable => new Color(242, 224, 152, 255),
                _ => new Color(224, 236, 228, 255)
            };

            var font = GUIStyle.SmallFont ?? GUIStyle.Font;
            string undoText = hasUndo ? TextManager.Get("xe.display.undo").Fallback("Undo").Value : string.Empty;

            int padX = Math.Max(10, GUI.IntScale(12f));
            int padY = Math.Max(5, GUI.IntScale(6f));
            int gap = Math.Max(6, GUI.IntScale(8f));
            int dotSz = Math.Max(6, GUI.IntScale(6f));
            int closeSz = Math.Max(16, GUI.IntScale(18f));
            int rowH = Math.Max(22, GUI.IntScale(24f));

            int titleW = font != null ? (int)MathF.Ceiling(font.MeasureString(title).X) + 6 : GUI.IntScale(140f);
            int undoW = hasUndo && font != null ? Math.Max(GUI.IntScale(40f), (int)MathF.Ceiling(font.MeasureString(undoText).X) + GUI.IntScale(14f)) : 0;
            int detailW = hasDetail && font != null ? (int)MathF.Ceiling(font.MeasureString(detail!).X) + 6 : 0;

            int line1W = dotSz + gap + titleW + (hasUndo ? gap + undoW : 0) + gap + closeSz;
            int innerW = Math.Max(line1W, detailW);
            int sw = Math.Max(320, GameMain.GraphicsWidth);
            int sh = Math.Max(240, GameMain.GraphicsHeight);
            int cardW = Math.Clamp(innerW + padX * 2, GUI.IntScale(150f), Math.Min(GUI.IntScale(420f), sw - 16));
            int cardH = hasDetail ? rowH + GUI.IntScale(18f) + padY * 2 + 3 : rowH + padY * 2 + 2;

            XeHudOverlayController.GetToastAnchorPlacement(out XeHudAnchor hudAnchor, out float offsetX, out float offsetY);
            Anchor guiAnchor = hudAnchor switch
            {
                XeHudAnchor.TopLeft => Anchor.TopLeft,
                XeHudAnchor.TopRight => Anchor.TopRight,
                XeHudAnchor.BottomLeft => Anchor.BottomLeft,
                _ => Anchor.BottomRight
            };
            int padOffsetX = Math.Clamp((int)MathF.Round(offsetX), 6, Math.Max(6, sw - cardW - 6));
            int padOffsetY = Math.Clamp((int)MathF.Round(offsetY), 6, Math.Max(6, sh - cardH - 6));

            // Vanilla GUIChatMessage 9-slice matches Barotrauma's native rounded translucent dark chat bubbles.
            cardFrame = new GUIFrame(
                new RectTransform(new Point(cardW, cardH), GUI.Canvas, guiAnchor, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(padOffsetX, padOffsetY)
                },
                style: "GUIChatMessage")
            {
                Color = new Color(18, 22, 24, 228),
                CanBeFocused = true
            };

            int contentW = Math.Max(80, cardW - padX * 2);
            var col = new GUILayoutGroup(
                new RectTransform(new Point(contentW, cardH - padY * 2 - 2), cardFrame.RectTransform, Anchor.Center, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(0, -1)
                },
                isHorizontal: false,
                Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = Math.Max(1, GUI.IntScale(2f)),
                CanBeFocused = false
            };

            // Single sleek inline row: [●] Title   [Undo] [×]
            var row = XeUiKit.Row(col.RectTransform, rowH, gap, stretch: true);

            new GUIFrame(
                new RectTransform(new Point(dotSz, dotSz), row.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                style: null)
            {
                Color = accent,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            new GUITextBlock(
                new RectTransform(new Vector2(0.8f, 1f), row.RectTransform),
                title,
                textColor,
                font,
                Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            if (hasUndo)
            {
                int undoH = Math.Max(18, GUI.IntScale(20f));
                var undoBtn = new GUIButton(
                    new RectTransform(new Point(undoW, undoH), row.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                    undoText,
                    Alignment.Center,
                    style: "GUIChatMessage")
                {
                    Color = new Color(46, 72, 68, 215),
                    HoverColor = new Color(68, 112, 104, 245),
                    PressedColor = new Color(36, 56, 52, 240),
                    TextColor = new Color(178, 242, 224, 255),
                    OnClicked = (_, _) =>
                    {
                        var act = pendingUndo;
                        Close();
                        act?.Invoke();
                        return true;
                    }
                };
                if (undoBtn.TextBlock != null)
                {
                    undoBtn.TextBlock.Font = font;
                    undoBtn.TextBlock.Padding = Vector4.Zero;
                    undoBtn.TextBlock.AutoScaleHorizontal = true;
                }
            }

            var closeBtn = new GUIButton(
                new RectTransform(new Point(closeSz, closeSz), row.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                "×",
                Alignment.Center,
                style: null)
            {
                Color = Color.Transparent,
                HoverColor = new Color(255, 255, 255, 28),
                PressedColor = new Color(255, 255, 255, 48),
                TextColor = new Color(152, 166, 164, 210),
                OnClicked = (_, _) =>
                {
                    Close();
                    return true;
                }
            };
            if (closeBtn.TextBlock != null)
            {
                closeBtn.TextBlock.Font = font;
                closeBtn.TextBlock.Padding = Vector4.Zero;
            }

            if (hasDetail)
            {
                new GUITextBlock(
                    new RectTransform(new Point(contentW, GUI.IntScale(16f)), col.RectTransform, isFixedSize: true),
                    detail!,
                    GUIStyle.TextColorDim,
                    font,
                    Alignment.CenterLeft)
                {
                    Padding = new Vector4(dotSz + gap, 0, 0, 0),
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }

            // Ultra-subtle inset auto-dismiss progress hairline inside rounded bottom margin
            progressTrackMaxW = Math.Max(40, cardW - padX * 2);
            progressBarFill = new GUIFrame(
                new RectTransform(new Point(progressTrackMaxW, 2), cardFrame.RectTransform, Anchor.BottomLeft, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(padX, 3)
                },
                style: null)
            {
                Color = accent * 0.62f,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            XeUiKit.FlushLayout(cardFrame, commitVisible: true);
        }

        public static void HandleUpdate(float deltaTime)
        {
            if (cardFrame == null) { return; }
            if (GameMain.GameSession == null || GUI.DisableHUD)
            {
                Close();
                return;
            }

            isHovered = cardFrame.Rect.Contains(PlayerInput.MousePosition);
            if (!isHovered)
            {
                remainingSeconds -= Math.Max(0f, deltaTime);
            }

            if (remainingSeconds <= 0.0)
            {
                Close();
                return;
            }

            if (progressBarFill != null && totalDurationSeconds > 0.01 && progressTrackMaxW > 0)
            {
                float ratio = Math.Clamp((float)(remainingSeconds / totalDurationSeconds), 0f, 1f);
                int w = Math.Max(0, (int)MathF.Round(progressTrackMaxW * ratio));
                progressBarFill.RectTransform.NonScaledSize = new Point(w, 2);
            }
        }

        public static void HandleAddToGUIUpdateList()
        {
            cardFrame?.AddToGUIUpdateList(order: 10);
        }

        public static void HandleDraw(SpriteBatch spriteBatch)
        {
            if (cardFrame == null || GUI.DisableHUD) { return; }
            cardFrame.DrawManually(spriteBatch);
        }

        public static void Close()
        {
            if (cardFrame != null)
            {
                cardFrame.Visible = false;
                cardFrame.Parent?.RemoveChild(cardFrame);
                cardFrame.RectTransform.Parent = null;
                cardFrame = null;
            }
            progressBarFill = null;
            progressTrackMaxW = 0;
            pendingUndo = null;
            remainingSeconds = 0;
            totalDurationSeconds = 0;
            isHovered = false;
        }

        public static void Reset() => Close();
    }
}
#endif
