#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Standalone popup overlay for the Floor Item Collector expansion card (xe_module_floor_collector).
    /// Mounted onto XeUiToolbarRegistry("terminal.header.actions") without bloating core tab files.
    /// </summary>
    public static class XeFloorCollectorOverlay
    {
        public const string ToolbarButtonId = "xe_floor_collector";

        private static GUIFrame? overlayFrame;
        private static GUIListBox? resultListBox;
        private static GUITextBlock? summaryLabel;
        private static GUITextBlock? statusLabel;
        private static GUIButton? collectButton;
        private static ushort activeTerminalId;
        private static XeFloorCollectorCategory categoryMask = XeFloorCollectorCategory.DefaultMask;
        private static double nextCollectAllowedTime;
        private static bool eventsSubscribed;

        public static bool IsOpen => overlayFrame != null;

        public static void RegisterToolbarButton()
        {
            XeUiChromeHelper.XeUiToolbarRegistry.Register("terminal.header.actions", new XeUiChromeHelper.XeUiToolbarButtonSpec
            {
                Id = ToolbarButtonId,
                IconProvider = () => XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleBufferIn),
                Tooltip = TextManager.Get("xe.floor.btn.tip").Fallback("Floor Collector"),
                Order = 50,
                NormalTint = new Color(128, 242, 202),
                IsVisibleForTerminal = termId => termId != 0 && XeFloorCollectorService.HasCollectorCardOnConnectedSubs(termId),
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
                XeCommandBus.OnFloorCollectorScanReady += OnScanReady;
                XeCommandBus.OnCommandFeedback += OnFeedback;
                eventsSubscribed = true;
            }

            int w = Math.Clamp((int)(GUI.Canvas.Rect.Width * 0.34f), 420, 620);
            int h = Math.Clamp((int)(GUI.Canvas.Rect.Height * 0.52f), 360, 540);
            overlayFrame = new GUIFrame(new RectTransform(new Point(w, h), GUI.Canvas, Anchor.Center), "GUIFrame");

            var inner = XeUiChromeHelper.CreateVanillaPaddedBody(overlayFrame, 0.025f);

            // Header
            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.085f), inner.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.84f, 1f), hdr.RectTransform),
                TextManager.Get("xe.floor.title").Fallback("Floor Item Collector"),
                GUIStyle.TextColorBright,
                GUIStyle.SubHeadingFont,
                Alignment.CenterLeft);
            var closeBtn = new GUIButton(new RectTransform(new Vector2(0.82f, 0.82f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), "×", Alignment.Center, "GUIButtonSmall");
            closeBtn.OnClicked = (_, _) => { Close(); return true; };

            // Category toggles (Materials / Misc / Consumables ON by default; Equipment / Weapons / Medical OFF)
            var filterGrid = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.145f), inner.RectTransform), isHorizontal: false)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };
            BuildCategoryRow(filterGrid, new[]
            {
                (XeFloorCollectorCategory.Materials, "xe.floor.cat.materials", "Materials"),
                (XeFloorCollectorCategory.Misc, "xe.floor.cat.misc", "Misc"),
                (XeFloorCollectorCategory.Consumables, "xe.floor.cat.consumables", "Consumables")
            });
            BuildCategoryRow(filterGrid, new[]
            {
                (XeFloorCollectorCategory.Equipment, "xe.floor.cat.equipment", "Equipment"),
                (XeFloorCollectorCategory.Weapons, "xe.floor.cat.weapons", "Weapons"),
                (XeFloorCollectorCategory.Medical, "xe.floor.cat.medical", "Medical")
            });

            // Summary bar
            summaryLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.06f), inner.RectTransform),
                TextManager.Get("xe.floor.scanning").Fallback("Scanning..."),
                GUIStyle.TextColorDim,
                GUIStyle.SmallFont,
                Alignment.CenterLeft);

            // Results list
            var listHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.50f), inner.RectTransform), "InnerFrameDark");
            resultListBox = new GUIListBox(new RectTransform(new Vector2(0.97f, 0.94f), listHost.RectTransform, Anchor.Center));

            // Status text
            statusLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.055f), inner.RectTransform),
                string.Empty,
                GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft);

            // Actions
            var actRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.095f), inner.RectTransform), isHorizontal: true, Anchor.Center)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            var scanBtn = new GUIButton(
                new RectTransform(new Vector2(0.38f, 0.92f), actRow.RectTransform),
                TextManager.Get("xe.floor.btn.scan").Fallback("Scan"),
                Alignment.Center,
                "GUIButtonSmall");
            scanBtn.OnClicked = (_, _) =>
            {
                TriggerScan();
                return true;
            };

            collectButton = new GUIButton(
                new RectTransform(new Vector2(0.58f, 0.92f), actRow.RectTransform),
                TextManager.Get("xe.floor.btn.collect").Fallback("Collect All"),
                Alignment.Center,
                "GUIButtonSmall");
            collectButton.OnClicked = (_, _) =>
            {
                TriggerCollect();
                return true;
            };

            TriggerScan();
        }

        private static void BuildCategoryRow(GUILayoutGroup parent, (XeFloorCollectorCategory Cat, string Key, string Fallback)[] items)
        {
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.46f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            float w = 1f / items.Length;
            for (int i = 0; i < items.Length; i++)
            {
                var (cat, key, fallback) = items[i];
                var tb = new GUITickBox(
                    new RectTransform(new Vector2(w, 1f), row.RectTransform),
                    TextManager.Get(key).Fallback(fallback),
                    GUIStyle.SmallFont)
                {
                    Selected = categoryMask.HasFlag(cat)
                };
                tb.OnSelected = box =>
                {
                    if (box.Selected) { categoryMask |= cat; }
                    else { categoryMask &= ~cat; }
                    TriggerScan();
                    return true;
                };
            }
        }

        private static void TriggerScan()
        {
            if (activeTerminalId == 0) { return; }
            if (summaryLabel != null)
            {
                summaryLabel.Text = TextManager.Get("xe.floor.scanning").Fallback("Scanning...");
            }
            XeCommandBus.RequestFloorCollectorScan(activeTerminalId, (byte)categoryMask);
        }

        private static void TriggerCollect()
        {
            if (activeTerminalId == 0) { return; }
            double now = Timing.TotalTime;
            if (now < nextCollectAllowedTime)
            {
                if (statusLabel != null)
                {
                    statusLabel.Text = TextManager.GetWithVariable("xe.floor.msg.cooldown", "%1", ((int)Math.Ceiling(nextCollectAllowedTime - now)).ToString()).Fallback("Cooling down...");
                    statusLabel.TextColor = GUIStyle.Orange;
                }
                return;
            }
            nextCollectAllowedTime = now + 3.0;
            XeCommandBus.RequestFloorCollectorCollect(activeTerminalId, (byte)categoryMask);
        }

        private static void OnScanReady(XeNetFloorCollectorScanResult result)
        {
            if (!IsOpen || result.TerminalId != activeTerminalId || resultListBox == null) { return; }

            if (summaryLabel != null)
            {
                summaryLabel.Text = TextManager.GetWithVariables(
                    "xe.floor.summary",
                    ("%1", result.TotalLooseCount.ToString()),
                    ("%2", $"{result.EstimatedCostKj:0.0}"),
                    ("%3", XeFloorCollectorService.MaxCollectPerBatch.ToString()))
                    .Fallback($"{result.TotalLooseCount} items  est. {result.EstimatedCostKj:0.0} kJ (max {XeFloorCollectorService.MaxCollectPerBatch}/batch)");
            }

            resultListBox.ClearChildren();
            var entries = result.Entries ?? Array.Empty<XeNetFloorCollectorEntry>();
            int rowW = Math.Max(180, resultListBox.Content.Rect.Width);
            if (entries.Length == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(rowW, 40), resultListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.floor.msg.empty").Fallback("No matching loose items found."),
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.Center);
            }
            else
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    var row = new GUIFrame(new RectTransform(new Point(rowW, 28), resultListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement");
                    var rl = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), row.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.02f,
                        CanBeFocused = false
                    };
                    Sprite? spr = null;
                    Color tint = Color.White;
                    if (!e.ItemIdentifier.IsEmpty && ItemPrefab.Prefabs.TryGet(e.ItemIdentifier, out var pf) && pf != null)
                    {
                        spr = pf.InventoryIcon ?? pf.Sprite;
                        tint = pf.InventoryIcon != null ? pf.InventoryIconColor : pf.SpriteColor;
                    }
                    if (XeRuleIconHelper.IsSpriteDrawable(spr))
                    {
                        new GUIImage(new RectTransform(new Vector2(0.88f, 0.88f), rl.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), spr, scaleToFit: true)
                        {
                            CanBeFocused = false,
                            Color = tint
                        };
                    }
                    new GUITextBlock(new RectTransform(new Vector2(0.50f, 1f), rl.RectTransform), e.DisplayName ?? e.ItemIdentifier.Value, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        CanBeFocused = false
                    };
                    new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), rl.RectTransform), e.RoomName ?? string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        CanBeFocused = false
                    };
                    new GUITextBlock(new RectTransform(new Vector2(0.12f, 1f), rl.RectTransform), $"×{e.Count}", Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                    {
                        CanBeFocused = false
                    };
                }
            }
            XeUiChromeHelper.FlushListBox(resultListBox, 0f);
        }

        private static void OnFeedback(ushort entityId, XeCommandResult result)
        {
            if (!IsOpen || entityId != activeTerminalId || statusLabel == null) { return; }
            string msg = string.IsNullOrEmpty(result.MessageKey)
                ? string.Empty
                : TextManager.GetWithVariable(result.MessageKey, "%1", result.MovedCount.ToString()).Fallback(result.MessageKey).Value;
            statusLabel.Text = msg;
            statusLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
        }

        public static void HandleUpdate(Character? character)
        {
            if (!IsOpen) { return; }

            if (GameMain.GameSession == null ||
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
                termItem.Removed ||
                (character.SelectedItem?.ID != activeTerminalId && XeWirelessHotkeyController.ActiveTerminalId != activeTerminalId))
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
                XeCommandBus.OnFloorCollectorScanReady -= OnScanReady;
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
            resultListBox = null;
            summaryLabel = null;
            statusLabel = null;
            collectButton = null;
            activeTerminalId = 0;
        }

        public static void Reset()
        {
            Close();
            categoryMask = XeFloorCollectorCategory.DefaultMask;
            nextCollectAllowedTime = 0;
        }
    }
}
#endif
