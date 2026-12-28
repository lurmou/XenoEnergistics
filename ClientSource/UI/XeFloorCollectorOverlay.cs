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
        private static readonly List<(XeFloorCollectorCategory Cat, GUIFrame Frame, GUIButton Button, GUIImage Icon, string Label)> filterChips = new();
        private static ushort activeTerminalId;
        private static XeFloorCollectorCategory categoryMask = XeFloorCollectorCategory.DefaultMask;
        private static double nextCollectAllowedTime;
        private static bool eventsSubscribed;

        private static readonly (XeFloorCollectorCategory Cat, string CatName, string Key, string Fallback)[] FilterDefs =
        {
            (XeFloorCollectorCategory.Materials, "Material", "xe.floor.cat.materials", "Materials"),
            (XeFloorCollectorCategory.Misc, "Misc", "xe.floor.cat.misc", "Misc"),
            (XeFloorCollectorCategory.Consumables, "Fuel", "xe.floor.cat.consumables", "Consumables"),
            (XeFloorCollectorCategory.Equipment, "Equipment", "xe.floor.cat.equipment", "Equipment"),
            (XeFloorCollectorCategory.Weapons, "Weapon", "xe.floor.cat.weapons", "Weapons"),
            (XeFloorCollectorCategory.Medical, "Medical", "xe.floor.cat.medical", "Medical")
        };

        public static bool IsOpen => overlayFrame != null;

        private static readonly Identifier CollectorModuleId = new("xe_module_floor_collector");

        public static void RegisterToolbarButton()
        {
            XeUiKit.XeUiToolbarRegistry.Register("terminal.header.actions", new XeUiKit.XeUiToolbarButtonSpec
            {
                Id = ToolbarButtonId,
                IconProvider = () =>
                {
                    if (ItemPrefab.Prefabs.TryGet(CollectorModuleId, out var prefab) && prefab != null)
                    {
                        var sp = prefab.InventoryIcon ?? prefab.Sprite;
                        if (XeRuleIconHelper.IsSpriteDrawable(sp)) { return sp; }
                    }
                    return XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleBufferIn);
                },
                Tooltip = TextManager.Get("xe.floor.btn.tip").Fallback("Floor Collector"),
                Order = 50,
                NormalTint = Color.White,
                IsVisibleForTerminal = termId =>
                {
                    if (termId == 0) { return false; }
                    if (Authority.IsServerAuthority && XeServices.Network != null)
                    {
                        var grid = XeServices.Network.ResolveGridForTerminal(termId, Character.Controlled);
                        return grid != null && XeFloorCollectorService.HasCollectorModuleOnGrid(grid.GridId);
                    }
                    return XeFloorCollectorService.HasCollectorCardOnConnectedSubs(termId);
                },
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

            int w = Math.Clamp((int)(GUI.Canvas.Rect.Width * 0.36f), 440, 640);
            int h = Math.Clamp((int)(GUI.Canvas.Rect.Height * 0.56f), 400, 560);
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

            var inner = XeUiKit.CreateVanillaPaddedBody(overlayFrame, 0f);
            inner.AbsoluteSpacing = XeUiKit.GapSm;

            // Header (fixed px)
            var hdr = XeUiKit.Row(inner.RectTransform, XeUiKit.BtnMd, XeUiKit.GapSm, stretch: true);
            new GUITextBlock(
                new RectTransform(new Vector2(0.86f, 1f), hdr.RectTransform),
                TextManager.Get("xe.floor.title").Fallback("Floor Item Collector"),
                XeUiPalette.TextIceBright,
                GUIStyle.SubHeadingFont,
                Alignment.CenterLeft);
            XeUiKit.SquareTextButton(hdr.RectTransform, XeUiKit.BtnSm, "×", string.Empty, Close, style: "GUIButtonSmall", anchor: Anchor.CenterRight);

            // Category filter chip strip (reuses XeUiKit.CategoryIconSlot + native Barotrauma CategoryButton.* icons)
            int chipSz = Math.Clamp(GUI.IntScale(32f), 28, 36);
            var filterRow = XeUiKit.Row(inner.RectTransform, chipSz, XeUiKit.GapXs, stretch: false);
            filterChips.Clear();

            var filterIcon = new GUIImage(
                new RectTransform(new Point(Math.Max(18, GUI.IntScale(20f)), Math.Max(18, GUI.IntScale(20f))), filterRow.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionFilter),
                scaleToFit: true)
            {
                Color = XeUiPalette.TextMutedGray,
                CanBeFocused = false
            };
            _ = filterIcon;

            for (int i = 0; i < FilterDefs.Length; i++)
            {
                var (cat, styleName, key, fallback) = FilterDefs[i];
                string label = TextManager.Get(key).Fallback(fallback).Value;
                var sprite = XeRuleIconHelper.GetCategoryStyleSprite(styleName);
                var capturedCat = cat;
                var (frame, btn, icon) = XeUiKit.CategoryIconSlot(
                    filterRow.RectTransform,
                    chipSz,
                    sprite,
                    XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 232),
                    label,
                    () =>
                    {
                        categoryMask ^= capturedCat;
                        SyncFilterChipVisuals();
                        TriggerScan();
                    },
                    iconScale: 0.80f);
                filterChips.Add((cat, frame, btn, icon, label));
            }

            XeUiKit.VDivider(filterRow.RectTransform, heightPx: XeUiKit.DividerH);

            var allToggleBtn = XeUiKit.SquareIconButton(
                filterRow.RectTransform,
                chipSz,
                XeRuleIconHelper.GetCategoryStyleSprite("All"),
                TextManager.Get("MapEntityCategory.All").Fallback("All"),
                () =>
                {
                    const XeFloorCollectorCategory allMask =
                        XeFloorCollectorCategory.Materials |
                        XeFloorCollectorCategory.Misc |
                        XeFloorCollectorCategory.Consumables |
                        XeFloorCollectorCategory.Equipment |
                        XeFloorCollectorCategory.Weapons |
                        XeFloorCollectorCategory.Medical;
                    categoryMask = (categoryMask & allMask) == allMask
                        ? XeFloorCollectorCategory.DefaultMask
                        : allMask;
                    SyncFilterChipVisuals();
                    TriggerScan();
                },
                out _,
                XeRuleIconHelper.VanillaFramedIconNormal,
                iconScale: 0.80f);
            _ = allToggleBtn;
            SyncFilterChipVisuals();

            // Summary bar (fixed px)
            int summaryH = Math.Max(20, GUI.IntScale(22f));
            summaryLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0f), inner.RectTransform)
                {
                    MinSize = new Point(0, summaryH),
                    MaxSize = new Point(int.MaxValue, summaryH)
                },
                TextManager.Get("xe.floor.scanning").Fallback("Scanning..."),
                GUIStyle.TextColorDim,
                GUIStyle.SmallFont,
                Alignment.CenterLeft);

            // Results list (flexible — fills exact remaining interior height with zero overflow!)
            var listHost = new GUIFrame(
                new RectTransform(new Vector2(1f, 0.55f), inner.RectTransform)
                {
                    MinSize = new Point(0, 80)
                },
                "InnerFrameDark");
            resultListBox = XeUiKit.CreateListBox(new RectTransform(new Vector2(0.97f, 0.94f), listHost.RectTransform, Anchor.Center));

            // Status line (fixed px)
            int statusH = Math.Max(18, GUI.IntScale(20f));
            statusLabel = new GUITextBlock(
                new RectTransform(new Vector2(1f, 0f), inner.RectTransform)
                {
                    MinSize = new Point(0, statusH),
                    MaxSize = new Point(int.MaxValue, statusH)
                },
                string.Empty,
                XeUiPalette.TextSage,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true
            };

            // Actions (fixed px, strictly inside frame bottom)
            var actRow = XeUiKit.Row(inner.RectTransform, XeUiKit.BtnMd, XeUiKit.GapMd, stretch: true);
            var scanBtn = XeUiKit.SmallButton(
                actRow,
                0.38f,
                TextManager.Get("xe.floor.btn.scan").Fallback("Scan"),
                TriggerScan);
            _ = scanBtn;

            collectButton = XeUiKit.SmallButton(
                actRow,
                0.62f,
                TextManager.Get("xe.floor.btn.collect").Fallback("Collect All"),
                TriggerCollect);
            XeUiKit.ApplyPrimaryButtonStyle(collectButton);

            XeUiKit.FlushLayout(overlayFrame, commitVisible: true);
            TriggerScan();
        }

        private static void SyncFilterChipVisuals()
        {
            for (int i = 0; i < filterChips.Count; i++)
            {
                var (cat, frame, btn, icon, label) = filterChips[i];
                bool enabled = categoryMask.HasFlag(cat);
                btn.ToolTip = enabled ? $"{label} [ON]" : $"{label} [OFF]";
                if (enabled)
                {
                    frame.OutlineColor = XeRuleIconHelper.AllowColor;
                    frame.Color = XeUiPalette.WithAlpha(XeUiPalette.SuccessBgDark, 238);
                    icon.Color = Color.White;
                }
                else
                {
                    frame.OutlineColor = XeUiPalette.BorderTealStrong;
                    frame.Color = XeUiPalette.PanelElevated;
                    icon.Color = XeUiPalette.WithAlpha(XeUiPalette.ChartXeLoad, 210);
                }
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
            XeUiKit.FlushListBox(resultListBox, 0f);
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
            filterChips.Clear();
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
