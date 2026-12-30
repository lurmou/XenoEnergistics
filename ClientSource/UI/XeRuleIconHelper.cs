#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    internal enum XeUiIcon
    {
        SortCount,
        ViewGrid,
        ViewList,
        HudOverlay,
        DepositHeld,
        QuickDeposit,
        LocateTarget,
        RadarMap,
        AutoZone,
        UnlinkChain,
        PinCorner,
        // Row A (y=800, 16 icons) — AE2-inspired geometric silhouettes
        AccessReadWrite,
        AccessReadOnly,
        AccessWriteOnly,
        RoleStorage,
        RoleBufferIn,
        RolePickupOut,
        ModeCraft,
        ModeDeconstruct,
        ModeAutoRules,
        PowerXeOnly,
        PowerPeakShave,
        PowerFullBackup,
        ActionBack,
        ActionTrash,
        ActionEject,
        ActionQueue,
        // Row B (y=864, 16 icons)
        ActionFilter,
        ActionQuota,
        ActionMenu,
        ChevronDown,
        ChevronUp,
        TabStorage,
        TabDrives,
        TabPower,
        ActionPlusRule,
        ActionPause,
        ActionPlay,
        PriorityHigh,
        PriorityLow,
        RoleDriveFirst,
        RoleBalanced,
        ActionLink
    }

    /// <summary>
    /// Shared icon-first, tooltip-first helpers for cabinet and ME Drive filter rules,
    /// used by both XeNetworkManagerTab and XeCabinetQuickRuleOverlay.
    /// </summary>
    internal static class XeRuleIconHelper
    {
        public readonly struct CategoryIconDef
        {
            public readonly string Tag;
            public readonly string LangKey;
            public readonly string Fallback;
            public readonly string StyleName;
            public readonly string SamplePrefabId;

            public CategoryIconDef(string tag, string langKey, string fallback, string styleName, string samplePrefabId)
            {
                Tag = tag;
                LangKey = langKey;
                Fallback = fallback;
                StyleName = styleName;
                SamplePrefabId = samplePrefabId;
            }
        }

        public static readonly CategoryIconDef[] QuickCategories =
        {
            new("medical", "xe.cat.medical", "Medical", "", "antibleeding1"),
            new("ammobox", "xe.cat.ammobox", "Ammo", "", "smgmagazine"),
            new("fuel", "xe.cat.fuel", "Fuel", "", "fuelrod"),
            new("material", "xe.cat.material", "Material", "CategoryButton.Material", "steel"),
            new("diving", "xe.cat.diving", "Diving", "", "divingsuit"),
            new("weapon", "xe.cat.weapon", "Weapon", "", "revolver"),
            new("tool", "xe.cat.tool", "Tool", "", "wrench"),
            new("electrical", "xe.cat.electrical", "Electrical", "CategoryButton.Electrical", "fpgacircuit")
        };

        public static readonly Color AllowColor = XeUiPalette.StatusGreen;
        public static readonly Color DenyColor = XeUiPalette.StatusCoral;
        public static readonly Color QuotaColor = XeUiPalette.TextCyan;
        public static readonly Color KeepColor = XeUiPalette.StatusAmber;
        public static readonly Color NeutralDim = XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 170);

        public static readonly Color VanillaIconNormal = XeUiPalette.TextSage;
        public static readonly Color VanillaFramedIconNormal = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 255);
        public static readonly Color VanillaIconHover = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 255);
        public static readonly Color VanillaIconSelected = Color.White;
        public static readonly Color GoldActive = XeUiPalette.StatusAmber;
        public static readonly Color CyanActive = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 255);
        public static readonly Color DangerIconTint = XeUiPalette.StatusCoral;

        private static readonly HashSet<string> NoisyTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "smallitem", "mediumitem", "largeitem", "provocative", "donttakeitems",
            "allowcleanup", "item", "container", "noninteractable"
        };

        private static Sprite? cachedXeHeaderIcon;
        private static Texture2D? cachedXeHeaderTex;
        private static Texture2D? cachedUiIconTex;
        private static Sprite? cachedClockSprite;
        private static Texture2D? cachedClockTex;
        private static readonly Dictionary<XeUiIcon, Sprite> CachedUiIcons = new();

        public static bool IsTextureUsable(Texture2D? texture)
        {
            return texture != null && !texture.IsDisposed;
        }

        public static bool IsSpriteDrawable(Sprite? sprite)
        {
            if (sprite == null || sprite.size.X <= 0f || sprite.size.Y <= 0f)
            {
                return false;
            }
            if (sprite.Texture == null && sprite.LazyLoad)
            {
                try
                {
                    sprite.EnsureLazyLoaded();
                }
                catch
                {
                    return false;
                }
            }
            return sprite.Texture != null && !sprite.Texture.IsDisposed;
        }

        private static Sprite CreateSlicedSprite(Sprite sourceSprite, Rectangle src)
        {
            Texture2D tex = sourceSprite.Texture!;
            string fullPath = sourceSprite.FullPath ?? string.Empty;
            // Always pass sourceSprite.FullPath so Barotrauma's Sprite.textureRefCounts tracks this slice;
            // otherwise ~Sprite() finalizer skips refcounting and disposes the shared atlas/XeSprites Texture2D!
            var sprite = new Sprite(tex, src, newOffset: Vector2.Zero, newRotation: 0f, path: string.IsNullOrEmpty(fullPath) ? null : fullPath)
            {
                RelativeOrigin = new Vector2(0.5f, 0.5f)
            };
            if (string.IsNullOrEmpty(fullPath))
            {
                GC.SuppressFinalize(sprite);
            }
            return sprite;
        }

        public static void ResetCache()
        {
            if (cachedXeHeaderIcon != null && !IsSpriteDrawable(cachedXeHeaderIcon))
            {
                SafeRemoveCachedSprite(cachedXeHeaderIcon);
                cachedXeHeaderIcon = null;
                cachedXeHeaderTex = null;
            }
            if (cachedClockSprite != null && !IsSpriteDrawable(cachedClockSprite))
            {
                SafeRemoveCachedSprite(cachedClockSprite);
                cachedClockSprite = null;
                cachedClockTex = null;
            }
            if (cachedUiIconTex == null || cachedUiIconTex.IsDisposed)
            {
                foreach (var sprite in CachedUiIcons.Values)
                {
                    SafeRemoveCachedSprite(sprite);
                }
                cachedUiIconTex = null;
                CachedUiIcons.Clear();
            }
        }

        private static void SafeRemoveCachedSprite(Sprite? sprite)
        {
            if (sprite != null && !string.IsNullOrEmpty(sprite.FullPath))
            {
                sprite.Remove();
            }
        }

        public static void DisposeCachedSprites()
        {
            SafeRemoveCachedSprite(cachedXeHeaderIcon);
            cachedXeHeaderIcon = null;
            cachedXeHeaderTex = null;
            SafeRemoveCachedSprite(cachedClockSprite);
            cachedClockSprite = null;
            cachedClockTex = null;
            foreach (var sprite in CachedUiIcons.Values)
            {
                SafeRemoveCachedSprite(sprite);
            }
            CachedUiIcons.Clear();
            cachedUiIconTex = null;
        }

        public static Sprite? GetUiIconSprite(XeUiIcon icon)
        {
            Sprite? sourceSprite = null;
            if (ItemPrefab.Prefabs != null &&
                ItemPrefab.Prefabs.TryGet("xe_terminal".ToIdentifier(), out ItemPrefab? termPrefab) &&
                IsSpriteDrawable(termPrefab?.Sprite))
            {
                sourceSprite = termPrefab!.Sprite!;
            }
            if (sourceSprite?.Texture == null)
            {
                return GetMiscFallbackSprite();
            }

            Texture2D tex = sourceSprite.Texture;
            if (cachedUiIconTex != tex || cachedUiIconTex.IsDisposed)
            {
                cachedUiIconTex = tex;
                CachedUiIcons.Clear();
            }

            if (CachedUiIcons.TryGetValue(icon, out var existing) && IsSpriteDrawable(existing))
            {
                return existing;
            }

            int idx = (int)icon;
            Rectangle src = idx < 11
                ? new Rectangle(256 + idx * 64, 672, 64, 64)
                : new Rectangle(((idx - 11) % 16) * 64, 800 + ((idx - 11) / 16) * 64, 64, 64);
            var sprite = CreateSlicedSprite(sourceSprite, src);
            CachedUiIcons[icon] = sprite;
            return sprite;
        }

        public static Sprite? GetStarIconSprite()
        {
            return GUIStyle.GetComponentStyle("GUIStarIconBright")?.GetDefaultSprite();
        }

        public static Sprite? GetLockIconSprite(bool locked)
        {
            return GUIStyle.GetComponentStyle(locked ? "LockIcon" : "UnlockIcon")?.GetDefaultSprite();
        }

        public static Sprite? GetSortNameIconSprite()
        {
            return GUIStyle.GetComponentStyle("SortItemsButton")?.GetDefaultSprite();
        }

        public static Sprite? GetRecentlyUsedIconSprite()
        {
            // Slice the pure standalone clock (629,397,64,64) from vanilla InventoryUIAtlas
            // (shared with CategoryButton.All) to avoid RecentlyUsedButton's baked dropdown strip.
            var atlasSprite = GUIStyle.GetComponentStyle("CategoryButton.All")?.GetDefaultSprite();
            if (IsSpriteDrawable(atlasSprite) &&
                atlasSprite!.Texture is { IsDisposed: false } tex &&
                tex.Width >= 693 && tex.Height >= 461)
            {
                if (cachedClockSprite == null || cachedClockTex != tex || !IsSpriteDrawable(cachedClockSprite))
                {
                    cachedClockTex = tex;
                    cachedClockSprite = CreateSlicedSprite(atlasSprite, new Rectangle(629, 397, 64, 64));
                }
                return cachedClockSprite;
            }
            return GUIStyle.GetComponentStyle("RecentlyUsedButton")?.GetDefaultSprite();
        }

        public static Sprite? GetSettingsGearSprite()
        {
            return GUIStyle.GetComponentStyle("GUIButtonSettings")?.GetDefaultSprite();
        }

        public static Sprite? GetCategoryStyleSprite(string catName)
        {
            if (string.IsNullOrWhiteSpace(catName)) { return null; }
            return GUIStyle.GetComponentStyle("CategoryButton." + catName.Trim())?.GetDefaultSprite();
        }

        public static Sprite? GetXeHeaderIconSprite()
        {
            if (IsSpriteDrawable(cachedXeHeaderIcon) && cachedXeHeaderTex != null && !cachedXeHeaderTex.IsDisposed)
            {
                return cachedXeHeaderIcon;
            }
            if (ItemPrefab.Prefabs != null &&
                ItemPrefab.Prefabs.TryGet("xe_terminal".ToIdentifier(), out ItemPrefab? termPrefab) &&
                IsSpriteDrawable(termPrefab?.Sprite) &&
                termPrefab!.Sprite!.Texture is { IsDisposed: false } tex)
            {
                if (cachedXeHeaderIcon == null || cachedXeHeaderTex != tex || !IsSpriteDrawable(cachedXeHeaderIcon))
                {
                    cachedXeHeaderTex = tex;
                    cachedXeHeaderIcon = CreateSlicedSprite(termPrefab.Sprite, new Rectangle(960, 0, 64, 64));
                }
                return cachedXeHeaderIcon;
            }
            return GetBalanceIconSprite();
        }

        public static Sprite? GetEditPencilSprite()
        {
            return GUIStyle.GetComponentStyle("WorkshopMenu.EditButton")?.GetDefaultSprite();
        }

        public static Sprite? GetBalanceIconSprite()
        {
            return GUIStyle.GetComponentStyle("MergeStacksButton")?.GetDefaultSprite();
        }

        public static Sprite? GetMiscFallbackSprite()
        {
            return GUIStyle.GetComponentStyle("CategoryButton.Misc")?.GetDefaultSprite()
                   ?? GUIStyle.GetComponentStyle("CategoryButton.Equipment")?.GetDefaultSprite();
        }

        public static Sprite? ResolveCategorySprite(CategoryIconDef def, out Color tint)
        {
            tint = Color.White;
            if (!string.IsNullOrEmpty(def.StyleName))
            {
                var s = GUIStyle.GetComponentStyle(def.StyleName)?.GetDefaultSprite();
                if (s != null) { return s; }
            }
            if (!string.IsNullOrEmpty(def.SamplePrefabId) &&
                ItemPrefab.Prefabs.TryGet(def.SamplePrefabId.ToIdentifier(), out var pf) && pf != null)
            {
                if (IsSpriteDrawable(pf.InventoryIcon))
                {
                    tint = pf.InventoryIconColor;
                    return pf.InventoryIcon;
                }
                if (IsSpriteDrawable(pf.Sprite))
                {
                    tint = pf.SpriteColor;
                    return pf.Sprite;
                }
            }
            return GetMiscFallbackSprite();
        }

        public static Sprite? ResolveTokenSprite(string token, out Color tint, out bool isExactPrefab)
        {
            tint = Color.White;
            isExactPrefab = false;
            if (string.IsNullOrWhiteSpace(token)) { return GetMiscFallbackSprite(); }

            string trimmed = token.Trim();
            if (ItemPrefab.Prefabs.TryGet(trimmed.ToIdentifier(), out var pf) && pf != null)
            {
                isExactPrefab = true;
                if (IsSpriteDrawable(pf.InventoryIcon))
                {
                    tint = pf.InventoryIconColor;
                    return pf.InventoryIcon;
                }
                if (IsSpriteDrawable(pf.Sprite))
                {
                    tint = pf.SpriteColor;
                    return pf.Sprite;
                }
            }

            for (int i = 0; i < QuickCategories.Length; i++)
            {
                if (string.Equals(QuickCategories[i].Tag, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return ResolveCategorySprite(QuickCategories[i], out tint);
                }
            }

            string? mappedTag = trimmed.ToLowerInvariant() switch
            {
                "deepdiving" => "diving",
                "oxygensource" or "refillableoxygensource" => "oxygentank",
                "weldingfuel" or "weldingtoolfuel" => "weldingfueltank",
                "reactorfuel" => "fuel",
                "poison" => "morbusine",
                "toxin" => "cyanide",
                "chem" => "ethanol",
                "ore" => "ironore",
                "plantitem" => "creepingorange",
                "seed" => "creepingorangevineseed",
                "geneticdevice" => "genesplicer",
                "prosthetic" => "prostheticbasicarm",
                "armor" => "bodyarmor",
                "helmet" => "ballistichelmet1",
                "defensiveitem" => "riotshield",
                "handlocker" => "handcuffs",
                "defensebotammo" => "defensebotammobox",
                "vanillafooditem" or "edibleplantitem" or "monsterfood" => "banana",
                "railgunammo" or "largeshellammo" => "railgunshell",
                "coilgunammo" => "coilgunammobox",
                "depthchargeammo" => "depthchargeshell",
                "chaingunammo" or "pulselaserammo" or "flakcannonammo" => "ammobox",
                _ => null
            };
            if (mappedTag != null)
            {
                return ResolveTokenSprite(mappedTag, out tint, out _);
            }

            var catStyle = GUIStyle.GetComponentStyle("CategoryButton." + trimmed);
            if (catStyle?.GetDefaultSprite() is { } catSprite)
            {
                return catSprite;
            }

            return GetMiscFallbackSprite();
        }

        public static string ResolveTokenDisplayName(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) { return string.Empty; }
            string trimmed = token.Trim();
            if (ItemPrefab.Prefabs.TryGet(trimmed.ToIdentifier(), out var pf) && pf?.Name?.Value is { Length: > 0 } nm)
            {
                return nm;
            }
            for (int i = 0; i < QuickCategories.Length; i++)
            {
                if (string.Equals(QuickCategories[i].Tag, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return TextManager.Get(QuickCategories[i].LangKey).Fallback(QuickCategories[i].Fallback).Value;
                }
            }
            string? tagLangKey = trimmed.ToLowerInvariant() switch
            {
                "poison" => "xe.tag.poison",
                "toxin" => "xe.tag.toxin",
                "chem" => "xe.tag.chem",
                "ore" => "xe.tag.ore",
                "plantitem" => "xe.tag.plantitem",
                "seed" => "xe.tag.seed",
                "geneticdevice" => "xe.tag.geneticdevice",
                "prosthetic" => "xe.tag.prosthetic",
                "armor" => "xe.tag.armor",
                "helmet" => "xe.tag.helmet",
                "defensiveitem" => "xe.tag.defensiveitem",
                "handlocker" => "xe.tag.handlocker",
                "defensebotammo" => "xe.tag.defensebotammo",
                "extinguisher" => "xe.tag.extinguisher",
                "railgunammo" or "largeshellammo" => "xe.tag.railgunammo",
                "coilgunammo" => "xe.tag.coilgunammo",
                "depthchargeammo" => "xe.tag.depthchargeammo",
                "vanillafooditem" or "edibleplantitem" or "monsterfood" => "xe.tag.food",
                _ => null
            };
            if (tagLangKey != null)
            {
                return TextManager.Get(tagLangKey).Fallback(trimmed).Value;
            }
            string? aliasCat = trimmed.ToLowerInvariant() switch
            {
                "deepdiving" => "diving",
                "reactorfuel" => "fuel",
                "oxygensource" or "refillableoxygensource" => "oxygentank",
                "weldingfuel" or "weldingtoolfuel" => "weldingfueltank",
                "ammo" or "magazine" => "ammobox",
                _ => null
            };
            if (aliasCat != null)
            {
                return ResolveTokenDisplayName(aliasCat);
            }
            var vanillaCat = TextManager.Get("mapentitycategory." + trimmed.ToLowerInvariant());
            if (vanillaCat.Loaded && !string.IsNullOrWhiteSpace(vanillaCat.Value))
            {
                return vanillaCat.Value;
            }
            return trimmed;
        }

        public static string FormatTokenListLocalized(string? rawCsv)
        {
            if (string.IsNullOrWhiteSpace(rawCsv)) { return string.Empty; }
            var tokens = XenoEnergistics.Storage.XeTagFilter.ParseTokens(rawCsv);
            if (tokens.Length == 0) { return string.Empty; }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>(tokens.Length);
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i];
                if (string.IsNullOrWhiteSpace(tok)) { continue; }
                string display = ResolveTokenDisplayName(tok);
                if (!string.IsNullOrWhiteSpace(display) && seen.Add(display))
                {
                    names.Add(display);
                }
            }
            return string.Join(", ", names);
        }

        public static List<string> CollectUsefulTags(ItemPrefab? prefab)
        {
            var result = new List<string>();
            if (prefab == null) { return result; }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var tag in prefab.Tags)
            {
                if (tag.IsEmpty) { continue; }
                string val = tag.Value.Trim();
                if (val.Length == 0 || NoisyTags.Contains(val)) { continue; }
                if (string.Equals(val, prefab.Identifier.Value, StringComparison.OrdinalIgnoreCase)) { continue; }
                if (seen.Add(val))
                {
                    result.Add(val);
                }
            }

            string catStr = prefab.Category.ToString();
            if (!string.IsNullOrWhiteSpace(catStr) && !string.Equals(catStr, "None", StringComparison.OrdinalIgnoreCase))
            {
                var parts = catStr.Split(',', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string c = parts[i].Trim();
                    if (c.Length > 0 && !string.Equals(c, "None", StringComparison.OrdinalIgnoreCase) && seen.Add(c))
                    {
                        result.Add(c);
                    }
                }
            }

            return result;
        }

        public static string GetShortChipLabel(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) { return "?"; }
            string name = ResolveTokenDisplayName(token);
            return name.Length > 4 ? name.Substring(0, 4) : name;
        }

        public static string FormatCategoryTooltip(CategoryIconDef def, int state)
        {
            string name = TextManager.Get(def.LangKey).Fallback(def.Fallback).Value;
            string stateLabel = state switch
            {
                1 => TextManager.Get("xe.ui.state.allow").Fallback("Allow").Value,
                2 => TextManager.Get("xe.ui.state.deny").Fallback("Deny").Value,
                _ => TextManager.Get("xe.ui.state.none").Fallback("Unset").Value
            };
            string hint = TextManager.Get("xe.ui.cat.cycle.tip").Fallback("Click: None -> Allow -> Deny -> None").Value;
            return $"{name}: {stateLabel}\n{hint}";
        }

        public static string FormatFilterChipTooltip(string token, bool isDeny, bool isExactPrefab)
        {
            string name = ResolveTokenDisplayName(token);
            string header = !isExactPrefab && !string.Equals(name, token, StringComparison.OrdinalIgnoreCase)
                ? $"{name} ({token})"
                : name;
            string ruleLabel = isDeny
                ? TextManager.Get("xe.ui.state.deny").Fallback("Deny").Value
                : TextManager.Get("xe.ui.state.allow").Fallback("Allow").Value;
            string matchKind = isExactPrefab
                ? TextManager.Get("xe.ui.match.exact").Fallback("Exact Item").Value
                : TextManager.Get("xe.ui.match.tag").Fallback("Tag / Category").Value;
            string hint = isExactPrefab
                ? TextManager.Get("xe.ui.chip.exact.tip").Fallback("LMB: Allow/Deny | Ctrl+Click: Switch to Tag | Shift+Click: Remove").Value
                : TextManager.Get("xe.ui.chip.tag.tip").Fallback("LMB: Allow/Deny | Shift+Click: Remove").Value;
            return $"{header}\n{ruleLabel}  {matchKind}\n{hint}";
        }

        public static string FormatCountChipTooltip(string token, int count, bool isQuota)
        {
            string name = ResolveTokenDisplayName(token);
            string modeLabel = isQuota
                ? TextManager.Get("xe.bus.stockquota").Fallback("Quota").Value
                : TextManager.Get("xe.bus.keeplist").Fallback("Keep").Value;
            string qtyText = count == int.MaxValue ? "∞" : $"x{count}";
            string hint = TextManager.Get("xe.ui.countchip.tip").Fallback("LMB: +1 | Ctrl+Click: -1 | Wheel: +/-1 | Shift+Click: Remove").Value;
            return $"{name}\n{modeLabel}: {qtyText}\n{hint}";
        }
    }
}
#endif
