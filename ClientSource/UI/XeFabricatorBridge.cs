#if CLIENT
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Adds an "XE Pull" button to vanilla Fabricators so players can pull missing
    /// recipe ingredients directly from the submarine's online XE storage grid.
    /// </summary>
    public static class XeFabricatorBridge
    {
        private sealed class OverlayState
        {
            public GUIButton? PullButton;
            public string? FeedbackText;
            public bool FeedbackIsError;
            public double FeedbackUntil;
        }

        private const double FeedbackDurationSeconds = 2.4;

        private static readonly FieldInfo? SelectedItemField = AccessTools.Field(typeof(Fabricator), "selectedItem");
        private static readonly ConditionalWeakTable<Fabricator, OverlayState> States = new ConditionalWeakTable<Fabricator, OverlayState>();
        private static bool isSubscribed;

        public static void Reset()
        {
            if (isSubscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
                isSubscribed = false;
            }
        }

        public static void OnCreateGuiPostfix(Fabricator __instance)
        {
            if (__instance == null || __instance.Item == null || __instance.Item.Removed)
            {
                return;
            }

            var guiFrame = __instance.GuiFrame;
            if (guiFrame == null)
            {
                return;
            }

            EnsureSubscribed();
            var state = States.GetOrCreateValue(__instance);

            var button = new GUIButton(
                new RectTransform(
                    new Point(GUI.IntScale(124f), GUI.IntScale(26f)),
                    guiFrame.RectTransform,
                    Anchor.TopRight)
                {
                    AbsoluteOffset = new Point(GUI.IntScale(14f), GUI.IntScale(8f))
                },
                GetDefaultButtonLabel(),
                style: "GUIButtonSmall")
            {
                IgnoreLayoutGroups = true,
                ToolTip = TextManager.Get("xe.ui.fabpull.tip")
                    .Fallback("Pull missing ingredients for the selected recipe from the online XE network"),
                OnClicked = (_, _) =>
                {
                    RequestPull(__instance);
                    return true;
                }
            };

            state.PullButton = button;
            state.FeedbackText = null;
            state.FeedbackUntil = 0;
            UpdateButtonState(__instance, state);
        }

        public static void OnUpdateHudPostfix(Fabricator __instance, Character character, float deltaTime, Camera cam)
        {
            if (__instance == null || __instance.Item == null || __instance.Item.Removed)
            {
                return;
            }

            EnsureSubscribed();
            if (!States.TryGetValue(__instance, out var state) || state.PullButton == null)
            {
                return;
            }

            UpdateButtonState(__instance, state);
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
            if (fab.Item == null || fab.Item.Removed)
            {
                return;
            }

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
            if (entityId == 0)
            {
                return;
            }

            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed)
            {
                return;
            }

            var fab = item.GetComponent<Fabricator>();
            if (fab == null || !States.TryGetValue(fab, out var state))
            {
                return;
            }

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
            if (button == null)
            {
                return;
            }

            var recipe = SelectedItemField?.GetValue(fab) as FabricationRecipe;
            bool hasRecipe = recipe != null && recipe.RecipeHash != 0;
            bool showingFeedback = !string.IsNullOrEmpty(state.FeedbackText) && Timing.TotalTime < state.FeedbackUntil;

            if (!showingFeedback && state.FeedbackText != null)
            {
                state.FeedbackText = null;
            }

            if (showingFeedback)
            {
                button.Text = state.FeedbackText ?? string.Empty;
                var color = state.FeedbackIsError ? GUIStyle.Red : GUIStyle.Green;
                button.TextColor = color;
                button.HoverTextColor = color;
                button.SelectedTextColor = color;
                button.Enabled = true;
            }
            else
            {
                button.Text = GetDefaultButtonLabel();
                button.TextColor = hasRecipe ? GUIStyle.TextColorNormal : GUIStyle.TextColorDim;
                button.HoverTextColor = GUIStyle.TextColorBright;
                button.SelectedTextColor = GUIStyle.TextColorBright;
                button.Enabled = hasRecipe && !fab.IsActive;
            }
        }

        private static string GetDefaultButtonLabel()
        {
            return TextManager.Get("xe.ui.fabpull").Fallback("XE Pull").Value;
        }
    }
}
#endif
