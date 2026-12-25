#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Handles the AE2-style wireless terminal hotkey (V) so a carried wireless terminal
    /// can be opened/closed directly from hands, hotbar, pockets, or backpack without equipping it.
    /// </summary>
    public static class XeWirelessHotkeyController
    {
        private const double ToastDurationSeconds = 2.5;

        private static bool suppressedWhileEquipped;
        public static ushort ActiveTerminalId { get; private set; }

        private static string? toastText;
        private static double toastUntil;

        public static bool IsSuppressedWhileEquipped => suppressedWhileEquipped;

        public static void SuppressWhileEquipped()
        {
            suppressedWhileEquipped = true;
        }

        public static bool IsHotkeyPinned(ushort terminalId)
        {
            return terminalId != 0 && ActiveTerminalId == terminalId;
        }

        public static void HandleUpdate(float deltaTime, Character? character, Camera? cam)
        {
            if (GameMain.GameSession == null ||
                GUI.PauseMenuOpen ||
                GUI.DisableHUD ||
                character == null ||
                character != Character.Controlled ||
                !XePermissionGuard.IsCharacterInteractionEligible(character) ||
                CharacterHUD.IsCampaignInterfaceOpen)
            {
                if (ActiveTerminalId != 0)
                {
                    Close();
                }
                suppressedWhileEquipped = false;
                return;
            }

            bool isTyping = GUI.KeyboardDispatcher.Subscriber != null || GUI.InputBlockingMenuOpen;

            if (ActiveTerminalId != 0)
            {
                var currentItem = Entity.FindEntityByID(ActiveTerminalId) as Item;
                if (!IsValidCarriedWirelessTerminal(character, currentItem, out _))
                {
                    Close();
                }
                else if (character.SelectedItem != null && character.SelectedItem != currentItem)
                {
                    Close();
                }
                else if (!isTyping && PlayerInput.KeyHit(Keys.Escape))
                {
                    Close();
                    return;
                }
            }

            if (!isTyping && PlayerInput.KeyHit(Keys.O))
            {
                if (ActiveTerminalId != 0)
                {
                    Close();
                }
                else
                {
                    var found = FindCarriedWirelessTerminal(character);
                    if (found == null)
                    {
                        ShowToast(TextManager.Get("xe.hotkey.nowireless").Fallback("Carry an XE Wireless Terminal in your inventory to open with O").Value);
                    }
                    else if (character.HasEquippedItem(found) && !suppressedWhileEquipped)
                    {
                        suppressedWhileEquipped = true;
                    }
                    else
                    {
                        suppressedWhileEquipped = false;
                        ActiveTerminalId = found.ID;
                        toastUntil = 0;
                    }
                }
            }
            if (suppressedWhileEquipped && FindCarriedWirelessTerminal(character) is { } eq && !character.HasEquippedItem(eq))
            {
                suppressedWhileEquipped = false;
            }

            if (ActiveTerminalId != 0 &&
                cam != null &&
                Entity.FindEntityByID(ActiveTerminalId) is Item activeItem &&
                IsValidCarriedWirelessTerminal(character, activeItem, out _))
            {
                if (!character.HasEquippedItem(activeItem))
                {
                    activeItem.UpdateHUD(cam, character, deltaTime);
                }
            }
        }

        public static void HandleAddToGUIUpdateList(Character? character)
        {
            if (XenoEnergistics.Rendering.XeCabinetLocatorOverlay.IsHoldPanActive)
            {
                return;
            }
            if (ActiveTerminalId == 0 ||
                GUI.DisableHUD ||
                character == null ||
                character != Character.Controlled ||
                character.IsIncapacitated ||
                character.Stun > 0f ||
                CharacterHUD.IsCampaignInterfaceOpen)
            {
                return;
            }

            if (Entity.FindEntityByID(ActiveTerminalId) is Item activeItem &&
                IsValidCarriedWirelessTerminal(character, activeItem, out var termComp) &&
                termComp != null &&
                !character.HasEquippedItem(activeItem))
            {
                termComp.AddToGUIUpdateList();
            }
        }

        public static void HandleDraw(SpriteBatch spriteBatch, Character? character, Camera? cam)
        {
            if (!XenoEnergistics.Rendering.XeCabinetLocatorOverlay.IsHoldPanActive &&
                ActiveTerminalId != 0 &&
                !GUI.DisableHUD &&
                cam != null &&
                character != null &&
                character == Character.Controlled &&
                Entity.FindEntityByID(ActiveTerminalId) is Item activeItem &&
                IsValidCarriedWirelessTerminal(character, activeItem, out _) &&
                !character.HasEquippedItem(activeItem))
            {
                activeItem.DrawHUD(spriteBatch, cam, character);
            }

            if (!string.IsNullOrEmpty(toastText) && Timing.TotalTime < toastUntil)
            {
                Vector2 textSize = GUIStyle.Font.MeasureString(toastText);
                Vector2 pos = new Vector2(
                    (GameMain.GraphicsWidth - textSize.X) * 0.5f,
                    GameMain.GraphicsHeight * 0.78f);
                var bgRect = new Rectangle((int)pos.X - 10, (int)pos.Y - 4, (int)textSize.X + 20, (int)textSize.Y + 8);
                GUI.DrawRectangle(spriteBatch, bgRect, Color.Black * 0.72f, isFilled: true);
                GUIStyle.Font.DrawString(spriteBatch, toastText, pos + new Vector2(1f, 1f), Color.Black * 0.85f);
                GUIStyle.Font.DrawString(spriteBatch, toastText, pos, Color.Orange);
            }
        }

        public static void Close()
        {
            ushort oldId = ActiveTerminalId;
            ActiveTerminalId = 0;
            if (oldId != 0)
            {
                XeDragDropBridge.Clear();
                XeCommandBus.SetTerminalViewing(oldId, false);
                if (TerminalViewModel.TryGetSession(oldId, out var session))
                {
                    session.ClearActiveTerminal(oldId);
                }
            }
        }

        public static void Reset()
        {
            ActiveTerminalId = 0;
            suppressedWhileEquipped = false;
            toastText = null;
            toastUntil = 0;
        }

        private static void ShowToast(string message)
        {
            toastText = message;
            toastUntil = Timing.TotalTime + ToastDurationSeconds;
        }

        private static bool IsValidCarriedWirelessTerminal(Character character, Item? item, out XeTerminalComponent? termComp)
        {
            termComp = null;
            if (item == null || item.Removed) { return false; }
            if (!ReferenceEquals(item.GetRootInventoryOwner(), character)) { return false; }
            termComp = item.GetComponent<XeTerminalComponent>();
            return termComp != null && termComp.IsWireless;
        }

        private static Item? FindCarriedWirelessTerminal(Character character)
        {
            var inv = character.Inventory;
            if (inv == null) { return null; }

            var found = inv.FindItem(
                static it => it != null &&
                             !it.Removed &&
                             it.GetComponent<XeTerminalComponent>() is { IsWireless: true },
                recursive: true);
            return found;
        }
    }
}
#endif
