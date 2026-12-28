using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using HarmonyLib;

namespace XenoEnergistics.Automation
{
    /// <summary>
    /// Cached reflection adapter for driving vanilla Barotrauma Fabricator components
    /// without player interaction: 0 skill XP, fixed Q0 quality, true recipe duration, and MP event sync.
    /// </summary>
    public static class VanillaFabricatorAdapter
    {
        private static readonly MethodInfo? StartFabricatingMethod = AccessTools.Method(
            typeof(Fabricator),
            "StartFabricating",
            new[] { typeof(FabricationRecipe), typeof(Character), typeof(bool) });

        private static readonly MethodInfo? CancelFabricatingMethod = AccessTools.Method(
            typeof(Fabricator),
            "CancelFabricating",
            new[] { typeof(Character) });

        private static readonly FieldInfo? FabricatedItemField = AccessTools.Field(typeof(Fabricator), "fabricatedItem");
        private static readonly FieldInfo? RequiredTimeField = AccessTools.Field(typeof(Fabricator), "requiredTime");
        private static readonly FieldInfo? TimeUntilReadyField = AccessTools.Field(typeof(Fabricator), "timeUntilReady");
        private static readonly FieldInfo? AmountRemainingField = AccessTools.Field(typeof(Fabricator), "amountRemaining");
        private static readonly FieldInfo? ProgressStateField = AccessTools.Field(typeof(Fabricator), "progressState");
        private static readonly FieldInfo? FabricationRecipesField = AccessTools.Field(typeof(Fabricator), "fabricationRecipes");

        public static bool IsBusy(Fabricator? fab)
        {
            if (fab == null || fab.Item == null || fab.Item.Removed)
            {
                return false;
            }

            if (fab.IsActive)
            {
                return true;
            }

            return FabricatedItemField?.GetValue(fab) != null;
        }

        public static float GetProgress(Fabricator? fab)
        {
            if (fab == null || ProgressStateField == null)
            {
                return 0f;
            }

            object? val = ProgressStateField.GetValue(fab);
            return val is float f ? Math.Clamp(f, 0f, 1f) : 0f;
        }

        public static Identifier GetActiveTargetIdentifier(Fabricator? fab)
        {
            if (fab == null || FabricatedItemField == null)
            {
                return Identifier.Empty;
            }

            return FabricatedItemField.GetValue(fab) is FabricationRecipe recipe && recipe.TargetItem != null
                ? recipe.TargetItem.Identifier
                : Identifier.Empty;
        }

        public static bool TryGetRecipe(Fabricator? fab, uint recipeHash, out FabricationRecipe? recipe)
        {
            recipe = null;
            if (fab == null || recipeHash == 0 || FabricationRecipesField == null)
            {
                return false;
            }

            object? dictObj = FabricationRecipesField.GetValue(fab);
            if (dictObj is IReadOnlyDictionary<uint, FabricationRecipe> roDict)
            {
                return roDict.TryGetValue(recipeHash, out recipe);
            }
            if (dictObj is IDictionary dict && dict.Contains(recipeHash))
            {
                recipe = dict[recipeHash] as FabricationRecipe;
                return recipe != null;
            }
            return false;
        }

        public static bool HasRecipe(Fabricator? fab, uint recipeHash)
        {
            if (fab == null || recipeHash == 0 || FabricationRecipesField == null)
            {
                return false;
            }

            object? dictObj = FabricationRecipesField.GetValue(fab);
            if (dictObj is IReadOnlyDictionary<uint, FabricationRecipe> roDict)
            {
                return roDict.ContainsKey(recipeHash);
            }
            if (dictObj is IDictionary dict)
            {
                return dict.Contains(recipeHash);
            }
            return false;
        }

        public static string? LastStartFailureReason { get; private set; }

        public static bool TryStartAutomatedCycle(Fabricator fab, FabricationRecipe recipe)
        {
            LastStartFailureReason = null;
            if (fab == null || recipe == null || fab.Item == null || fab.Item.Removed)
            {
                LastStartFailureReason = "fab/recipe/item null or removed";
                return false;
            }

            if (IsBusy(fab) || StartFabricatingMethod == null)
            {
                LastStartFailureReason = StartFabricatingMethod == null
                    ? "StartFabricatingMethod reflection null"
                    : $"fab busy (IsActive={fab.IsActive}, fabricatedItem={(FabricatedItemField?.GetValue(fab) != null)})";
                return false;
            }

            if (fab.InputContainer?.Inventory == null || fab.OutputContainer?.Inventory == null)
            {
                LastStartFailureReason = "InputContainer or OutputContainer inventory null";
                return false;
            }

            if (!HasRecipe(fab, recipe.RecipeHash))
            {
                LastStartFailureReason = $"fab does not contain recipeHash={recipe.RecipeHash} ({recipe.TargetItem?.Identifier})";
                return false;
            }

            try
            {
                StartFabricatingMethod.Invoke(fab, new object?[] { recipe, null, false });
            }
            catch (Exception ex)
            {
                LastStartFailureReason = $"StartFabricating threw: {ex.InnerException?.Message ?? ex.Message}";
                return false;
            }

            if (!fab.IsActive)
            {
                int inCnt = 0;
                foreach (var it in fab.InputContainer.Inventory.AllItems) { if (it != null && !it.Removed) { inCnt++; } }
                int outCnt = 0;
                foreach (var it in fab.OutputContainer.Inventory.AllItems) { if (it != null && !it.Removed) { outCnt++; } }
                LastStartFailureReason = $"fab.IsActive=false after StartFabricating (HasPower={fab.HasPower}, inItems={inCnt}, outItems={outCnt}, target={recipe.TargetItem?.Identifier})";
                return false;
            }

            // Null user causes vanilla GetRequiredTime -> FabricationDegreeOfSuccess(null) -> 0 -> clamped 0.01 (100x slower!).
            // Override with clean neutral machine time scaled only by the Fabricator's own FabricationSpeed.
            float machineSpeed = fab.Item.StatManager != null
                ? fab.Item.StatManager.GetAdjustedValueMultiplicative(ItemTalentStats.FabricationSpeed, fab.FabricationSpeed)
                : fab.FabricationSpeed;
            float cleanTime = Math.Max(0.5f, recipe.RequiredTime / Math.Max(0.1f, machineSpeed));

            RequiredTimeField?.SetValue(fab, cleanTime);
            TimeUntilReadyField?.SetValue(fab, cleanTime);
            AmountRemainingField?.SetValue(fab, 1);

#if SERVER
            if (Authority.IsMultiplayerServer)
            {
                fab.Item.CreateServerEvent(fab);
            }
#endif
            return true;
        }

        public static bool TryStartManualCycle(Fabricator fab, FabricationRecipe recipe, Character? actor, int amountToFabricate)
        {
            LastStartFailureReason = null;
            if (fab == null || recipe == null || fab.Item == null || fab.Item.Removed)
            {
                LastStartFailureReason = "fab/recipe/item null or removed";
                return false;
            }
            if (IsBusy(fab) || StartFabricatingMethod == null)
            {
                LastStartFailureReason = "fab busy or StartFabricatingMethod null";
                return false;
            }
            if (fab.InputContainer?.Inventory == null || fab.OutputContainer?.Inventory == null)
            {
                LastStartFailureReason = "inventory null";
                return false;
            }
            if (!HasRecipe(fab, recipe.RecipeHash))
            {
                LastStartFailureReason = "recipe not on fabricator";
                return false;
            }
            if (!fab.OutputContainer.Inventory.CanProbablyBePut(recipe.TargetItem, recipe.OutCondition * recipe.TargetItem.Health))
            {
                LastStartFailureReason = "output container full";
                return false;
            }

            int clampedAmount = Math.Clamp(amountToFabricate, 1, 99);
            fab.AmountToFabricate = clampedAmount;
            AmountRemainingField?.SetValue(fab, clampedAmount);

            try
            {
                StartFabricatingMethod.Invoke(fab, new object?[] { recipe, actor, true });
            }
            catch (Exception ex)
            {
                LastStartFailureReason = $"StartFabricating threw: {ex.InnerException?.Message ?? ex.Message}";
                return false;
            }

            if (!fab.IsActive)
            {
                LastStartFailureReason = "fab.IsActive=false after manual StartFabricating";
                return false;
            }

#if SERVER
            if (Authority.IsMultiplayerServer)
            {
                fab.Item.CreateServerEvent(fab);
            }
#endif
            return true;
        }

        public static void CancelAutomated(Fabricator? fab)
        {
            if (fab == null || fab.Item == null || fab.Item.Removed)
            {
                return;
            }

            try
            {
                CancelFabricatingMethod?.Invoke(fab, new object?[] { null });
            }
            catch
            {
                // Ignore optional reflection signature mismatch cleanly
            }
#if SERVER
            if (Authority.IsMultiplayerServer)
            {
                fab.Item.CreateServerEvent(fab);
            }
#endif
        }

        public static bool AnyCrewHasRecipe(Character? actor, ItemPrefab targetPrefab)
        {
            if (targetPrefab == null)
            {
                return false;
            }

            if (XeDebugMode.Enabled)
            {
                return true;
            }

            if (actor != null && actor.HasRecipeForItem(targetPrefab.Identifier))
            {
                return true;
            }

            var crew = GameSession.GetSessionCrewCharacters(CharacterType.Both);
            if (crew != null)
            {
                foreach (var c in crew)
                {
                    if (c == null || c.Removed) { continue; }
                    if (actor != null && actor.TeamID != CharacterTeamType.None && c.TeamID != CharacterTeamType.None)
                    {
                        if (c.TeamID != actor.TeamID) { continue; }
                    }
                    else if (!c.IsOnPlayerTeam)
                    {
                        continue;
                    }

                    if (c.HasRecipeForItem(targetPrefab.Identifier))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
