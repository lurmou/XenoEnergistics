#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Standalone popup overlay for one-click docked logistics sync (unload BufferIn &amp; refill PickupOut)
    /// when docked to a player-owned outpost, shuttle, or submarine.
    /// Mounted onto XeUiToolbarRegistry("terminal.header.actions") without modifying core tabs.
    /// </summary>
    public static class XeDockTransferOverlay
    {
        public const string ToolbarButtonId = "xe_dock_transfer";

        private static GUIFrame? overlayFrame;
        private static GUITextBlock? partnerLabel;
        private static GUITextBlock? bufferInLabel;
        private static GUITextBlock? pickupOutLabel;
        private static GUITextBlock? statusLabel;
        private static GUIButton? unloadBtn;
        private static GUIButton? refillBtn;
        private static GUIButton? syncBtn;
        private static ushort activeTerminalId;
        private static double nextActionAllowedTime;
        private static bool eventsSubscribed;

        public static bool IsOpen => overlayFrame != null;

        public static void RegisterToolbarButton()
        {
            XeUiKit.XeUiToolbarRegistry.Register("terminal.header.actions", new XeUiKit.XeUiToolbarButtonSpec
            {
                Id = ToolbarButtonId,
                IconProvider = () => XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RolePickupOut),
                Tooltip = TextManager.Get("xe.dock.btn.tip").Fallback("Docked Sync"),
                Order = 55,
                NormalTint = XeUiPalette.TextCyan,
                IsVisibleForTerminal = termId => termId != 0 && XeDockTransferService.HasDockedPartnerSub(termId),
                OnClickWithTerminal = Toggle
            });
        }

        public static void Toggle(ushort terminalId)
        {
            if (IsOpen && activeTerminalId == terminalId)
            {
                Close();
                return;
            }
            Open(terminalId);
        }

        public static void Open(ushort terminalId)
        {
            Close();
            if (terminalId == 0 || GUI.Canvas == null) { return; }

            activeTerminalId = terminalId;
            if (!eventsSubscribed)
            {
                XeCommandBus.OnDockTransferStatusReady += OnStatusReady;
                XeCommandBus.OnCommandFeedback += OnFeedback;
                eventsSubscribed = true;
            }

            int w = Math.Clamp((int)(GUI.Canvas.Rect.Width * 0.30f), 390, 540);
            int h = Math.Clamp((int)(GUI.Canvas.Rect.Height * 0.36f), 260, 360);
            overlayFrame = new GUIFrame(new RectTransform(new Point(w, h), GUI.Canvas, Anchor.Center), "GUIFrame")
            {
                CanBeFocused = true
            };
            // Solid matte backing plate so underlying storage grid does not bleed through vanilla GUIFrame bezel.
            new GUIFrame(new RectTransform(new Vector2(0.986f, 0.976f), overlayFrame.RectTransform, Anchor.Center), style: null)
            {
                Color = XeUiPalette.PanelDark,
                CanBeFocused = false
            };

            var inner = XeUiKit.CreateVanillaPaddedBody(overlayFrame, 0.04f);

            // Header
            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), inner.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.84f, 1f), hdr.RectTransform),
                TextManager.Get("xe.dock.title").Fallback("Docked Logistics Sync"),
                XeUiPalette.TextIceBright,
                GUIStyle.SubHeadingFont,
                Alignment.CenterLeft);
            var closeBtn = XeUiKit.SquareTextButton(hdr.RectTransform, XeUiKit.BtnSm, "×", string.Empty, Close, style: "GUIButtonSmall", anchor: Anchor.CenterRight);
            _ = closeBtn;

            // Partner & summary card
            var card = new GUIFrame(new RectTransform(new Vector2(1f, 0.44f), inner.RectTransform), "InnerFrameDark");
            var cardLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.88f), card.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.06f
            };

            partnerLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.26f), cardLayout.RectTransform),
                TextManager.Get("xe.dock.notdocked").Fallback("Not docked to a player-owned base or sub"),
                XeUiPalette.TextCyan,
                GUIStyle.SmallFont,
                Alignment.CenterLeft);
            bufferInLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.24f), cardLayout.RectTransform),
                TextManager.GetWithVariables("xe.dock.bufferin.summary", ("%1", "0"), ("%2", "0")).Fallback("BufferIn: 0"),
                XeUiPalette.TextPanelLight,
                GUIStyle.SmallFont,
                Alignment.CenterLeft);
            pickupOutLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.24f), cardLayout.RectTransform),
                TextManager.GetWithVariable("xe.dock.pickupout.summary", "%1", "0").Fallback("PickupOut: 0"),
                XeUiPalette.TextPanelLight,
                GUIStyle.SmallFont,
                Alignment.CenterLeft);
            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.26f), cardLayout.RectTransform),
                TextManager.Get("xe.dock.hint").Fallback("Available while docked to your submarine or player-owned outpost."),
                XeUiPalette.TextMutedGray,
                GUIStyle.SmallFont,
                Alignment.CenterLeft,
                wrap: true);

            // Action row
            var actions = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.16f), inner.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            unloadBtn = XeUiKit.CreateButton(new RectTransform(new Vector2(0.31f, 1f), actions.RectTransform), TextManager.Get("xe.dock.btn.unload").Fallback("Unload"), Alignment.Center, "GUIButtonSmall");
            unloadBtn.OnClicked = (_, _) => { TriggerSync(XeDockSyncMode.UnloadBufferIn); return true; };

            refillBtn = XeUiKit.CreateButton(new RectTransform(new Vector2(0.31f, 1f), actions.RectTransform), TextManager.Get("xe.dock.btn.refill").Fallback("Restock"), Alignment.Center, "GUIButtonSmall");
            refillBtn.OnClicked = (_, _) => { TriggerSync(XeDockSyncMode.RefillPickupOut); return true; };

            syncBtn = XeUiKit.CreateButton(new RectTransform(new Vector2(0.32f, 1f), actions.RectTransform), TextManager.Get("xe.dock.btn.sync").Fallback("Sync Both"), Alignment.Center, "GUIButtonSmall");
            XeUiKit.ApplyPrimaryButtonStyle(syncBtn);
            syncBtn.OnClicked = (_, _) => { TriggerSync(XeDockSyncMode.SyncBoth); return true; };

            // Status line
            statusLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.10f), inner.RectTransform),
                string.Empty,
                XeUiPalette.TextSage,
                GUIStyle.SmallFont,
                Alignment.CenterLeft);

            XeUiKit.FlushLayout(overlayFrame, commitVisible: true);
            XeCommandBus.RequestDockTransferStatus(terminalId);
        }

        private static void TriggerSync(XeDockSyncMode mode)
        {
            if (activeTerminalId == 0) { return; }
            double now = Timing.TotalTime;
            if (now < nextActionAllowedTime)
            {
                int rem = Math.Max(1, (int)Math.Ceiling(nextActionAllowedTime - now));
                if (statusLabel != null)
                {
                    statusLabel.Text = TextManager.GetWithVariable("xe.dock.msg.cooldown", "%1", rem.ToString()).Fallback($"Cooling down ({rem}s)");
                    statusLabel.TextColor = XeUiPalette.TextDangerSoft;
                }
                return;
            }
            nextActionAllowedTime = now + 1.5;
            XeCommandBus.RequestDockTransferExecute(activeTerminalId, mode);
        }

        private static void OnStatusReady(XeNetDockTransferStatus status)
        {
            if (!IsOpen || status.TerminalId != activeTerminalId) { return; }
            if (partnerLabel != null)
            {
                if (status.PartnerCount > 0)
                {
                    partnerLabel.Text = TextManager.GetWithVariables(
                        "xe.dock.partner",
                        ("%1", status.PartnerName ?? string.Empty),
                        ("%2", status.PartnerCount.ToString()))
                        .Fallback($"Docked: {status.PartnerName} ({status.PartnerCount})");
                    partnerLabel.TextColor = XeUiPalette.StatusGreen;
                }
                else
                {
                    partnerLabel.Text = TextManager.Get("xe.dock.notdocked").Fallback("Not docked to a player-owned base or sub");
                    partnerLabel.TextColor = XeUiPalette.TextDangerSoft;
                }
            }
            if (bufferInLabel != null)
            {
                bufferInLabel.Text = TextManager.GetWithVariables(
                    "xe.dock.bufferin.summary",
                    ("%1", status.BufferInCabinetCount.ToString()),
                    ("%2", status.BufferInItemCount.ToString()))
                    .Fallback($"BufferIn: {status.BufferInCabinetCount} / {status.BufferInItemCount}");
            }
            if (pickupOutLabel != null)
            {
                pickupOutLabel.Text = TextManager.GetWithVariable(
                    "xe.dock.pickupout.summary",
                    "%1",
                    status.PickupOutCabinetCount.ToString())
                    .Fallback($"PickupOut: {status.PickupOutCabinetCount}");
            }
            if (unloadBtn != null) { unloadBtn.Enabled = status.PartnerCount > 0 && status.BufferInCabinetCount > 0; }
            if (refillBtn != null) { refillBtn.Enabled = status.PartnerCount > 0 && status.PickupOutCabinetCount > 0; }
            if (syncBtn != null) { syncBtn.Enabled = status.CanSync; }
        }

        private static void OnFeedback(ushort entityId, XeCommandResult result)
        {
            if (!IsOpen || entityId != activeTerminalId || statusLabel == null) { return; }
            string msg = string.IsNullOrEmpty(result.MessageKey)
                ? string.Empty
                : TextManager.GetWithVariable(result.MessageKey, "%1", result.MovedCount.ToString()).Fallback(result.MessageKey).Value;
            statusLabel.Text = msg;
            statusLabel.TextColor = result.Success ? XeUiPalette.StatusGreen : XeUiPalette.TextDangerSoft;
        }

        public static void HandleUpdate(Character? character)
        {
            if (!IsOpen) { return; }

            if (!XeRuntime.IsActiveGameplayContext() ||
                GUI.PauseMenuOpen ||
                GameMain.Instance?.Paused == true ||
                GUI.DisableHUD ||
                Screen.Selected != GameMain.GameScreen ||
                character == null ||
                character != Character.Controlled ||
                character.Removed ||
                character.IsDead ||
                character.IsIncapacitated ||
                CharacterHUD.IsCampaignInterfaceOpen)
            {
                Close();
                return;
            }

            if (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(Keys.Escape))
            {
                Close();
                return;
            }

            if (activeTerminalId == 0 ||
                Entity.FindEntityByID(activeTerminalId) is not Item termItem ||
                termItem.Removed)
            {
                Close();
                return;
            }
            bool equippedWireless =
                termItem.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless == true &&
                character.HasEquippedItem(termItem) &&
                character.SelectedItem == null;
            if (character.SelectedItem?.ID != activeTerminalId &&
                XeWirelessHotkeyController.ActiveTerminalId != activeTerminalId &&
                !equippedWireless)
            {
                Close();
            }
        }

        public static void HandleAddToGUIUpdateList(Character? character)
        {
            if (!IsOpen || GUI.DisableHUD || character == null || character != Character.Controlled) { return; }
            overlayFrame?.AddToGUIUpdateList(order: 2);
        }

        public static void HandleDraw(SpriteBatch spriteBatch)
        {
            if (!IsOpen || GUI.DisableHUD || overlayFrame == null) { return; }
            overlayFrame.DrawManually(spriteBatch);
        }

        public static void Close()
        {
            if (eventsSubscribed)
            {
                XeCommandBus.OnDockTransferStatusReady -= OnStatusReady;
                XeCommandBus.OnCommandFeedback -= OnFeedback;
                eventsSubscribed = false;
            }
            if (overlayFrame != null)
            {
                overlayFrame.Visible = false;
                overlayFrame.Parent?.RemoveChild(overlayFrame);
                overlayFrame.RectTransform.Parent = null;
                overlayFrame = null;
            }
            partnerLabel = null;
            bufferInLabel = null;
            pickupOutLabel = null;
            statusLabel = null;
            unloadBtn = null;
            refillBtn = null;
            syncBtn = null;
            activeTerminalId = 0;
        }

        public static void Reset()
        {
            Close();
            nextActionAllowedTime = 0;
        }
    }
}
#endif
