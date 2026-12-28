#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Core;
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
    /// Stacked Barotrauma-native notification pills modeled after vanilla GUIChatMessage bubbles:
    /// up to 4 concurrent cards with independent countdowns, hover-pause, close buttons, and Undo links.
    /// Position is configured via Alt+H HUD canvas; bottom anchors stack upward, top anchors stack downward.
    /// </summary>
    public static class XeToastOverlay
    {
        private sealed class PendingToast
        {
            public string Title = string.Empty;
            public string? Detail;
            public XeToastTone Tone;
            public Action? UndoAction;
            public double RemainingSeconds;
            public double TotalDurationSeconds;
        }

        private sealed class ToastCard
        {
            public string Title = string.Empty;
            public string? Detail;
            public XeToastTone Tone;
            public Action? UndoAction;
            public GUIFrame Frame = null!;
            public GUIFrame ProgressBarFill = null!;
            public int ProgressTrackMaxW;
            public double RemainingSeconds;
            public double TotalDurationSeconds;
            public int Width;
            public int Height;
        }

        private const int MaxVisibleToasts = 4;
        private const int MaxPendingToasts = 100;
        private static readonly List<ToastCard> ActiveCards = new(MaxVisibleToasts + 1);
        private static readonly List<PendingToast> PendingOverflow = new();
        private static double suppressServerOkEchoUntil = double.NegativeInfinity;

        public static bool IsVisible => ActiveCards.Count > 0;
        public static int PendingCount => PendingOverflow.Count;
        public static bool ShouldSuppressServerOkEcho => Timing.TotalTime < suppressServerOkEchoUntil;

        /// <summary>
        /// Suppresses the next generic server Ok feedback echo briefly so an action that already
        /// pushed an immediate client-side Undoable toast does not spawn a duplicate card.
        /// </summary>
        public static void SuppressNextServerOkEcho(double seconds = 0.80)
        {
            suppressServerOkEchoUntil = Math.Max(suppressServerOkEchoUntil, Timing.TotalTime + Math.Max(0.1, seconds));
        }

        public static void Show(
            string title,
            XeToastTone tone = XeToastTone.Ok,
            Action? undoAction = null,
            string? detail = null,
            double durationSeconds = 0.0)
        {
            if (GUI.Canvas == null || string.IsNullOrWhiteSpace(title)) { return; }

            bool hasUndo = undoAction != null;
            double duration = durationSeconds > 0.1
                ? durationSeconds
                : (hasUndo ? 7.0 : (tone == XeToastTone.Error ? 4.5 : 3.2));

            // Deduplicate identical consecutive non-undoable Ok/Error toasts by refreshing timer.
            if (!hasUndo)
            {
                for (int i = 0; i < ActiveCards.Count; i++)
                {
                    var existing = ActiveCards[i];
                    if (existing.UndoAction == null &&
                        existing.Tone == tone &&
                        string.Equals(existing.Title, title, StringComparison.Ordinal) &&
                        string.Equals(existing.Detail ?? string.Empty, detail ?? string.Empty, StringComparison.Ordinal))
                    {
                        existing.TotalDurationSeconds = duration;
                        existing.RemainingSeconds = duration;
                        return;
                    }
                }
            }

            // If full, evict oldest plain Ok card first; if evicting an Undoable/Error card,
            // park it in the paused overflow stack (up to 100 entries, zero GUI objects, no countdown while hidden).
            while (ActiveCards.Count >= MaxVisibleToasts)
            {
                int evictIdx = -1;
                for (int i = 0; i < ActiveCards.Count; i++)
                {
                    if (ActiveCards[i].UndoAction == null && ActiveCards[i].Tone == XeToastTone.Ok)
                    {
                        evictIdx = i;
                        break;
                    }
                }
                if (evictIdx < 0)
                {
                    evictIdx = 0;
                    var evicted = ActiveCards[evictIdx];
                    if (evicted.UndoAction != null || evicted.Tone == XeToastTone.Error)
                    {
                        PushPending(new PendingToast
                        {
                            Title = evicted.Title,
                            Detail = evicted.Detail,
                            Tone = evicted.Tone,
                            UndoAction = evicted.UndoAction,
                            TotalDurationSeconds = evicted.TotalDurationSeconds,
                            RemainingSeconds = evicted.RemainingSeconds
                        });
                        evicted.UndoAction = null;
                    }
                }
                DisposeCardAt(evictIdx);
            }

            CreateAndInsertCard(
                title,
                tone,
                undoAction,
                detail,
                totalDuration: duration,
                remainingDuration: duration,
                insertAtOldestSlot: false);
            LayoutStack(force: true);
        }

        private static void PushPending(PendingToast pending)
        {
            // Avoid duplicating identical non-undoable Error toasts in the overflow stack.
            if (pending.UndoAction == null)
            {
                for (int i = 0; i < PendingOverflow.Count; i++)
                {
                    if (PendingOverflow[i].UndoAction == null &&
                        PendingOverflow[i].Tone == pending.Tone &&
                        string.Equals(PendingOverflow[i].Title, pending.Title, StringComparison.Ordinal))
                    {
                        PendingOverflow[i].RemainingSeconds = pending.TotalDurationSeconds;
                        return;
                    }
                }
            }
            if (PendingOverflow.Count >= MaxPendingToasts)
            {
                PendingOverflow.RemoveAt(0);
            }
            PendingOverflow.Add(pending);
        }

        private static void PromotePendingIfAvailable()
        {
            if (GUI.Canvas == null) { return; }
            while (ActiveCards.Count < MaxVisibleToasts && PendingOverflow.Count > 0)
            {
                int lastIdx = PendingOverflow.Count - 1;
                var next = PendingOverflow[lastIdx];
                PendingOverflow.RemoveAt(lastIdx);
                double restoredRemaining = next.UndoAction != null
                    ? Math.Max(Math.Min(3.0, next.TotalDurationSeconds), next.RemainingSeconds)
                    : Math.Max(1.5, next.RemainingSeconds);
                CreateAndInsertCard(
                    next.Title,
                    next.Tone,
                    next.UndoAction,
                    next.Detail,
                    totalDuration: next.TotalDurationSeconds,
                    remainingDuration: restoredRemaining,
                    insertAtOldestSlot: true);
            }
        }

        private static void CreateAndInsertCard(
            string title,
            XeToastTone tone,
            Action? undoAction,
            string? detail,
            double totalDuration,
            double remainingDuration,
            bool insertAtOldestSlot)
        {
            bool hasUndo = undoAction != null;
            bool hasDetail = !string.IsNullOrWhiteSpace(detail);
            Color accent = tone switch
            {
                XeToastTone.Error => XeUiPalette.StatusRed,
                XeToastTone.Undoable => XeUiPalette.StatusAmber,
                _ => XeUiPalette.TextSage
            };
            Color textColor = tone switch
            {
                XeToastTone.Error => XeUiPalette.TextDangerSoft,
                XeToastTone.Undoable => XeUiPalette.TextDangerSoft,
                _ => XeUiPalette.TextPrimary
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
            XeHudLayoutCore.ComputeToastPreviewSize(GUI.Scale, out float minToastW, out float minToastH);
            int maxToastW = Math.Max((int)minToastW, Math.Min(GUI.IntScale(440f), sw - 16));
            int cardW = XeUiKit.SafeClamp(innerW + padX * 2, (int)minToastW, maxToastW);
            int cardH = Math.Max((int)minToastH, hasDetail ? rowH + GUI.IntScale(18f) + padY * 2 + 4 : rowH + padY * 2 + 2);

            var card = new ToastCard
            {
                Title = title,
                Detail = detail,
                Tone = tone,
                UndoAction = undoAction,
                TotalDurationSeconds = totalDuration,
                RemainingSeconds = remainingDuration,
                Width = cardW,
                Height = cardH
            };

            var cardFrame = new GUIFrame(
                new RectTransform(new Point(cardW, cardH), GUI.Canvas, Anchor.BottomRight, isFixedSize: true),
                style: "GUIChatMessage")
            {
                Color = XeUiPalette.WithAlpha(XeUiPalette.PanelOverlay, 232),
                CanBeFocused = true
            };
            card.Frame = cardFrame;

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
                int undoH = Math.Max(22, GUI.IntScale(22f));
                var undoBtn = XeUiKit.Init(XeUiKit.CreateButton(
                    new RectTransform(new Point(undoW, undoH), row.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                    undoText,
                    Alignment.Center,
                    style: "GUIChatMessage"), _w =>
                {
                    _w.Color = XeUiPalette.WithAlpha(XeUiPalette.NeutralBtnHover, 220);
                    _w.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.StatusGreenMuted, 245);
                    _w.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.NeutralBtn, 240);
                    _w.TextColor = XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 255);
                    _w.OnClicked = (_, _) =>
                    {
                        var act = card.UndoAction;
                        RemoveCard(card);
                        SuppressNextServerOkEcho(1.2);
                        act?.Invoke();
                        return true;
                    };
                });
                if (undoBtn.TextBlock != null)
                {
                    undoBtn.TextBlock.Font = font;
                    undoBtn.TextBlock.Padding = Vector4.Zero;
                    undoBtn.TextBlock.AutoScaleHorizontal = true;
                }
            }

            var closeBtn = XeUiKit.Init(XeUiKit.CreateButton(
                new RectTransform(new Point(closeSz, closeSz), row.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                "×",
                Alignment.Center,
                style: null), _w =>
            {
                _w.Color = Color.Transparent;
                _w.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.TextPanelLight, 28);
                _w.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.TextPanelLight, 48);
                _w.TextColor = XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 210);
                _w.ToolTip = TextManager.Get("xe.perm.close").Fallback("Close");
                _w.OnClicked = (_, _) =>
                {
                    RemoveCard(card);
                    return true;
                };
            });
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

            card.ProgressTrackMaxW = Math.Max(40, cardW - padX * 2);
            card.ProgressBarFill = new GUIFrame(
                new RectTransform(new Point(card.ProgressTrackMaxW, 2), cardFrame.RectTransform, Anchor.BottomLeft, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(padX, 8)
                },
                style: null)
            {
                Color = accent * 0.65f,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            if (insertAtOldestSlot)
            {
                ActiveCards.Insert(0, card);
            }
            else
            {
                ActiveCards.Add(card);
            }
            XeUiKit.FlushLayout(cardFrame, commitVisible: true);
            cardFrame.AddToGUIUpdateList(order: 12);
        }

        private static readonly XeHudLayoutConfig ReusableAnchorConfig = new();
        private static (int Sw, int Sh, XeHudAnchor Anchor, float Ox, float Oy, int Count, int Sig) lastLayoutKey;

        private static void LayoutStack(bool force = false)
        {
            if (ActiveCards.Count == 0) { return; }
            int sw = Math.Max(320, GameMain.GraphicsWidth);
            int sh = Math.Max(240, GameMain.GraphicsHeight);
            XeHudOverlayController.GetToastAnchorPlacement(out XeHudAnchor hudAnchor, out float offsetX, out float offsetY);
            int sig = 17;
            for (int i = 0; i < ActiveCards.Count; i++)
            {
                sig = sig * 31 + ActiveCards[i].Height;
                sig = sig * 31 + ActiveCards[i].Width;
            }
            var key = (sw, sh, hudAnchor, offsetX, offsetY, ActiveCards.Count, sig);
            if (!force && key == lastLayoutKey)
            {
                return;
            }
            lastLayoutKey = key;

            Anchor guiAnchor = hudAnchor switch
            {
                XeHudAnchor.TopLeft => Anchor.TopLeft,
                XeHudAnchor.TopRight => Anchor.TopRight,
                XeHudAnchor.BottomLeft => Anchor.BottomLeft,
                _ => Anchor.BottomRight
            };
            ReusableAnchorConfig.ToastAnchor = hudAnchor;
            ReusableAnchorConfig.ToastOffsetX = offsetX;
            ReusableAnchorConfig.ToastOffsetY = offsetY;

            int stackGap = Math.Max(5, GUI.IntScale(6f));
            int accumOffsetY = 0;

            // Newest card sits closest to the configured anchor; older cards stack away from the edge.
            for (int i = ActiveCards.Count - 1; i >= 0; i--)
            {
                var card = ActiveCards[i];
                var placed = XeHudLayoutCore.ResolveToastRect(
                    ReusableAnchorConfig,
                    card.Width,
                    card.Height,
                    sw,
                    sh);
                int padOffsetX = hudAnchor is XeHudAnchor.TopRight or XeHudAnchor.BottomRight
                    ? Math.Max(6, (int)MathF.Round(sw - (placed.X + placed.Width)))
                    : Math.Max(6, (int)MathF.Round(placed.X));
                int baseOffsetY = hudAnchor is XeHudAnchor.BottomLeft or XeHudAnchor.BottomRight
                    ? Math.Max(6, (int)MathF.Round(sh - (placed.Y + placed.Height)))
                    : Math.Max(6, (int)MathF.Round(placed.Y));

                card.Frame.RectTransform.SetPosition(guiAnchor);
                card.Frame.RectTransform.AbsoluteOffset = new Point(padOffsetX, baseOffsetY + accumOffsetY);
                card.Frame.RectTransform.RecalculateChildren(true);
                accumOffsetY += card.Height + stackGap;
            }
        }

        public static void HandleUpdate(float deltaTime)
        {
            if (ActiveCards.Count == 0) { return; }
            if (!XeRuntime.IsActiveGameplayContext() || GUI.DisableHUD)
            {
                Reset();
                return;
            }
            if (GUI.PauseMenuOpen || CharacterHUD.IsCampaignInterfaceOpen || Screen.Selected != GameMain.GameScreen)
            {
                return;
            }

            LayoutStack();

            bool anyRemoved = false;
            Vector2 mouse = PlayerInput.MousePosition;
            for (int i = ActiveCards.Count - 1; i >= 0; i--)
            {
                var card = ActiveCards[i];
                if (!card.Frame.Rect.Contains(mouse))
                {
                    card.RemainingSeconds -= Math.Max(0f, deltaTime);
                }

                if (card.RemainingSeconds <= 0.0)
                {
                    DisposeCardAt(i);
                    anyRemoved = true;
                    continue;
                }

                if (card.TotalDurationSeconds > 0.01 && card.ProgressTrackMaxW > 0)
                {
                    float ratio = Math.Clamp((float)(card.RemainingSeconds / card.TotalDurationSeconds), 0f, 1f);
                    int w = Math.Max(0, (int)MathF.Round(card.ProgressTrackMaxW * ratio));
                    card.ProgressBarFill.RectTransform.NonScaledSize = new Point(w, 2);
                }
            }

            if (anyRemoved)
            {
                PromotePendingIfAvailable();
                LayoutStack(force: true);
            }
        }

        public static void HandleAddToGUIUpdateList()
        {
            if (ActiveCards.Count == 0 || GUI.PauseMenuOpen || GUI.DisableHUD || CharacterHUD.IsCampaignInterfaceOpen || Screen.Selected != GameMain.GameScreen)
            {
                return;
            }
            for (int i = 0; i < ActiveCards.Count; i++)
            {
                ActiveCards[i].Frame.AddToGUIUpdateList(order: 12);
            }
        }

        public static void HandleDraw(SpriteBatch spriteBatch)
        {
            if (ActiveCards.Count == 0 || GUI.DisableHUD || GUI.PauseMenuOpen || CharacterHUD.IsCampaignInterfaceOpen || Screen.Selected != GameMain.GameScreen)
            {
                return;
            }
            for (int i = 0; i < ActiveCards.Count; i++)
            {
                ActiveCards[i].Frame.DrawManually(spriteBatch);
            }
        }

        private static void RemoveCard(ToastCard card)
        {
            int idx = ActiveCards.IndexOf(card);
            if (idx >= 0)
            {
                DisposeCardAt(idx);
                PromotePendingIfAvailable();
                LayoutStack(force: true);
            }
        }

        private static void DisposeCardAt(int index)
        {
            var card = ActiveCards[index];
            ActiveCards.RemoveAt(index);
            card.Frame.Visible = false;
            card.Frame.Parent?.RemoveChild(card.Frame);
            card.Frame.RectTransform.Parent = null;
            card.UndoAction = null;
        }

        public static void Close()
        {
            if (ActiveCards.Count > 0)
            {
                DisposeCardAt(ActiveCards.Count - 1);
                PromotePendingIfAvailable();
                LayoutStack(force: true);
            }
        }

        public static void Reset()
        {
            for (int i = ActiveCards.Count - 1; i >= 0; i--)
            {
                DisposeCardAt(i);
            }
            PendingOverflow.Clear();
            lastLayoutKey = default;
            suppressServerOkEchoUntil = double.NegativeInfinity;
        }
    }
}
#endif
