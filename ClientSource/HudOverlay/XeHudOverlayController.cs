#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Display;

namespace XenoEnergistics.HudOverlay
{
    /// <summary>
    /// Top-level coordinator for the decoupled in-mod Player Screen HUD Free Canvas.
    /// Hotkeys: Alt+H toggles full-screen free canvas edit mode, Alt+J toggles HUD visibility.
    /// </summary>
    public static class XeHudOverlayController
    {
        private static readonly IXeHudDataProvider DataProvider = new XeDefaultHudDataProvider();
        private static XeHudLayoutConfig? _layout;
        private static XeHudCanvasEditor? _editor;
        private static bool _isEditing;

        public static bool IsEditing => _isEditing;

        public static void GetToastAnchorPlacement(out XeHudAnchor anchor, out float offsetX, out float offsetY)
        {
            var layout = EnsureLayout();
            anchor = Enum.IsDefined(typeof(XeHudAnchor), layout.ToastAnchor) ? layout.ToastAnchor : XeHudAnchor.BottomRight;
            offsetX = float.IsFinite(layout.ToastOffsetX) ? Math.Clamp(layout.ToastOffsetX, XeHudLayoutCore.DefaultScreenEdgeMargin, 3840f) : 22f;
            offsetY = float.IsFinite(layout.ToastOffsetY) ? Math.Clamp(layout.ToastOffsetY, XeHudLayoutCore.DefaultScreenEdgeMargin, 2160f) : 26f;
        }

        private static XeHudLayoutConfig EnsureLayout()
        {
            return _layout ??= XeHudLayoutStore.Load();
        }

        public static void ToggleEditMode(string? selectCardId = null)
        {
            if (_isEditing)
            {
                CloseEditMode();
            }
            else
            {
                OpenEditMode(selectCardId);
            }
        }

        public static void OpenEditMode(string? selectCardId = null)
        {
            if (Character.Controlled != null)
            {
                Character.Controlled.SelectedItem = null;
            }
            XenoEnergistics.UI.XeWirelessHotkeyController.Close();
            var layout = EnsureLayout();
            _isEditing = true;
            _editor ??= new XeHudCanvasEditor(DataProvider, SaveLayout, CloseEditMode);
            _editor.Open(layout, selectCardId);
            DataProvider.SyncSubscription(layout, Character.Controlled, isEditing: true);
        }

        public static void CloseEditMode()
        {
            if (!_isEditing) { return; }
            _isEditing = false;
            _editor?.Close();
            if (_layout != null)
            {
                XeHudLayoutStore.Save(_layout);
            }
        }

        public static string PinWidgetFromDisplay(XeDisplayWidgetConfig widget)
        {
            if (widget.Type == XeDisplayWidgetType.MachineStatus ||
                widget.Type == XeDisplayWidgetType.RemoteSwitch)
            {
                ShowToast(TextManager.Get("xe.result.invalidtarget").Fallback("Unsupported HUD card type").Value, XenoEnergistics.UI.XeToastTone.Error);
                return string.Empty;
            }

            var layout = EnsureLayout();
            if (layout.Cards.Count >= XeHudLayoutCore.MaxCards)
            {
                XenoEnergistics.UI.XeToastOverlay.Show(
                    TextManager.Get("xe.result.rulelimitreached").Fallback($"HUD card limit reached ({XeHudLayoutCore.MaxCards})").Value,
                    XenoEnergistics.UI.XeToastTone.Error);
                return string.Empty;
            }
            layout.Enabled = true;

            XeHudCardKind targetKind = widget.Type switch
            {
                XeDisplayWidgetType.EnergyPool => XeHudCardKind.EnergyPool,
                XeDisplayWidgetType.FaultList => XeHudCardKind.FaultAlerts,
                XeDisplayWidgetType.NetworkPerf => XeHudCardKind.NetworkSummary,
                XeDisplayWidgetType.ProgressBar when widget.ProgressMode != XeProgressMode.ItemTarget => XeHudCardKind.NetworkSummary,
                XeDisplayWidgetType.TextLabel => XeHudCardKind.TextNote,
                _ => XeHudCardKind.StockList
            };

            int idx = layout.Cards.Count;
            var card = XeHudLayoutCore.CreateCard(targetKind, XeHudAnchor.TopLeft, 24f + (idx % 4) * 24f, 96f + (idx % 5) * 26f);

            if (targetKind == XeHudCardKind.StockList && !string.IsNullOrWhiteSpace(widget.TargetItemId))
            {
                int threshold = widget.Type == XeDisplayWidgetType.ProgressBar ? widget.TargetCount : widget.Threshold;
                card.StockItems.Clear();
                card.StockItems.Add(new XeHudStockItemRule
                {
                    ItemId = widget.TargetItemId.Trim(),
                    Threshold = Math.Max(0, threshold),
                    UsableOnly = widget.OnlyCountUsable
                });
                card.Height = 76f;
            }
            else if (targetKind == XeHudCardKind.TextNote && !string.IsNullOrWhiteSpace(widget.Text))
            {
                card.Text = widget.Text.Trim();
            }

            layout.Cards.Add(card);
            XeHudLayoutStore.Save(layout);
            DataProvider.SyncSubscription(layout, Character.Controlled, isEditing: _isEditing);

            if (!string.IsNullOrEmpty(card.Id))
            {
                ShowToast(TextManager.Get("xe.hud.pinned.toast")
                    .Fallback("Pinned to screen HUD (Alt+H to arrange)").Value);
            }
            return card.Id;
        }

        public static void HandleUpdate(float deltaTime, Character? character)
        {
            if (!XenoEnergistics.Core.XeRuntime.IsActiveGameplayContext() ||
                GUI.PauseMenuOpen ||
                GUI.DisableHUD ||
                character == null ||
                character != Character.Controlled ||
                character.Removed ||
                character.IsDead ||
                character.IsIncapacitated ||
                CharacterHUD.IsCampaignInterfaceOpen)
            {
                if (_isEditing)
                {
                    CloseEditMode();
                }
                if (_layout != null)
                {
                    DataProvider.SyncSubscription(_layout, character: null, isEditing: false);
                }
                return;
            }

            var layout = EnsureLayout();
            bool isTyping = GUI.KeyboardDispatcher.Subscriber != null;
            bool altHeld = PlayerInput.KeyDown(Keys.LeftAlt) || PlayerInput.KeyDown(Keys.RightAlt);

            if (!isTyping)
            {
                if (_isEditing && PlayerInput.KeyHit(Keys.Escape))
                {
                    CloseEditMode();
                    return;
                }

                if (altHeld && PlayerInput.KeyHit(Keys.H))
                {
                    ToggleEditMode();
                }
                else if (altHeld && PlayerInput.KeyHit(Keys.J))
                {
                    layout.Enabled = !layout.Enabled;
                    XeHudLayoutStore.Save(layout);
                    ShowToast(layout.Enabled
                        ? TextManager.Get("xe.hud.vis.on").Fallback("HUD: ON").Value
                        : TextManager.Get("xe.hud.vis.off").Fallback("HUD: OFF").Value);
                }
            }

            DataProvider.SyncSubscription(layout, character, _isEditing);

            if (_isEditing)
            {
                _editor?.Update(deltaTime, character);
            }
        }

        public static void HandleAddToGUIUpdateList(Character? character)
        {
            if (!_isEditing || GUI.DisableHUD || character == null || character != Character.Controlled)
            {
                return;
            }
            _editor?.AddToGUIUpdateList();
        }

        public static void HandleDraw(SpriteBatch spriteBatch, Character? character)
        {
            if (spriteBatch == null ||
                !XenoEnergistics.Core.XeRuntime.IsActiveGameplayContext() ||
                GUI.DisableHUD ||
                GUI.PauseMenuOpen ||
                CharacterHUD.IsCampaignInterfaceOpen ||
                character == null ||
                character != Character.Controlled ||
                character.IsIncapacitated)
            {
                return;
            }

            var layout = EnsureLayout();

            if (_isEditing)
            {
                _editor?.Draw(spriteBatch);
            }
            else if (layout.Enabled && layout.Cards.Count > 0)
            {
                var snap = DataProvider.GetSnapshot(character, layout);
                bool online = snap?.GridOnline ?? false;
                if (!layout.OnlyWhenGridOnline || online)
                {
                    int sw = Math.Max(320, GameMain.GraphicsWidth);
                    int sh = Math.Max(240, GameMain.GraphicsHeight);
                    for (int i = 0; i < layout.Cards.Count; i++)
                    {
                        var card = layout.Cards[i];
                        if (card == null || !XeHudOverlayRenderer.ShouldRenderCard(card, snap, isEditMode: false))
                        {
                            continue;
                        }
                        var rect = XeHudLayoutCore.ResolveScreenRect(card, sw, sh);
                        XeHudOverlayRenderer.DrawCard(spriteBatch, card, rect, snap, DataProvider, isEditMode: false, isSelected: false, isHovered: false);
                    }
                }
            }
        }

        public static void ResetRound()
        {
            CloseEditMode();
            DataProvider.ResetRound();
        }

        private static void SaveLayout(XeHudLayoutConfig updated)
        {
            _layout = updated;
            XeHudLayoutStore.Save(updated);
            DataProvider.SyncSubscription(updated, Character.Controlled, _isEditing);
        }

        private static void ShowToast(string message, XenoEnergistics.UI.XeToastTone tone = XenoEnergistics.UI.XeToastTone.Ok)
        {
            XenoEnergistics.UI.XeToastOverlay.Show(message, tone);
        }
    }
}
#endif
