using System;
using System.Collections.Generic;
using Barotrauma;

namespace XenoEnergistics.Automation
{
    /// <summary>
    /// Builds and caches XE crafting specs and vanilla FabricationRecipe lookups from ItemPrefab.Prefabs.
    /// </summary>
    public static class XeRecipeCatalog
    {
        private static readonly object CatalogLock = new();
        private static bool _built;
        private static readonly List<XeRecipeSpec> _allSpecs = new();
        private static readonly Dictionary<uint, XeRecipeSpec> _specsByHash = new();
        private static readonly Dictionary<uint, FabricationRecipe> _vanillaByHash = new();
        private static readonly Dictionary<Identifier, IReadOnlyList<XeRecipeSpec>> _specsByTarget = new();
        private static readonly List<(Identifier Id, float MinCondition, float MaxCondition, int MinCondPermille, int MaxCondPermille)> _conditionalQueries = new();

        public static void Invalidate()
        {
            lock (CatalogLock)
            {
                _built = false;
            }
        }

        public static void WarmUp()
        {
            EnsureBuilt();
        }

        public static IReadOnlyList<(Identifier Id, float MinCondition, float MaxCondition, int MinCondPermille, int MaxCondPermille)> GetConditionalIngredientQueries()
        {
            EnsureBuilt();
            return _conditionalQueries;
        }

        public static IReadOnlyList<XeRecipeSpec> GetAllSpecs()
        {
            EnsureBuilt();
            return _allSpecs;
        }

        public static IReadOnlyDictionary<Identifier, IReadOnlyList<XeRecipeSpec>> GetSpecsByTarget()
        {
            EnsureBuilt();
            return _specsByTarget;
        }

        public static bool TryGetSpec(uint recipeHash, out XeRecipeSpec spec)
        {
            EnsureBuilt();
            return _specsByHash.TryGetValue(recipeHash, out spec!);
        }

        public static bool TryGetVanillaRecipe(uint recipeHash, out FabricationRecipe recipe)
        {
            EnsureBuilt();
            return _vanillaByHash.TryGetValue(recipeHash, out recipe!);
        }

        public static IReadOnlyList<XeRecipeSpec> GetSpecsForTarget(Identifier targetId)
        {
            EnsureBuilt();
            return _specsByTarget.TryGetValue(targetId, out var list) ? list : Array.Empty<XeRecipeSpec>();
        }

        private static void EnsureBuilt()
        {
            lock (CatalogLock)
            {
                if (_built && _allSpecs.Count > 0)
                {
                    return;
                }

                _built = true;
                _allSpecs.Clear();
                _specsByHash.Clear();
                _vanillaByHash.Clear();
                _specsByTarget.Clear();
                _conditionalQueries.Clear();

                if (ItemPrefab.Prefabs == null)
                {
                    _built = false;
                    return;
                }

            var grouped = new Dictionary<Identifier, List<XeRecipeSpec>>();
            var seenCondQueries = new HashSet<(Identifier Id, int MinCondPermille, int MaxCondPermille)>();

            foreach (var prefab in ItemPrefab.Prefabs)
            {
                if (prefab?.FabricationRecipes == null || prefab.FabricationRecipes.IsEmpty)
                {
                    continue;
                }

                foreach (var kvp in prefab.FabricationRecipes)
                {
                    var recipe = kvp.Value;
                    if (recipe == null || recipe.TargetItem == null) { continue; }
                    if (recipe.RequiredMoney > 0 || recipe.HideForNonTraitors) { continue; }
                    if (recipe.SuitableFabricatorIdentifiers.Length == 0 || recipe.RequiredItems.Length == 0) { continue; }

                    var fabList = new Identifier[recipe.SuitableFabricatorIdentifiers.Length];
                    for (int i = 0; i < recipe.SuitableFabricatorIdentifiers.Length; i++)
                    {
                        fabList[i] = recipe.SuitableFabricatorIdentifiers[i];
                    }

                    var ingredients = new List<XeRecipeIngredient>(recipe.RequiredItems.Length);
                    for (int i = 0; i < recipe.RequiredItems.Length; i++)
                    {
                        var req = recipe.RequiredItems[i];
                        var accepted = new List<Identifier>();
                        foreach (var p in req.ItemPrefabs)
                        {
                            if (p != null && !p.Identifier.IsEmpty)
                            {
                                accepted.Add(p.Identifier);
                            }
                        }

                        if (accepted.Count == 0 && !req.DefaultItem.IsEmpty)
                        {
                            accepted.Add(req.DefaultItem);
                        }

                        Identifier defId = !req.DefaultItem.IsEmpty
                            ? req.DefaultItem
                            : (req.FirstMatchingPrefab?.Identifier ?? (accepted.Count > 0 ? accepted[0] : Identifier.Empty));

                        var ing = new XeRecipeIngredient(
                            defId,
                            accepted,
                            req.Amount,
                            req.MinCondition,
                            req.MaxCondition,
                            req.UseCondition);
                        ingredients.Add(ing);

                        if (ing.HasConditionConstraint)
                        {
                            if (!ing.DefaultItem.IsEmpty &&
                                seenCondQueries.Add((ing.DefaultItem, ing.MinCondPermille, ing.MaxCondPermille)))
                            {
                                _conditionalQueries.Add((ing.DefaultItem, ing.MinCondition, ing.MaxCondition, ing.MinCondPermille, ing.MaxCondPermille));
                            }
                            for (int a = 0; a < accepted.Count; a++)
                            {
                                var alt = accepted[a];
                                if (!alt.IsEmpty && seenCondQueries.Add((alt, ing.MinCondPermille, ing.MaxCondPermille)))
                                {
                                    _conditionalQueries.Add((alt, ing.MinCondition, ing.MaxCondition, ing.MinCondPermille, ing.MaxCondPermille));
                                }
                            }
                        }
                    }

                    var spec = new XeRecipeSpec(
                        recipe.RecipeHash,
                        recipe.TargetItem.Identifier,
                        recipe.Amount,
                        recipe.RequiredTime,
                        recipe.Quality,
                        fabList,
                        ingredients,
                        recipe.RequiresRecipe,
                        recipe.HideForNonTraitors,
                        recipe.RequiredMoney,
                        recipe.DisplayName?.Value,
                        recipe.OutCondition);

                    _allSpecs.Add(spec);
                    _specsByHash[spec.RecipeHash] = spec;
                    _vanillaByHash[spec.RecipeHash] = recipe;

                    if (!grouped.TryGetValue(spec.TargetIdentifier, out var list))
                    {
                        list = new List<XeRecipeSpec>();
                        grouped[spec.TargetIdentifier] = list;
                    }
                    list.Add(spec);
                }
            }

            foreach (var kvp in grouped)
            {
                _specsByTarget[kvp.Key] = kvp.Value;
            }
            }
        }
    }
}
