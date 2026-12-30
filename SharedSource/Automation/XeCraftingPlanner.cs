using System;
using System.Collections.Generic;
using Barotrauma;

namespace XenoEnergistics.Automation
{
    public sealed class XeRecipeIngredient
    {
        public Identifier DefaultItem { get; }
        public IReadOnlyList<Identifier> AcceptedIdentifiers { get; }
        public int Amount { get; }
        public float MinCondition { get; }
        public float MaxCondition { get; }
        public bool UseCondition { get; }
        public bool HasConditionConstraint => MinCondition > 0.0001f || MaxCondition < 0.9999f;
        public bool IsDefaultFullCondition => MinCondition >= 0.9999f && MaxCondition >= 0.9999f;
        public int MinCondPermille => Math.Clamp((int)MathF.Round(MinCondition * 1000f), 0, 1000);
        public int MaxCondPermille => Math.Clamp((int)MathF.Round(MaxCondition * 1000f), 0, 1000);

        public XeRecipeIngredient(
            Identifier defaultItem,
            IReadOnlyList<Identifier> acceptedIdentifiers,
            int amount,
            float minCondition = 0f,
            float maxCondition = 1f,
            bool useCondition = false)
        {
            DefaultItem = defaultItem;
            AcceptedIdentifiers = acceptedIdentifiers ?? Array.Empty<Identifier>();
            Amount = Math.Max(1, amount);
            MinCondition = minCondition;
            MaxCondition = maxCondition;
            UseCondition = useCondition;
        }
    }

    public sealed class XeRecipeSpec
    {
        public uint RecipeHash { get; }
        public Identifier TargetIdentifier { get; }
        public int OutputAmount { get; }
        public float RequiredTime { get; }
        public int? FixedQuality { get; }
        public IReadOnlyList<Identifier> SuitableFabricators { get; }
        public IReadOnlyList<XeRecipeIngredient> Ingredients { get; }
        public bool RequiresRecipe { get; }
        public bool HideForNonTraitors { get; }
        public int RequiredMoney { get; }
        public string DisplayName { get; }
        public float OutCondition { get; }

        public XeRecipeSpec(
            uint recipeHash,
            Identifier targetIdentifier,
            int outputAmount,
            float requiredTime,
            int? fixedQuality,
            IReadOnlyList<Identifier> suitableFabricators,
            IReadOnlyList<XeRecipeIngredient> ingredients,
            bool requiresRecipe = false,
            bool hideForNonTraitors = false,
            int requiredMoney = 0,
            string? displayName = null,
            float outCondition = 1f)
        {
            RecipeHash = recipeHash;
            TargetIdentifier = targetIdentifier;
            OutputAmount = Math.Max(1, outputAmount);
            RequiredTime = Math.Max(0.1f, requiredTime);
            FixedQuality = fixedQuality;
            SuitableFabricators = suitableFabricators ?? Array.Empty<Identifier>();
            Ingredients = ingredients ?? Array.Empty<XeRecipeIngredient>();
            RequiresRecipe = requiresRecipe;
            HideForNonTraitors = hideForNonTraitors;
            RequiredMoney = requiredMoney;
            DisplayName = displayName ?? string.Empty;
            OutCondition = Math.Clamp(outCondition, 0f, 1f);
        }
    }

    public sealed class XeCraftPlanStep
    {
        public uint RecipeHash { get; }
        public Identifier TargetIdentifier { get; }
        public int CraftCycles { get; }
        public int TotalOutputAmount { get; }
        public IReadOnlyList<Identifier> SuitableFabricators { get; }

        public XeCraftPlanStep(
            uint recipeHash,
            Identifier targetIdentifier,
            int craftCycles,
            int totalOutputAmount,
            IReadOnlyList<Identifier> suitableFabricators)
        {
            RecipeHash = recipeHash;
            TargetIdentifier = targetIdentifier;
            CraftCycles = craftCycles;
            TotalOutputAmount = totalOutputAmount;
            SuitableFabricators = suitableFabricators;
        }
    }

    public sealed class XeMissingMaterial
    {
        public Identifier Identifier { get; }
        public int MissingCount { get; }

        public XeMissingMaterial(Identifier identifier, int missingCount)
        {
            Identifier = identifier;
            MissingCount = missingCount;
        }
    }

    public sealed class XeCraftPlan
    {
        public bool CanCraft { get; }
        public IReadOnlyList<XeCraftPlanStep> Steps { get; }
        public IReadOnlyList<XeMissingMaterial> Missing { get; }
        public IReadOnlyDictionary<Identifier, int> ConsumedStock { get; }

        public XeCraftPlan(
            bool canCraft,
            IReadOnlyList<XeCraftPlanStep> steps,
            IReadOnlyList<XeMissingMaterial> missing,
            IReadOnlyDictionary<Identifier, int> consumedStock)
        {
            CanCraft = canCraft;
            Steps = steps;
            Missing = missing;
            ConsumedStock = consumedStock;
        }
    }

    /// <summary>
    /// Pure C# AE2-style recursive crafting planner.
    /// Resolves multi-step dependencies bottom-up using existing stock first,
    /// prevents double-counting shared ingredients, reuses intermediate surplus,
    /// detects cycles, and collects missing base materials.
    /// </summary>
    public static class XeCraftingPlanner
    {
        public static bool IsRecipeSupported(XeRecipeSpec recipe, IReadOnlySet<Identifier> supportedMachineTypes)
        {
            if (recipe == null || supportedMachineTypes == null || supportedMachineTypes.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < recipe.SuitableFabricators.Count; i++)
            {
                if (supportedMachineTypes.Contains(recipe.SuitableFabricators[i]))
                {
                    return true;
                }
            }

            return false;
        }

        public static int ComputeDirectCraftableCycles(
            XeRecipeSpec recipe,
            IReadOnlyDictionary<Identifier, int> availableStock,
            IReadOnlyDictionary<Identifier, int>? usableOnlyStock = null,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? conditionStock = null,
            int maxCycles = 1000)
        {
            if (recipe == null || availableStock == null || recipe.Ingredients.Count == 0 || maxCycles <= 0)
            {
                return 0;
            }

            int ingCount = recipe.Ingredients.Count;
            bool anyCond = false;
            for (int i = 0; i < ingCount; i++)
            {
                var ing = recipe.Ingredients[i];
                if (SumAvailableForIngredient(ing, availableStock, usableOnlyStock, conditionStock) < ing.Amount) { return 0; }
                if (ing.HasConditionConstraint) { anyCond = true; }
            }
            if (ingCount == 1 && maxCycles == 1) { return 1; }

            var touchedIds = new HashSet<Identifier>(ingCount * 2);
            bool hasSharedId = false;
            for (int i = 0; i < ingCount; i++)
            {
                var ing = recipe.Ingredients[i];
                if (!ing.DefaultItem.IsEmpty && !touchedIds.Add(ing.DefaultItem)) { hasSharedId = true; }
                for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
                {
                    var alt = ing.AcceptedIdentifiers[a];
                    if (!alt.IsEmpty && alt != ing.DefaultItem && !touchedIds.Add(alt)) { hasSharedId = true; }
                }
            }
            if (maxCycles == 1 && !hasSharedId) { return 1; }

            var tempStock = new Dictionary<Identifier, int>(touchedIds.Count);
            Dictionary<Identifier, int>? tempUsable = usableOnlyStock != null ? new Dictionary<Identifier, int>(touchedIds.Count) : null;
            foreach (var id in touchedIds)
            {
                if (availableStock.TryGetValue(id, out int av) && av > 0) { tempStock[id] = av; }
                if (tempUsable != null && usableOnlyStock!.TryGetValue(id, out int uv) && uv > 0) { tempUsable[id] = uv; }
            }
            Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? tempCond = null;
            if (anyCond && conditionStock != null && conditionStock.Count > 0)
            {
                tempCond = new Dictionary<(Identifier, int, int), int>();
                foreach (var kvp in conditionStock)
                {
                    if (kvp.Value > 0 && touchedIds.Contains(kvp.Key.Id)) { tempCond[kvp.Key] = kvp.Value; }
                }
            }

            int limit = Math.Min(maxCycles, 1000);
            int cycles = 0;
            while (cycles < limit)
            {
                bool possible = true;
                for (int i = 0; i < ingCount; i++)
                {
                    var ing = recipe.Ingredients[i];
                    if (ConsumeIngredientFromStock(ing, ing.Amount, tempStock, consumedStock: null, usableLimit: tempUsable, conditionStock: tempCond) > 0)
                    {
                        possible = false;
                        break;
                    }
                }
                if (!possible) { break; }
                cycles++;
            }
            return cycles;
        }

        public static bool CanAnyMissingIngredientBeSubCrafted(
            XeRecipeSpec spec,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>>? recipesByTarget,
            IReadOnlyDictionary<Identifier, int>? availableStock,
            IReadOnlySet<Identifier> supportedMachineTypes,
            IReadOnlyDictionary<Identifier, int>? usableOnlyStock = null,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? conditionStock = null)
        {
            if (spec == null || recipesByTarget == null || availableStock == null || supportedMachineTypes == null || supportedMachineTypes.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < spec.Ingredients.Count; i++)
            {
                var ing = spec.Ingredients[i];
                int have = SumAvailableForIngredient(ing, availableStock, usableOnlyStock, conditionStock);

                if (have >= ing.Amount)
                {
                    continue;
                }

                // Freshly fabricated sub-items start at 100% (or OutCondition), so they cannot satisfy a depleted/recycle MaxCondition < 1 requirement.
                if (ing.MaxCondition < 0.9999f)
                {
                    return false;
                }

                bool hasSupportedSubRecipe = HasAnySupportedRecipe(ing.DefaultItem, recipesByTarget, supportedMachineTypes);
                if (!hasSupportedSubRecipe)
                {
                    for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
                    {
                        var alt = ing.AcceptedIdentifiers[a];
                        if (alt.IsEmpty || alt == ing.DefaultItem) { continue; }
                        if (HasAnySupportedRecipe(alt, recipesByTarget, supportedMachineTypes))
                        {
                            hasSupportedSubRecipe = true;
                            break;
                        }
                    }
                }

                if (!hasSupportedSubRecipe)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasAnySupportedRecipe(
            Identifier targetId,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>> recipesByTarget,
            IReadOnlySet<Identifier> supportedMachineTypes)
        {
            if (targetId.IsEmpty || !recipesByTarget.TryGetValue(targetId, out var candidates) || candidates == null)
            {
                return false;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                var r = candidates[i];
                if (r.HideForNonTraitors || r.RequiredMoney > 0) { continue; }
                if (IsRecipeSupported(r, supportedMachineTypes))
                {
                    return true;
                }
            }

            return false;
        }

        public static XeCraftPlan PlanCraft(
            XeRecipeSpec rootRecipe,
            int desiredOutputCount,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>> recipesByTarget,
            IReadOnlyDictionary<Identifier, int> availableStock,
            IReadOnlySet<Identifier> supportedMachineTypes,
            int maxDepth = 6,
            Func<XeRecipeSpec, bool>? isRecipeUnlocked = null,
            IReadOnlyDictionary<Identifier, int>? usableOnlyStock = null,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? conditionStock = null)
        {
            if (rootRecipe == null)
            {
                return new XeCraftPlan(
                    false,
                    Array.Empty<XeCraftPlanStep>(),
                    Array.Empty<XeMissingMaterial>(),
                    new Dictionary<Identifier, int>());
            }

            var workingStock = new Dictionary<Identifier, int>();
            if (availableStock != null)
            {
                foreach (var kvp in availableStock)
                {
                    if (kvp.Value > 0)
                    {
                        workingStock[kvp.Key] = kvp.Value;
                    }
                }
            }

            Dictionary<Identifier, int>? workingUsableStock = null;
            if (usableOnlyStock != null)
            {
                workingUsableStock = new Dictionary<Identifier, int>(usableOnlyStock.Count);
                foreach (var kvp in usableOnlyStock)
                {
                    if (kvp.Value > 0)
                    {
                        workingUsableStock[kvp.Key] = kvp.Value;
                    }
                }
            }

            Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? workingConditionStock = CopyConditionStock(conditionStock);
            var craftedSurplusByCond = new Dictionary<(Identifier Id, int OutCondPermille), int>();

            var consumedStock = new Dictionary<Identifier, int>();
            var missingMap = new Dictionary<Identifier, int>();
            var steps = new List<XeCraftPlanStep>();
            var visiting = new HashSet<Identifier> { rootRecipe.TargetIdentifier };

            int safeDesired = Math.Max(1, desiredOutputCount);
            int rootCycles = (int)Math.Ceiling((double)safeDesired / rootRecipe.OutputAmount);

            PlanNode(
                rootRecipe,
                rootCycles,
                depth: 0,
                maxDepth: Math.Max(0, maxDepth),
                recipesByTarget,
                workingStock,
                workingUsableStock,
                workingConditionStock,
                craftedSurplusByCond,
                consumedStock,
                missingMap,
                steps,
                visiting,
                supportedMachineTypes,
                isRecipeUnlocked);

            var missingList = new List<XeMissingMaterial>(missingMap.Count);
            foreach (var kvp in missingMap)
            {
                if (kvp.Value > 0)
                {
                    missingList.Add(new XeMissingMaterial(kvp.Key, kvp.Value));
                }
            }

            missingList.Sort(static (a, b) => string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.OrdinalIgnoreCase));

            bool supported = IsRecipeSupported(rootRecipe, supportedMachineTypes) && (isRecipeUnlocked == null || isRecipeUnlocked(rootRecipe));
            bool canCraft = supported && missingList.Count == 0 && steps.Count > 0;
            return new XeCraftPlan(canCraft, steps, missingList, consumedStock);
        }

        public static int ComputeMaxCraftableOutput(
            XeRecipeSpec rootRecipe,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>> recipesByTarget,
            IReadOnlyDictionary<Identifier, int> availableStock,
            IReadOnlySet<Identifier> supportedMachineTypes,
            int maxCyclesCap = 999,
            int maxDepth = 6,
            Func<XeRecipeSpec, bool>? isRecipeUnlocked = null,
            IReadOnlyDictionary<Identifier, int>? usableOnlyStock = null,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? conditionStock = null)
        {
            if (rootRecipe == null || maxCyclesCap <= 0 || !IsRecipeSupported(rootRecipe, supportedMachineTypes))
            {
                return 0;
            }
            if (isRecipeUnlocked != null && !isRecipeUnlocked(rootRecipe))
            {
                return 0;
            }

            bool CanCraftCycles(int cycles)
            {
                return PlanCraft(
                    rootRecipe,
                    checked(cycles * rootRecipe.OutputAmount),
                    recipesByTarget,
                    availableStock,
                    supportedMachineTypes,
                    maxDepth,
                    isRecipeUnlocked,
                    usableOnlyStock,
                    conditionStock).CanCraft;
            }

            if (!CanCraftCycles(1))
            {
                return 0;
            }

            int low = 1;
            int high = 1;
            while (high < maxCyclesCap)
            {
                int next = Math.Min(maxCyclesCap, high * 2);
                if (CanCraftCycles(next))
                {
                    low = next;
                    high = next;
                }
                else
                {
                    high = next;
                    break;
                }
            }

            while (low + 1 < high)
            {
                int mid = low + ((high - low) / 2);
                if (CanCraftCycles(mid))
                {
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            return low * rootRecipe.OutputAmount;
        }

        private static void PlanNode(
            XeRecipeSpec recipe,
            int cycles,
            int depth,
            int maxDepth,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>>? recipesByTarget,
            Dictionary<Identifier, int> workingStock,
            Dictionary<Identifier, int>? workingUsableStock,
            Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? workingConditionStock,
            Dictionary<(Identifier Id, int OutCondPermille), int> craftedSurplusByCond,
            Dictionary<Identifier, int> consumedStock,
            Dictionary<Identifier, int> missingMap,
            List<XeCraftPlanStep> steps,
            HashSet<Identifier> visiting,
            IReadOnlySet<Identifier> supportedMachineTypes,
            Func<XeRecipeSpec, bool>? isRecipeUnlocked)
        {
            for (int i = 0; i < recipe.Ingredients.Count; i++)
            {
                var ing = recipe.Ingredients[i];
                long neededLong = (long)ing.Amount * Math.Max(0, cycles);
                int needed = neededLong > int.MaxValue ? int.MaxValue : (int)neededLong;
                int remaining = ConsumeIngredientFromStock(
                    ing,
                    needed,
                    workingStock,
                    consumedStock,
                    workingUsableStock,
                    workingConditionStock,
                    craftedSurplusByCond);

                if (remaining <= 0)
                {
                    continue;
                }

                XeRecipeSpec? subRecipe = null;
                if (depth < maxDepth && recipesByTarget != null && ing.MaxCondition >= 0.9999f)
                {
                    subRecipe = FindSubRecipe(ing, recipesByTarget, visiting, supportedMachineTypes, isRecipeUnlocked, workingStock, workingUsableStock, workingConditionStock);
                }

                if (subRecipe != null)
                {
                    int subCycles = (int)Math.Ceiling((double)remaining / subRecipe.OutputAmount);
                    int produced = subCycles * subRecipe.OutputAmount;

                    visiting.Add(subRecipe.TargetIdentifier);
                    PlanNode(
                        subRecipe,
                        subCycles,
                        depth + 1,
                        maxDepth,
                        recipesByTarget,
                        workingStock,
                        workingUsableStock,
                        workingConditionStock,
                        craftedSurplusByCond,
                        consumedStock,
                        missingMap,
                        steps,
                        visiting,
                        supportedMachineTypes,
                        isRecipeUnlocked);
                    visiting.Remove(subRecipe.TargetIdentifier);

                    int surplus = produced - remaining;
                    if (surplus > 0)
                    {
                        workingStock.TryGetValue(subRecipe.TargetIdentifier, out int existing);
                        workingStock[subRecipe.TargetIdentifier] = existing + surplus;
                        if (workingUsableStock != null && subRecipe.OutCondition >= 0.2f)
                        {
                            workingUsableStock.TryGetValue(subRecipe.TargetIdentifier, out int existingUsable);
                            workingUsableStock[subRecipe.TargetIdentifier] = existingUsable + surplus;
                        }
                        int outCondPermille = (int)Math.Round(Math.Clamp(subRecipe.OutCondition, 0f, 1f) * 1000f);
                        var surplusKey = (subRecipe.TargetIdentifier, outCondPermille);
                        craftedSurplusByCond.TryGetValue(surplusKey, out int existingSurplus);
                        craftedSurplusByCond[surplusKey] = existingSurplus + surplus;
                    }
                }
                else
                {
                    Identifier missingId = !ing.DefaultItem.IsEmpty
                        ? ing.DefaultItem
                        : (ing.AcceptedIdentifiers.Count > 0 ? ing.AcceptedIdentifiers[0] : Identifier.Empty);
                    if (!missingId.IsEmpty)
                    {
                        missingMap.TryGetValue(missingId, out int existingMissing);
                        missingMap[missingId] = existingMissing + remaining;
                    }
                }
            }

            int totalOut = cycles * recipe.OutputAmount;
            if (steps.Count > 0 && steps[steps.Count - 1].RecipeHash == recipe.RecipeHash)
            {
                var prev = steps[steps.Count - 1];
                steps[steps.Count - 1] = new XeCraftPlanStep(
                    recipe.RecipeHash,
                    recipe.TargetIdentifier,
                    prev.CraftCycles + cycles,
                    prev.TotalOutputAmount + totalOut,
                    recipe.SuitableFabricators);
            }
            else
            {
                steps.Add(new XeCraftPlanStep(
                    recipe.RecipeHash,
                    recipe.TargetIdentifier,
                    cycles,
                    totalOut,
                    recipe.SuitableFabricators));
            }
        }

        private static XeRecipeSpec? FindSubRecipe(
            XeRecipeIngredient ing,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>> recipesByTarget,
            HashSet<Identifier> visiting,
            IReadOnlySet<Identifier> supportedMachineTypes,
            Func<XeRecipeSpec, bool>? isRecipeUnlocked,
            IReadOnlyDictionary<Identifier, int> workingStock,
            IReadOnlyDictionary<Identifier, int>? workingUsableStock,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? workingConditionStock)
        {
            if (!ing.DefaultItem.IsEmpty)
            {
                var found = PickRecipeForTarget(ing.DefaultItem, recipesByTarget, visiting, supportedMachineTypes, isRecipeUnlocked, workingStock, workingUsableStock, workingConditionStock);
                if (found != null) { return found; }
            }

            for (int i = 0; i < ing.AcceptedIdentifiers.Count; i++)
            {
                var alt = ing.AcceptedIdentifiers[i];
                if (alt == ing.DefaultItem || alt.IsEmpty) { continue; }
                var found = PickRecipeForTarget(alt, recipesByTarget, visiting, supportedMachineTypes, isRecipeUnlocked, workingStock, workingUsableStock, workingConditionStock);
                if (found != null) { return found; }
            }

            return null;
        }

        private static XeRecipeSpec? PickRecipeForTarget(
            Identifier targetId,
            IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>> recipesByTarget,
            HashSet<Identifier> visiting,
            IReadOnlySet<Identifier> supportedMachineTypes,
            Func<XeRecipeSpec, bool>? isRecipeUnlocked,
            IReadOnlyDictionary<Identifier, int> workingStock,
            IReadOnlyDictionary<Identifier, int>? workingUsableStock,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? workingConditionStock)
        {
            if (visiting.Contains(targetId)) { return null; }
            if (!recipesByTarget.TryGetValue(targetId, out var candidates) || candidates == null)
            {
                return null;
            }

            XeRecipeSpec? firstNonRecycle = null;
            XeRecipeSpec? firstAnySupported = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                var r = candidates[i];
                if (r.HideForNonTraitors || r.RequiredMoney > 0) { continue; }
                if (!IsRecipeSupported(r, supportedMachineTypes)) { continue; }
                if (isRecipeUnlocked != null && !isRecipeUnlocked(r)) { continue; }

                firstAnySupported ??= r;
                if (!IsRecycleOrSelfReferencingRecipe(r))
                {
                    firstNonRecycle ??= r;
                }

                if (ComputeDirectCraftableCycles(r, workingStock, workingUsableStock, workingConditionStock) > 0)
                {
                    return r;
                }
            }

            return firstNonRecycle ?? firstAnySupported;
        }

        public static int AlignCraftQuantity(int requested, int outputAmount, int maxOutput = 9999)
        {
            int unit = Math.Max(1, outputAmount);
            int safeMax = Math.Max(unit, maxOutput - (maxOutput % unit));
            int clampedReq = Math.Clamp(requested, unit, safeMax);
            int cycles = (int)Math.Ceiling((double)clampedReq / unit);
            return Math.Clamp(cycles * unit, unit, safeMax);
        }

        public static bool IsRecycleOrSelfReferencingRecipe(XeRecipeSpec recipe)
        {
            for (int i = 0; i < recipe.Ingredients.Count; i++)
            {
                var ing = recipe.Ingredients[i];
                if (ing.MaxCondition < 0.9999f)
                {
                    return true;
                }
                if (ing.DefaultItem == recipe.TargetIdentifier)
                {
                    return true;
                }
                for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
                {
                    if (ing.AcceptedIdentifiers[a] == recipe.TargetIdentifier)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? CopyConditionStock(
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? source)
        {
            if (source == null) { return null; }
            var copy = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>(source.Count);
            foreach (var kvp in source)
            {
                if (kvp.Value > 0)
                {
                    copy[kvp.Key] = kvp.Value;
                }
            }
            return copy;
        }

        private static int SumAvailableForIngredient(
            XeRecipeIngredient ing,
            IReadOnlyDictionary<Identifier, int> availableStock,
            IReadOnlyDictionary<Identifier, int>? usableOnlyStock,
            IReadOnlyDictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? conditionStock)
        {
            int have = 0;
            bool hasNonDefaultCond = ing.HasConditionConstraint && !ing.IsDefaultFullCondition;
            bool useCond = hasNonDefaultCond
                ? conditionStock != null
                : (ing.HasConditionConstraint && conditionStock != null && conditionStock.Count > 0);
            bool useUsable = !useCond && ing.MinCondition > 0f && usableOnlyStock != null;

            int Lookup(Identifier id)
            {
                if (id.IsEmpty) { return 0; }
                if (useCond)
                {
                    return conditionStock!.TryGetValue((id, ing.MinCondPermille, ing.MaxCondPermille), out int c) ? Math.Max(0, c) : 0;
                }
                if (useUsable)
                {
                    return usableOnlyStock!.TryGetValue(id, out int u) ? Math.Max(0, u) : 0;
                }
                return availableStock.TryGetValue(id, out int t) ? Math.Max(0, t) : 0;
            }

            if (!ing.DefaultItem.IsEmpty)
            {
                have += Lookup(ing.DefaultItem);
            }
            for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
            {
                var alt = ing.AcceptedIdentifiers[a];
                if (alt.IsEmpty || alt == ing.DefaultItem) { continue; }
                have += Lookup(alt);
            }
            return have;
        }

        private static int ConsumeIngredientFromStock(
            XeRecipeIngredient ing,
            int needed,
            Dictionary<Identifier, int> workingStock,
            Dictionary<Identifier, int>? consumedStock,
            Dictionary<Identifier, int>? usableLimit,
            Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? conditionStock,
            Dictionary<(Identifier Id, int OutCondPermille), int>? craftedSurplusByCond = null)
        {
            int remaining = needed;
            bool hasNonDefaultCond = ing.HasConditionConstraint && !ing.IsDefaultFullCondition;
            bool useCond = hasNonDefaultCond
                ? conditionStock != null
                : (ing.HasConditionConstraint && conditionStock != null && conditionStock.Count > 0);
            Dictionary<Identifier, int>? usableCap = (!useCond && ing.MinCondition > 0f) ? usableLimit : null;

            if (!ing.DefaultItem.IsEmpty && remaining > 0)
            {
                remaining = useCond
                    ? TakeFromConditionStock(workingStock, conditionStock!, ing.DefaultItem, ing.MinCondPermille, ing.MaxCondPermille, remaining, consumedStock, usableLimit, craftedSurplusByCond)
                    : TakeFromStock(workingStock, ing.DefaultItem, remaining, consumedStock, usableCap, usableLimit, conditionStock, craftedSurplusByCond);
            }

            for (int a = 0; a < ing.AcceptedIdentifiers.Count && remaining > 0; a++)
            {
                var altId = ing.AcceptedIdentifiers[a];
                if (altId.IsEmpty || altId == ing.DefaultItem) { continue; }
                remaining = useCond
                    ? TakeFromConditionStock(workingStock, conditionStock!, altId, ing.MinCondPermille, ing.MaxCondPermille, remaining, consumedStock, usableLimit, craftedSurplusByCond)
                    : TakeFromStock(workingStock, altId, remaining, consumedStock, usableCap, usableLimit, conditionStock, craftedSurplusByCond);
            }

            return remaining;
        }

        private static int TakeFromConditionStock(
            Dictionary<Identifier, int> workingStock,
            Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> conditionStock,
            Identifier id,
            int minPermille,
            int maxPermille,
            int needed,
            Dictionary<Identifier, int>? consumedStock,
            Dictionary<Identifier, int>? syncUsableStock,
            Dictionary<(Identifier Id, int OutCondPermille), int>? craftedSurplusByCond = null)
        {
            if (needed <= 0 || id.IsEmpty) { return needed; }
            if (!workingStock.TryGetValue(id, out int totalAvail) || totalAvail <= 0)
            {
                return needed;
            }

            var condKey = (id, minPermille, maxPermille);
            if (conditionStock.TryGetValue(condKey, out int condAvail) && condAvail > 0)
            {
                int cap = Math.Min(totalAvail, condAvail);
                int taken = Math.Min(cap, needed);
                if (taken > 0)
                {
                    int left = totalAvail - taken;
                    if (left > 0)
                    {
                        workingStock[id] = left;
                    }
                    else
                    {
                        workingStock.Remove(id);
                    }

                    int nextCond = condAvail - taken;
                    if (nextCond > 0 && left > 0)
                    {
                        conditionStock[condKey] = Math.Min(nextCond, left);
                    }
                    else
                    {
                        conditionStock.Remove(condKey);
                    }

                    ClampConditionBucketsForId(conditionStock, id, left);

                    if (syncUsableStock != null && syncUsableStock.TryGetValue(id, out int curUsable))
                    {
                        int deductUsable = minPermille >= 200 ? taken : 0;
                        int nextUsable = Math.Min(left, curUsable - deductUsable);
                        if (nextUsable > 0)
                        {
                            syncUsableStock[id] = nextUsable;
                        }
                        else
                        {
                            syncUsableStock.Remove(id);
                        }
                    }

                    if (consumedStock != null)
                    {
                        consumedStock.TryGetValue(id, out int prev);
                        consumedStock[id] = prev + taken;
                    }

                    needed -= taken;
                    totalAvail = left;
                }
            }

            if (needed > 0 &&
                totalAvail > 0 &&
                craftedSurplusByCond != null &&
                craftedSurplusByCond.Count > 0)
            {
                List<(Identifier Id, int OutCondPermille)>? matchingSurplusKeys = null;
                foreach (var kvp in craftedSurplusByCond)
                {
                    if (kvp.Key.Id == id &&
                        kvp.Key.OutCondPermille >= minPermille &&
                        kvp.Key.OutCondPermille <= maxPermille &&
                        kvp.Value > 0)
                    {
                        matchingSurplusKeys ??= new List<(Identifier, int)>(2);
                        matchingSurplusKeys.Add(kvp.Key);
                    }
                }

                if (matchingSurplusKeys != null)
                {
                    for (int i = 0; i < matchingSurplusKeys.Count && needed > 0 && totalAvail > 0; i++)
                    {
                        var sk = matchingSurplusKeys[i];
                        if (!craftedSurplusByCond.TryGetValue(sk, out int sAvail) || sAvail <= 0) { continue; }
                        int take = Math.Min(needed, Math.Min(totalAvail, sAvail));
                        if (take <= 0) { continue; }

                        int sLeft = sAvail - take;
                        if (sLeft > 0) { craftedSurplusByCond[sk] = sLeft; }
                        else { craftedSurplusByCond.Remove(sk); }

                        int left = totalAvail - take;
                        if (left > 0) { workingStock[id] = left; }
                        else { workingStock.Remove(id); }

                        ClampConditionBucketsForId(conditionStock, id, left);

                        if (syncUsableStock != null && syncUsableStock.TryGetValue(id, out int curUsable))
                        {
                            int deductUsable = sk.OutCondPermille >= 200 ? take : 0;
                            int nextUsable = Math.Min(left, curUsable - deductUsable);
                            if (nextUsable > 0) { syncUsableStock[id] = nextUsable; }
                            else { syncUsableStock.Remove(id); }
                        }

                        if (consumedStock != null)
                        {
                            consumedStock.TryGetValue(id, out int prev);
                            consumedStock[id] = prev + take;
                        }

                        needed -= take;
                        totalAvail = left;
                    }
                }
            }

            return needed;
        }

        private static void ClampConditionBucketsForId(
            Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> conditionStock,
            Identifier id,
            int maxAllowed)
        {
            if (conditionStock.Count == 0) { return; }

            List<(Identifier Id, int MinCondPermille, int MaxCondPermille)>? toUpdate = null;
            foreach (var kvp in conditionStock)
            {
                if (kvp.Key.Id == id && kvp.Value > maxAllowed)
                {
                    toUpdate ??= new List<(Identifier, int, int)>(2);
                    toUpdate.Add(kvp.Key);
                }
            }

            if (toUpdate == null) { return; }
            for (int i = 0; i < toUpdate.Count; i++)
            {
                var k = toUpdate[i];
                if (maxAllowed > 0)
                {
                    conditionStock[k] = maxAllowed;
                }
                else
                {
                    conditionStock.Remove(k);
                }
            }
        }

        private static int TakeFromStock(
            Dictionary<Identifier, int> workingStock,
            Identifier id,
            int needed,
            Dictionary<Identifier, int>? consumedStock,
            Dictionary<Identifier, int>? usableLimitStock = null,
            Dictionary<Identifier, int>? syncUsableStock = null,
            Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>? syncCondStock = null,
            Dictionary<(Identifier Id, int OutCondPermille), int>? syncSurplusByCond = null)
        {
            if (needed <= 0 || id.IsEmpty) { return needed; }
            if (!workingStock.TryGetValue(id, out int available) || available <= 0)
            {
                return needed;
            }

            int cap = available;
            if (usableLimitStock != null)
            {
                if (!usableLimitStock.TryGetValue(id, out int usableAvail) || usableAvail <= 0)
                {
                    return needed;
                }
                cap = Math.Min(cap, usableAvail);
            }

            int taken = Math.Min(cap, needed);
            if (taken <= 0) { return needed; }

            int left = available - taken;
            if (left > 0)
            {
                workingStock[id] = left;
            }
            else
            {
                workingStock.Remove(id);
            }

            if (syncCondStock != null)
            {
                ClampConditionBucketsForId(syncCondStock, id, left);
            }

            if (syncSurplusByCond != null && syncSurplusByCond.Count > 0)
            {
                List<(Identifier Id, int OutCondPermille)>? toClamp = null;
                foreach (var kvp in syncSurplusByCond)
                {
                    if (kvp.Key.Id == id && kvp.Value > left)
                    {
                        toClamp ??= new List<(Identifier, int)>(2);
                        toClamp.Add(kvp.Key);
                    }
                }
                if (toClamp != null)
                {
                    for (int i = 0; i < toClamp.Count; i++)
                    {
                        var sk = toClamp[i];
                        if (left > 0) { syncSurplusByCond[sk] = left; }
                        else { syncSurplusByCond.Remove(sk); }
                    }
                }
            }

            if (syncUsableStock != null && syncUsableStock.TryGetValue(id, out int curUsable))
            {
                int nextUsable = Math.Min(left, curUsable - (usableLimitStock != null ? taken : 0));
                if (nextUsable > 0)
                {
                    syncUsableStock[id] = nextUsable;
                }
                else
                {
                    syncUsableStock.Remove(id);
                }
            }

            if (consumedStock != null)
            {
                consumedStock.TryGetValue(id, out int prev);
                consumedStock[id] = prev + taken;
            }

            return needed - taken;
        }
    }
}
