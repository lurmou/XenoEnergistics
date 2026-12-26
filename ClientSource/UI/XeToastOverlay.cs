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
        private readonly struct QueuedToast
        {
            public readonly string Title;
            public readonly XeToastTone Tone;
            public readonly Action? UndoAction;
            public readonly string? Detail;
            public readonly double DurationSeconds;

            public QueuedToast(string title, XeToastTone tone, Action? undoAction, string? detail, double durationSeconds)
            {
                Title = title;
                Tone = tone;
                UndoAction = undoAction;
                Detail = detail;
                DurationSeconds = durationSeconds;
            }
        }

        private const int MaxQueuedToasts = 4;
        private static readonly System.Collections.Generic.List<QueuedToast> ToastQueue = new();
        private static GUIFrame? cardFrame;
        private static GUIFrame? progressBarFill;
        private static int progressTrackMaxW;
        private static Action? pendingUndo;
        private static XeToastTone activeTone;
        private static double remainingSeconds;
        private static double totalDurationSeconds;
        private static bool isHovered;
        private static int lastCardW;
        private static int lastCardH;
        private static int lastScreenW;
        private static int lastScreenH;
        private static XeHudAnchor lastAnchor;
        private static float lastOffsetX;
        private static float lastOffsetY;

        public static bool IsVisible => cardFrame != null;

        public static void Show(
            string title,
            XeToastTone tone = XeToastTone.Ok,
            Action? undoAction = null,
            string? detail = null,
            double durationSeconds = 0.0)
        {
            if (GUI.Canvas == null || string.IsNullOrWhiteSpace(title)) { return; }

            // Protect active Undoable/Error toast from being silently wiped by a lower-priority Ok toast.
            if (cardFrame != null &&
                (activeTone != XeToastTone.Ok || pendingUndo != null) &&
                tone == XeToastTone.Ok &&
                undoAction == null)
            {
                if (ToastQueue.Count >= MaxQueuedToasts)
                {
                    ToastQueue.RemoveAt(0);
                }
                ToastQueue.Add(new QueuedToast(title, tone, undoAction, detail, durationSeconds));
                return;
            }

            DisplayNow(title, tone, undoAction, detail, durationSeconds);
        }

        private static void DisplayNow(
            string title,
            XeToastTone tone,
            Action? undoAction,
            string? detail,
            double durationSeconds)
        {
            DisposeCurrentFrameOnly();

            bool hasUndo = undoAction != null;
            bool hasDetail = !string.IsNullOrWhiteSpace(detail);
            activeTone = tone;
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

            int padX = Math.Max(12, GUI.IntScale(14f));
            int padY = Math.Max(9, GUI.IntScale(10f));
            int gap = Math.Max(6, GUI.IntScale(8f));
            int dotSz = Math.Max(6, GUI.IntScale(6f));
            int closeSz = Math.Max(18, GUI.IntScale(20f));
            int rowH = Math.Max(24, GUI.IntScale(26f));

            int titleW = font != null ? (int)MathF.Ceiling(font.MeasureString(title).X) + 6 : GUI.IntScale(140f);
            int undoW = hasUndo && font != null ? Math.Max(GUI.IntScale(44f), (int)MathF.Ceiling(font.MeasureString(undoText).X) + GUI.IntScale(20f)) : 0;
            int detailW = hasDetail && font != null ? (int)MathF.Ceiling(font.MeasureString(detail!).X) + 6 : 0;

            int line1W = dotSz + gap + titleW + (hasUndo ? gap + undoW : 0) + gap + closeSz;
            int innerW = Math.Max(line1W, detailW);
            int sw = Math.Max(320, GameMain.GraphicsWidth);
            int sh = Math.Max(240, GameMain.GraphicsHeight);
            XeHudLayoutCore.ComputeToastPreviewSize(GUI.Scale, out float minToastW, out float minToastH);
            int maxToastW = Math.Max((int)minToastW, Math.Min(GUI.IntScale(440f), sw - 16));
            int cardW = XeUiKit.SafeClamp(innerW + padX * 2, (int)minToastW, maxToastW);
            int cardH = Math.Max((int)minToastH, hasDetail ? rowH + GUI.IntScale(18f) + padY * 2 + 4 : rowH + padY * 2 + 2);

            XeHudOverlayController.GetToastAnchorPlacement(out XeHudAnchor hudAnchor, out float offsetX, out float offsetY);
            Anchor guiAnchor = hudAnchor switch
            {
                XeHudAnchor.TopLeft => Anchor.TopLeft,
                XeHudAnchor.TopRight => Anchor.TopRight,
                XeHudAnchor.BottomLeft => Anchor.BottomLeft,
                _ => Anchor.BottomRight
            };
            var placed = XeHudLayoutCore.ResolveToastRect(
                new XeHudLayoutConfig { ToastAnchor = hudAnchor, ToastOffsetX = offsetX, ToastOffsetY = offsetY },
                cardW,
                cardH,
                sw,
                sh);
            int padOffsetX = hudAnchor is XeHudAnchor.TopRight or XeHudAnchor.BottomRight
                ? Math.Max(6, (int)MathF.Round(sw - (placed.X + placed.Width)))
                : Math.Max(6, (int)MathF.Round(placed.X));
            int padOffsetY = hudAnchor is XeHudAnchor.BottomLeft or XeHudAnchor.BottomRight
                ? Math.Max(6, (int)MathF.Round(sh - (placed.Y + placed.Height)))
                : Math.Max(6, (int)MathF.Round(placed.Y));

            lastCardW = cardW;
            lastCardH = cardH;
            lastScreenW = sw;
            lastScreenH = sh;
            lastAnchor = hudAnchor;
            lastOffsetX = offsetX;
            lastOffsetY = offsetY;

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
                // Keep Undo button >= 22px tall so GUIChatMessage 9-slice top (9px) + bottom (12px) never squash.
                int undoH = Math.Max(22, GUI.IntScale(22f));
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

            // Inset progress hairline above the GUIChatMessage bottom rounded bezel (border B=12px).
            progressTrackMaxW = Math.Max(40, cardW - padX * 2);
            progressBarFill = new GUIFrame(
                new RectTransform(new Point(progressTrackMaxW, 2), cardFrame.RectTransform, Anchor.BottomLeft, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(padX, 8)
                },
                style: null)
            {
                Color = accent * 0.62f,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            XeUiKit.FlushLayout(cardFrame, commitVisible: true);
            cardFrame.AddToGUIUpdateList(order: 12);
        }

        public static void HandleUpdate(float deltaTime)
        {
            if (cardFrame == null) { return; }
            if (GameMain.GameSession == null || GUI.DisableHUD)
            {
                Reset();
                return;
            }
            if (GUI.PauseMenuOpen || CharacterHUD.IsCampaignInterfaceOpen || Screen.Selected != GameMain.GameScreen)
            {
                return;
            }

            RepositionIfNeeded();

            isHovered = cardFrame.Rect.Contains(PlayerInput.MousePosition);
            if (!isHovered)
            {
                remainingSeconds -= Math.Max(0f, deltaTime);
            }

            if (remainingSeconds <= 0.0)
            {
                DismissAndShowNext();
                return;
            }

            if (progressBarFill != null && totalDurationSeconds > 0.01 && progressTrackMaxW > 0)
            {
                float ratio = Math.Clamp((float)(remainingSeconds / totalDurationSeconds), 0f, 1f);
                int w = Math.Max(0, (int)MathF.Round(progressTrackMaxW * ratio));
                progressBarFill.RectTransform.NonScaledSize = new Point(w, 2);
            }
        }

        private static void RepositionIfNeeded()
        {
            if (cardFrame == null) { return; }
            int sw = Math.Max(320, GameMain.GraphicsWidth);
            int sh = Math.Max(240, GameMain.GraphicsHeight);
            XeHudOverlayController.GetToastAnchorPlacement(out XeHudAnchor hudAnchor, out float offsetX, out float offsetY);
            if (sw == lastScreenW && sh == lastScreenH && hudAnchor == lastAnchor &&
                MathF.Abs(offsetX - lastOffsetX) < 0.5f && MathF.Abs(offsetY - lastOffsetY) < 0.5f)
            {
                return;
            }

            lastScreenW = sw;
            lastScreenH = sh;
            lastAnchor = hudAnchor;
            lastOffsetX = offsetX;
            lastOffsetY = offsetY;

            Anchor guiAnchor = hudAnchor switch
            {
                XeHudAnchor.TopLeft => Anchor.TopLeft,
                XeHudAnchor.TopRight => Anchor.TopRight,
                XeHudAnchor.BottomLeft => Anchor.BottomLeft,
                _ => Anchor.BottomRight
            };
            var placed = XeHudLayoutCore.ResolveToastRect(
                new XeHudLayoutConfig { ToastAnchor = hudAnchor, ToastOffsetX = offsetX, ToastOffsetY = offsetY },
                lastCardW,
                lastCardH,
                sw,
                sh);
            int padOffsetX = hudAnchor is XeHudAnchor.TopRight or XeHudAnchor.BottomRight
                ? Math.Max(6, (int)MathF.Round(sw - (placed.X + placed.Width)))
                : Math.Max(6, (int)MathF.Round(placed.X));
            int padOffsetY = hudAnchor is XeHudAnchor.BottomLeft or XeHudAnchor.BottomRight
                ? Math.Max(6, (int)MathF.Round(sh - (placed.Y + placed.Height)))
                : Math.Max(6, (int)MathF.Round(placed.Y));

            cardFrame.RectTransform.SetPosition(guiAnchor);
            cardFrame.RectTransform.AbsoluteOffset = new Point(padOffsetX, padOffsetY);
            cardFrame.RectTransform.RecalculateChildren(true);
        }

        public static void HandleAddToGUIUpdateList()
        {
            if (cardFrame == null || GUI.PauseMenuOpen || GUI.DisableHUD || CharacterHUD.IsCampaignInterfaceOpen || Screen.Selected != GameMain.GameScreen)
            {
                return;
            }
            cardFrame.AddToGUIUpdateList(order: 12);
        }

        public static void HandleDraw(SpriteBatch spriteBatch)
        {
            if (cardFrame == null || GUI.DisableHUD || GUI.PauseMenuOpen || CharacterHUD.IsCampaignInterfaceOpen || Screen.Selected != GameMain.GameScreen)
            {
                return;
            }
            cardFrame.DrawManually(spriteBatch);
        }

        private static void DismissAndShowNext()
        {
            DisposeCurrentFrameOnly();
            if (ToastQueue.Count > 0)
            {
                var next = ToastQueue[0];
                ToastQueue.RemoveAt(0);
                DisplayNow(next.Title, next.Tone, next.UndoAction, next.Detail, next.DurationSeconds);
            }
        }

        private static void DisposeCurrentFrameOnly()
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
            activeTone = XeToastTone.Ok;
            remainingSeconds = 0;
            totalDurationSeconds = 0;
            isHovered = false;
        }

        public static void Close()
        {
            DismissAndShowNext();
        }

        public static void Reset()
        {
            ToastQueue.Clear();
            DisposeCurrentFrameOnly();
        }
    }
}
#endif
