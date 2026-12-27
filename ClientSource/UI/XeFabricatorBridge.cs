#if CLIENT
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Network;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Lazily injects an "XE Pull" button onto managed player-submarine Fabricators when opened.
    /// Outpost vending machines (capacity=0 input) and unmanaged fabricators never receive a button.
    /// </summary>
    public static class XeFabricatorBridge
    {
        private sealed class OverlayState
        {
            public GUIFrame? BoundFrame;
            public GUIButton? PullButton;
            public GUIImage? IconImage;
            public GUITextBlock? LabelText;
            public string? FeedbackText;
            public bool FeedbackIsError;
            public double FeedbackUntil;
        }

        private const double FeedbackDurationSeconds = 2.4;

        private static readonly FieldInfo? SelectedItemField = AccessTools.Field(typeof(Fabricator), "selectedItem");
        private static readonly ConditionalWeakTable<Fabricator, OverlayState> States = new();
        private static bool isSubscribed;

        public static void Reset()
        {
            if (isSubscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
                isSubscribed = false;
            }
        }

        public static void OnSelectPostfix(Fabricator __instance, Character character)
        {
            if (character != Character.Controlled) { return; }
            if (__instance == null || __instance.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateButton(__instance);
        }

        public static void OnUpdateHudPostfix(Fabricator __instance, Character character, float deltaTime, Camera cam)
        {
            if (__instance == null || __instance.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateButton(__instance);
        }

        private static bool IsFabricatorManaged(Fabricator fab)
        {
            var item = fab?.Item;
            if (item == null || item.Removed || !XeLinkerComponent.IsVanillaFabricator(item))
            {
                return false;
            }
            CharacterTeamType team = Character.Controlled?.TeamID ?? CharacterTeamType.None;
            if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(item.Submarine, team))
            {
                return false;
            }
            if (Authority.IsServerAuthority && XeServices.Network?.IsFabricatorManaged(item.ID) == true)
            {
                return true;
            }

            if (Authority.IsClientOnly)
            {
                var controllers = XeNodeRegistry.GetControllers();
                for (int i = 0; i < controllers.Count; i++)
                {
                    var ctrlItem = controllers[i];
                    if (ctrlItem == null || ctrlItem.Removed || !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(ctrlItem.Submarine, team))
                    {
                        continue;
                    }
                    if (ReferenceEquals(item.Submarine, ctrlItem.Submarine) ||
                        SubmarineBoundaryGuard.AreSubmarinesConnected(item.Submarine, ctrlItem.Submarine))
                    {
                        if (ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl &&
                            (ctrl.HasPower || ctrl.IsSupplyingWirelessPower || XeDebugMode.Enabled))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static void EnsureOrUpdateButton(Fabricator fab)
        {
            bool managed = IsFabricatorManaged(fab);
            if (!managed)
            {
                if (States.TryGetValue(fab, out var existing) && existing.PullButton != null)
                {
                    existing.PullButton.Visible = false;
                }
                return;
            }

            var guiFrame = fab.GuiFrame;
            if (guiFrame == null) { return; }

            EnsureSubscribed();
            var state = States.GetOrCreateValue(fab);
            if (state.PullButton == null || !ReferenceEquals(state.BoundFrame, guiFrame))
            {
                if (state.PullButton != null)
                {
                    state.PullButton.Parent?.RemoveChild(state.PullButton);
                    state.PullButton = null;
                }

                var button = new GUIButton(
                    new RectTransform(
                        new Point(GUI.IntScale(128f), GUI.IntScale(26f)),
                        guiFrame.RectTransform,
                        Anchor.TopRight,
                        isFixedSize: true)
                    {
                        AbsoluteOffset = new Point(GUI.IntScale(14f), GUI.IntScale(8f))
                    },
                    string.Empty,
                    style: "GUIButtonSmall")
                {
                    IgnoreLayoutGroups = true,
                    ToolTip = TextManager.Get("xe.ui.fabpull.tip")
                        .Fallback("Pull missing ingredients for the selected recipe from the online XE network"),
                    OnClicked = (_, _) =>
                    {
                        RequestPull(fab);
                        return true;
                    }
                };

                var contentRow = new GUILayoutGroup(
                    new RectTransform(new Vector2(0.90f, 0.86f), button.RectTransform, Anchor.Center),
                    isHorizontal: true,
                    Anchor.Center)
                {
                    Stretch = false,
                    AbsoluteSpacing = GUI.IntScale(5f),
                    CanBeFocused = false
                };

                GUIImage? iconImg = null;
                if (XeRuleIconHelper.GetXeHeaderIconSprite() is { } xeSprite)
                {
                    int iconSize = GUI.IntScale(18f);
                    iconImg = new GUIImage(
                        new RectTransform(new Point(iconSize, iconSize), contentRow.RectTransform, isFixedSize: true),
                        xeSprite,
                        scaleToFit: true)
                    {
                        Color = XeUiPalette.TextSage,
                        CanBeFocused = false
                    };
                }

                var labelText = new GUITextBlock(
                    new RectTransform(new Vector2(0.76f, 1f), contentRow.RectTransform),
                    GetDefaultButtonLabel(),
                    GUIStyle.TextColorNormal,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                state.BoundFrame = guiFrame;
                state.PullButton = button;
                state.IconImage = iconImg;
                state.LabelText = labelText;
                state.FeedbackText = null;
                state.FeedbackUntil = 0;
            }

            state.PullButton.Visible = true;
            UpdateButtonState(fab, state);
        }

        private static void EnsureSubscribed()
        {
            if (!isSubscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
                XeCommandBus.OnCommandFeedback += OnCommandFeedback;
                isSubscribed = true;
            }
        }

        private static void RequestPull(Fabricator fab)
        {
            if (fab.Item == null || fab.Item.Removed) { return; }

            if (SelectedItemField?.GetValue(fab) is not FabricationRecipe recipe || recipe.RecipeHash == 0)
            {
                if (States.TryGetValue(fab, out var state))
                {
                    ShowFeedback(state, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.fabmissing"));
                }
                return;
            }

            int cycles = Math.Clamp(fab.AmountToFabricate, 1, 20);
            XeCommandBus.RequestFabricatorPull(fab.Item.ID, recipe.RecipeHash, cycles, Character.Controlled);
        }

        private static void OnCommandFeedback(ushort entityId, XeCommandResult result)
        {
            if (entityId == 0) { return; }
            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed) { return; }

            var fab = item.GetComponent<Fabricator>();
            if (fab == null || !States.TryGetValue(fab, out var state)) { return; }

            ShowFeedback(state, result);
        }

        private static void ShowFeedback(OverlayState state, XeCommandResult result)
        {
            state.FeedbackText = TerminalViewModel.FormatFeedback(result);
            state.FeedbackIsError = !result.Success;
            state.FeedbackUntil = Timing.TotalTime + FeedbackDurationSeconds;
        }

        private static void UpdateButtonState(Fabricator fab, OverlayState state)
        {
            var button = state.PullButton;
            if (button == null) { return; }

            var recipe = SelectedItemField?.GetValue(fab) as FabricationRecipe;
            bool hasRecipe = recipe != null && recipe.RecipeHash != 0;
            bool showingFeedback = !string.IsNullOrEmpty(state.FeedbackText) && Timing.TotalTime < state.FeedbackUntil;

            if (!showingFeedback && state.FeedbackText != null)
            {
                state.FeedbackText = null;
            }

            Color textClr;
            if (showingFeedback)
            {
                if (state.LabelText != null) { state.LabelText.Text = state.FeedbackText ?? string.Empty; }
                textClr = state.FeedbackIsError ? GUIStyle.Red : GUIStyle.Green;
                button.Enabled = hasRecipe && !fab.IsActive;
            }
            else
            {
                if (state.LabelText != null) { state.LabelText.Text = GetDefaultButtonLabel(); }
                textClr = hasRecipe ? GUIStyle.TextColorNormal : GUIStyle.TextColorDim;
                button.Enabled = hasRecipe && !fab.IsActive;
            }

            if (state.LabelText != null) { state.LabelText.TextColor = textClr; }
            if (state.IconImage != null)
            {
                state.IconImage.Color = showingFeedback
                    ? textClr
                    : (hasRecipe && !fab.IsActive ? XeUiPalette.TextSage : new Color(125, 140, 135, 140));
            }
        }

        private static string GetDefaultButtonLabel()
        {
            return TextManager.Get("xe.ui.fabpull").Fallback("XE Pull").Value;
        }
    }
}
#endif
