#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Api;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Integrates XenoEnergistics into vanilla Fabricator UIs matching established XE conventions:
    /// - Right recipe details area, bottom "Input ────" header, and vanilla 1..99 batch slider stay 100% untouched vanilla
    /// - Top-right window title row hosts [XE] [↓] [⇓] [★] [⚙] icon-only strip:
    ///     [XE] status emblem
    ///     [↓]  pre-fill missing ingredients for the vanilla AmountToFabricate stepper (1..99)
    ///     [⇓]  return safe items in input slots back to XE
    ///     [★]  quick-favorite current recipe target (synced with XE Terminal PinnedFilterIds)
    ///     [⚙]  toggle side-docked Automation Popover (docked OUTSIDE fab.GuiFrame on GUI.Canvas,
    ///          identical to XeCabinetQuickRuleOverlay — never overlaps buttons or text)
    /// - Clicking vanilla "Create (N)" directly pulls missing ingredients from cabinets + ME disks & auto-starts
    /// - Zero-flicker per-frame recipe list XE highlight & crisp top-left ghost-slot stock pills
    /// - Structured RichString.Rich tooltips following XeUiPalette metric typography
    /// </summary>
    public static partial class XeFabricatorBridge
    {
        public sealed class InputBarRefs
        {
            public GUILayoutGroup Root = null!;
            public GUIImage XeIcon = null!;
            public GUIButton PullButton = null!;
            public GUIImage PullIcon = null!;
            public GUIButton ReturnInputButton = null!;
            public GUIImage ReturnInputIcon = null!;
            public GUIButton FavButton = null!;
            public GUIImage FavIcon = null!;
            public GUIButton AutoButton = null!;
            public GUIImage AutoIcon = null!;
            public GUITextBlock AutoBadge = null!;
        }

        public sealed class PopoverRefs
        {
            public GUIFrame Frame = null!;
            public GUIImage PopXeIcon = null!;
            public GUITextBlock PopStatusText = null!;
            public GUITextBlock PopStockText = null!;
            public GUITextBox QtyTextBox = null!;
            public GUIButton RuleSaveButton = null!;
            public GUIButton RuleDeleteButton = null!;
        }

        private sealed class OverlayState
        {
            public GUIFrame? BoundFrame;
            public GUITextBlock? BoundTitleBlock;
            public Vector4? SavedTitlePadding;
            public bool SavedTitleAutoScaleH;
            public int LastTitleWidth;
            public int LastTitleHeight;
            public GUIComponent? BoundInputHolder;
            public GUICustomComponent? InputBadgeOverlay;
            public InputBarRefs? Bar;
            public bool WasManagedVisible;
            public int EditTargetCount = 4;
            public uint LastRecipeHash;
            public double NextStockRefreshTime;
            public double NextAutoStateRequestTime;
            public double LastListEnhanceTime;
            public readonly Dictionary<Identifier, int> UsableStock = new();
            public readonly Dictionary<Identifier, int> TotalStock = new();
            public readonly HashSet<Identifier> SupportedMachines = new();
            public XeNetAutoRuleEntry[] AutoRules = Array.Empty<XeNetAutoRuleEntry>();
            public ushort CachedGridId;
            public bool CachedOnline;
            public GUIButton.OnClickedHandler? OriginalActivateClicked;
            public bool ActivateHookInstalled;
            public bool VanillaCanCraftSelected;
            public bool XeCanPullForBatch;
            public bool XeSubCraftableSelected;
            public bool AppliedActivateTooltip;
            public string LastTipSig = string.Empty;
        }

        private static readonly List<float> TmpCondsBuffer = new();

        private static readonly FieldInfo? SelectedItemField = AccessTools.Field(typeof(Fabricator), "selectedItem");
        private static readonly FieldInfo? FabricatedItemField = AccessTools.Field(typeof(Fabricator), "fabricatedItem");
        private static readonly FieldInfo? InputInventoryHolderField = AccessTools.Field(typeof(Fabricator), "inputInventoryHolder");
        private static readonly FieldInfo? ItemListField = AccessTools.Field(typeof(Fabricator), "itemList");
        private static readonly FieldInfo? AvailableOnlyTickBoxField = AccessTools.Field(typeof(Fabricator), "availableOnlyTickBox");
        private static readonly FieldInfo? ItemFilterBoxField = AccessTools.Field(typeof(Fabricator), "itemFilterBox");
        private static readonly FieldInfo? SelectedItemCategoryField = AccessTools.Field(typeof(Fabricator), "selectedItemCategory");

        private static readonly ConditionalWeakTable<Fabricator, OverlayState> States = new();
        private static readonly ConditionalWeakTable<GUIComponent, GUITextBlock> RowXeBadges = new();
        private static readonly HashSet<ushort> ActiveFabricatorIds = new();
        private static bool isSubscribed;

        // Side-docked GUI.Canvas popover (one active at a time, mirroring XeCabinetQuickRuleOverlay)
        private static Fabricator? activePopoverFab;
        private static PopoverRefs? activePopover;
        private static bool popoverJustOpened;
        private static ushort pendingFavTermId;
        private static bool pendingFavAdded;
        private static double pendingFavExpiresAt;

        public static bool IsPopoverOpen => activePopover != null && activePopoverFab != null;

        public static void Reset()
        {
            ClosePopover();
            pendingFavTermId = 0;
            pendingFavExpiresAt = 0;
            if (isSubscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
                XeCommandBus.OnAutomationStateReady -= OnAutomationStateReady;
                XeCommandBus.OnTerminalPresetSynced -= OnTerminalPresetSynced;
                isSubscribed = false;
            }
            ActiveFabricatorIds.Clear();
        }

        public static void ClosePopover()
        {
            if (activePopover != null)
            {
                activePopover.Frame.Visible = false;
                activePopover.Frame.Parent?.RemoveChild(activePopover.Frame);
                activePopover = null;
            }
            activePopoverFab = null;
            popoverJustOpened = false;
        }

        public static void OnSelectPostfix(Fabricator __instance, Character character)
        {
            if (character != Character.Controlled) { return; }
            if (__instance?.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateUi(__instance, forceRefreshStock: true);
        }

        public static void OnUpdateHudPostfix(Fabricator __instance, Character character, float deltaTime, Camera cam)
        {
            if (character != Character.Controlled) { return; }
            if (__instance?.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateUi(__instance, forceRefreshStock: false);
        }

        public static void HandleUpdate(float deltaTime, Character character)
        {
            if (!IsPopoverOpen || activePopover == null || activePopoverFab == null) { return; }

            if (!XeRuntime.IsActiveGameplayContext() ||
                character == null || character != Character.Controlled ||
                character.Removed || character.IsDead ||
                activePopoverFab.Item == null || activePopoverFab.Item.Removed ||
                character.SelectedItem != activePopoverFab.Item ||
                PlayerInput.KeyHit(Keys.Escape))
            {
                ClosePopover();
                return;
            }

            if (!States.TryGetValue(activePopoverFab, out var state) || state.Bar == null)
            {
                ClosePopover();
                return;
            }

            if (popoverJustOpened)
            {
                popoverJustOpened = false;
            }
            else if (PlayerInput.PrimaryMouseButtonClicked() &&
                     !activePopover.Frame.Rect.Contains(PlayerInput.MousePosition) &&
                     !state.Bar.AutoButton.Rect.Contains(PlayerInput.MousePosition))
            {
                ClosePopover();
                return;
            }

            PositionPopoverNearFabricator(activePopoverFab, state.Bar, activePopover.Frame);
            SyncPopoverVisuals(activePopoverFab, state, activePopover);
            activePopover.Frame.UpdateManually(deltaTime);
        }

        public static void HandleAddToGUIUpdateList(Character character)
        {
            if (!IsPopoverOpen || activePopover == null) { return; }
            activePopover.Frame.AddToGUIUpdateList(order: 10);
        }

        public static void HandleDraw(SpriteBatch spriteBatch)
        {
            // Popover Frame + children are drawn atomically by GUI.Draw via AddToGUIUpdateList(order: 10)
            // so the outer frame is never buried behind linked side-by-side item windows.
        }

        private static bool IsFabricatorManaged(Fabricator fab, out ushort gridId, out bool isOnline)
        {
            gridId = 0;
            isOnline = false;
            var item = fab?.Item;
            if (item == null || item.Removed || !XeLinkerComponent.IsVanillaFabricator(item))
            {
                return false;
            }
            return XeVanillaMachineUiHelper.TryResolveManagedMachineGrid(item, out gridId, out _, out isOnline);
        }

        private static ushort ResolveFavoriteTerminalId(Fabricator fab)
        {
            if (XeApi.ActiveTerminalId != 0 &&
                XenoEnergistics.Net.XeReadView.Current.TryGetTerminalPreset(XeApi.ActiveTerminalId, out _, out _))
            {
                return XeApi.ActiveTerminalId;
            }

            var fabSub = fab.Item?.Submarine;
            CharacterTeamType team = Character.Controlled?.TeamID ?? CharacterTeamType.None;
            var terminals = XeNodeRegistry.GetTerminals();
            ushort fallbackId = 0;
            for (int i = 0; i < terminals.Count; i++)
            {
                var tItem = terminals[i];
                if (tItem == null || tItem.Removed || !Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(tItem.Submarine, team))
                {
                    continue;
                }
                if (!ReferenceEquals(tItem.Submarine, fabSub) &&
                    !Network.SubmarineBoundaryGuard.AreSubmarinesConnected(tItem.Submarine, fabSub))
                {
                    continue;
                }
                if (!XenoEnergistics.Net.XeReadView.Current.TryGetTerminalPreset(tItem.ID, out _, out _))
                {
                    continue;
                }
                if (tItem.GetComponent<XeControllerComponent>() != null)
                {
                    return tItem.ID;
                }
                if (fallbackId == 0) { fallbackId = tItem.ID; }
            }
            return fallbackId;
        }

        private static bool IsTargetFavorited(ushort termId, Identifier targetId)
        {
            if (termId == 0 || targetId.IsEmpty) { return false; }
            if (!XenoEnergistics.Net.XeReadView.Current.TryGetTerminalPreset(termId, out _, out string raw))
            {
                return false;
            }
            return XeTerminalComponent.ParsePinnedFilterIds(raw).Contains(targetId);
        }

        private static void ToggleFavorite(Fabricator fab, OverlayState state)
        {
            if (SelectedItemField?.GetValue(fab) is not FabricationRecipe recipe || recipe.TargetItem == null) { return; }
            ushort termId = ResolveFavoriteTerminalId(fab);
            if (termId == 0) { return; }
            if (!XenoEnergistics.Net.XeReadView.Current.TryGetTerminalPreset(termId, out string defaultFilter, out string currentPinned))
            {
                return;
            }

            Identifier targetId = recipe.TargetItem.Identifier;
            string updated = XeTerminalComponent.TogglePinnedFilterId(currentPinned, targetId, out bool added);
            pendingFavTermId = termId;
            pendingFavAdded = added;
            pendingFavExpiresAt = Timing.TotalTime + 3.0;
            XeCommandBus.RequestUpdateTerminalPreset(termId, defaultFilter, updated, Character.Controlled, sourceEntityId: fab.Item.ID);
            if (TerminalViewModel.TryGetSession(termId, out var vm))
            {
                vm.InvalidateTerminalFavoritesCache();
            }
            state.LastTipSig = string.Empty;
            SyncBarVisuals(fab, state);
        }

        private static void EnsureSubscribed()
        {
            if (isSubscribed) { return; }
            XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
            XeCommandBus.OnCommandFeedback += OnCommandFeedback;
            XeCommandBus.OnAutomationStateReady -= OnAutomationStateReady;
            XeCommandBus.OnAutomationStateReady += OnAutomationStateReady;
            XeCommandBus.OnTerminalPresetSynced -= OnTerminalPresetSynced;
            XeCommandBus.OnTerminalPresetSynced += OnTerminalPresetSynced;
            isSubscribed = true;
        }

        private static void OnTerminalPresetSynced(ushort terminalId, string defaultOpenFilter, string pinnedFilterIds)
        {
            if (pendingFavTermId == 0 || terminalId != pendingFavTermId || Timing.TotalTime > pendingFavExpiresAt)
            {
                return;
            }
            bool added = pendingFavAdded;
            pendingFavTermId = 0;
            pendingFavExpiresAt = 0;
            if (TerminalViewModel.TryGetSession(terminalId, out var vm))
            {
                vm.InvalidateTerminalFavoritesCache();
            }
            string msg = TextManager.Get(added ? "xe.msg.whitelistadded" : "xe.msg.whitelistremoved")
                .Fallback(added ? "Added to favorites" : "Removed from favorites").Value;
            XeToastOverlay.Show(msg, XeToastTone.Ok);
        }

        private static void EnsureOrUpdateUi(Fabricator fab, bool forceRefreshStock)
        {
            var guiFrame = fab.GuiFrame;
            if (guiFrame == null) { return; }

            bool managed = IsFabricatorManaged(fab, out ushort gridId, out bool isOnline);
            var state = States.GetOrCreateValue(fab);

            // Capture vanilla CanBeFabricated truth BEFORE we touch activateButton.Enabled
            state.VanillaCanCraftSelected = fab.ActivateButton?.Enabled ?? false;
            state.CachedGridId = gridId;
            state.CachedOnline = isOnline;

            var inputHolder = InputInventoryHolderField?.GetValue(fab) as GUIComponent;
            var titleBlock = XeVanillaMachineUiHelper.FindWindowTitleBlock(guiFrame);
            bool anchoredToTitle = titleBlock != null;
            int hostH = titleBlock != null ? titleBlock.Rect.Height : 0;
            const int rightInsetPx = 0;

            if (!managed)
            {
                if (state.Bar != null)
                {
                    state.Bar.Root.Visible = false;
                    state.Bar.Root.IgnoreLayoutGroups = true;
                }
                if (state.WasManagedVisible)
                {
                    state.WasManagedVisible = false;
                    XeVanillaMachineUiHelper.RestoreTitleRowPadding(state.BoundTitleBlock, state.SavedTitlePadding, state.SavedTitleAutoScaleH);
                    state.SavedTitlePadding = null;
                }
                if (state.InputBadgeOverlay != null)
                {
                    state.InputBadgeOverlay.Visible = false;
                }
                if (ReferenceEquals(activePopoverFab, fab))
                {
                    ClosePopover();
                }
                return;
            }

            EnsureSubscribed();
            ActiveFabricatorIds.Add(fab.Item.ID);

            bool needsRebuildForMetrics = state.Bar != null &&
                anchoredToTitle &&
                state.LastTitleHeight == 0 &&
                hostH > 0;

            if (state.Bar == null ||
                needsRebuildForMetrics ||
                !ReferenceEquals(state.BoundFrame, guiFrame) ||
                !ReferenceEquals(state.BoundTitleBlock, titleBlock) ||
                state.Bar.Root.Parent == null)
            {
                if (state.Bar != null)
                {
                    state.Bar.Root.Parent?.RemoveChild(state.Bar.Root);
                    state.Bar = null;
                }
                if (state.BoundTitleBlock != null && !ReferenceEquals(state.BoundTitleBlock, titleBlock))
                {
                    XeVanillaMachineUiHelper.RestoreTitleRowPadding(state.BoundTitleBlock, state.SavedTitlePadding, state.SavedTitleAutoScaleH);
                    state.SavedTitlePadding = null;
                }

                state.BoundFrame = guiFrame;
                state.BoundTitleBlock = titleBlock;
                state.SavedTitlePadding = null;
                var hostParent = titleBlock != null ? titleBlock.RectTransform : guiFrame.RectTransform;

                var bar = BuildInputBar(
                    hostParent,
                    onPull: () => RequestPull(fab, Math.Clamp(fab.AmountToFabricate, 1, 99)),
                    onReturnInput: () => XeCommandBus.RequestFabReturnInput(fab.Item.ID, Character.Controlled),
                    onToggleFav: () => ToggleFavorite(fab, state),
                    onToggleAutoPopover: () => ToggleAutoRulePopover(fab, state),
                    hostHeightPx: hostH,
                    rightInsetPx: rightInsetPx,
                    anchoredToTitleRow: anchoredToTitle);
                state.Bar = bar;
                state.LastTitleWidth = titleBlock?.Rect.Width ?? 0;
                state.LastTitleHeight = hostH;
                state.WasManagedVisible = true;
                state.ActivateHookInstalled = false;
                XeVanillaMachineUiHelper.ApplyTitleRowPadding(
                    titleBlock,
                    bar.Root.RectTransform.NonScaledSize.X,
                    rightInsetPx,
                    ref state.SavedTitlePadding,
                    ref state.SavedTitleAutoScaleH);
            }
            else if (!state.WasManagedVisible)
            {
                state.Bar.Root.Visible = true;
                state.Bar.Root.IgnoreLayoutGroups = true;
                state.WasManagedVisible = true;
                state.LastTitleWidth = titleBlock?.Rect.Width ?? 0;
                state.LastTitleHeight = hostH;
                XeVanillaMachineUiHelper.ApplyTitleRowPadding(
                    titleBlock,
                    state.Bar.Root.RectTransform.NonScaledSize.X,
                    rightInsetPx,
                    ref state.SavedTitlePadding,
                    ref state.SavedTitleAutoScaleH);
            }
            else if (titleBlock != null && titleBlock.Rect.Width > 0 && titleBlock.Rect.Width != state.LastTitleWidth)
            {
                state.LastTitleWidth = titleBlock.Rect.Width;
                state.LastTitleHeight = hostH;
                XeVanillaMachineUiHelper.ApplyTitleRowPadding(
                    titleBlock,
                    state.Bar.Root.RectTransform.NonScaledSize.X,
                    rightInsetPx,
                    ref state.SavedTitlePadding,
                    ref state.SavedTitleAutoScaleH);
            }

            // Wrap vanilla activateButton.OnClicked once per GuiFrame so clicking vanilla "Create (N)"
            // pulls missing ingredients from XE (cabinets + ME disks) up to AmountToFabricate & auto-starts.
            if (fab.ActivateButton != null && !state.ActivateHookInstalled)
            {
                state.ActivateHookInstalled = true;
                state.OriginalActivateClicked = fab.ActivateButton.OnClicked;
                fab.ActivateButton.OnClicked = (btn, obj) =>
                {
                    if (state.CachedOnline &&
                        !fab.IsActive &&
                        SelectedItemField?.GetValue(fab) is FabricationRecipe sel &&
                        sel.RecipeHash != 0 &&
                        sel.TargetItem != null)
                    {
                        int desiredCycles = Math.Clamp(fab.AmountToFabricate, 1, 99);
                        if (state.XeCanPullForBatch)
                        {
                            if (fab.OutputContainer?.Inventory != null &&
                                !fab.OutputContainer.Inventory.CanProbablyBePut(sel.TargetItem, sel.OutCondition * sel.TargetItem.Health))
                            {
                                return state.OriginalActivateClicked?.Invoke(btn, obj) ?? false;
                            }
                            XeCommandBus.RequestFabricatorPull(
                                fab.Item.ID,
                                sel.RecipeHash,
                                desiredCycles,
                                Character.Controlled,
                                autoStart: true);
                            return true;
                        }
                        if (!state.VanillaCanCraftSelected && state.XeSubCraftableSelected)
                        {
                            RequestCraft(fab, desiredCycles);
                            return true;
                        }
                    }
                    return state.OriginalActivateClicked?.Invoke(btn, obj) ?? false;
                };
            }

            // Attach ghost-slot XE stock badge overlay on inputHolder.Parent (strictly above
            // vanilla inputInventoryHolder + DrawInputOverLay so we never fight SetAsLastChild).
            var badgeHost = inputHolder?.Parent ?? inputHolder;
            if (badgeHost != null && (state.InputBadgeOverlay == null || !ReferenceEquals(state.BoundInputHolder, badgeHost)))
            {
                if (state.InputBadgeOverlay != null)
                {
                    state.InputBadgeOverlay.Parent?.RemoveChild(state.InputBadgeOverlay);
                    state.InputBadgeOverlay = null;
                }
                state.BoundInputHolder = badgeHost;
                var overlay = new GUICustomComponent(
                    new RectTransform(Vector2.One, badgeHost.RectTransform),
                    (sb, _) => DrawInputStockBadges(sb, fab, state))
                {
                    CanBeFocused = false,
                    IgnoreLayoutGroups = true
                };
                state.InputBadgeOverlay = overlay;
            }

            if (state.Bar != null)
            {
                state.Bar.Root.Visible = true;
                state.Bar.Root.RectTransform.SetAsLastChild();
            }
            if (state.InputBadgeOverlay != null)
            {
                state.InputBadgeOverlay.Visible = true;
                state.InputBadgeOverlay.RectTransform.SetAsLastChild();
            }

            double now = Timing.TotalTime;
            if (forceRefreshStock || now >= state.NextStockRefreshTime)
            {
                state.NextStockRefreshTime = now + 0.45;
                RefreshStockSnapshot(fab, state);
            }
            if (forceRefreshStock || now >= state.NextAutoStateRequestTime)
            {
                state.NextAutoStateRequestTime = now + 3.0;
                XeCommandBus.RequestAutomationState(fab.Item.ID, forceFull: false);
            }

            var currentRecipe = SelectedItemField?.GetValue(fab) as FabricationRecipe;
            uint recipeHash = currentRecipe?.RecipeHash ?? 0;
            if (recipeHash != state.LastRecipeHash)
            {
                state.LastRecipeHash = recipeHash;
                state.LastTipSig = string.Empty;
                if (ReferenceEquals(activePopoverFab, fab))
                {
                    ClosePopover();
                }
            }

            SyncBarVisuals(fab, state);

            // Apply XE styling to visible viewport rows EVERY frame right after vanilla UpdateHUD
            // so vanilla's per-frame 0.5x alpha dim never fights our teal highlight (zero flicker).
            ApplyVisibleRowXeStyling(fab, state);

            if (forceRefreshStock || now >= state.LastListEnhanceTime)
            {
                state.LastListEnhanceTime = now + 0.30;
                RefreshAvailableOnlyVisibility(fab, state);
            }
        }

        private static void RequestPull(Fabricator fab, int cycles)
        {
            if (fab.Item == null || fab.Item.Removed) { return; }
            if (SelectedItemField?.GetValue(fab) is not FabricationRecipe recipe || recipe.RecipeHash == 0)
            {
                XeToastOverlay.Show(TextManager.Get("xe.msg.fabmissing").Fallback("Missing ingredients in XE").Value, XeToastTone.Error);
                return;
            }
            XeCommandBus.RequestFabricatorPull(fab.Item.ID, recipe.RecipeHash, Math.Clamp(cycles, 1, 99), Character.Controlled);
        }

        private static void RequestCraft(Fabricator fab, int cycles)
        {
            if (fab.Item == null || fab.Item.Removed) { return; }
            if (SelectedItemField?.GetValue(fab) is not FabricationRecipe recipe || recipe.RecipeHash == 0 || recipe.TargetItem == null)
            {
                return;
            }
            XeCommandBus.RequestCraftOrder(
                fab.Item.ID,
                recipe.RecipeHash,
                recipe.TargetItem.Identifier,
                Math.Clamp(cycles, 1, 99),
                autoCraftSubItems: true,
                Character.Controlled);
        }

        private static void SaveAutoRule(Fabricator fab, OverlayState state)
        {
            if (SelectedItemField?.GetValue(fab) is not FabricationRecipe recipe || recipe.TargetItem == null) { return; }
            var existing = FindMaintainStockRule(state, recipe.TargetItem.Identifier);
            XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
            {
                TerminalId = fab.Item.ID,
                Action = XeAutoRuleAction.Upsert,
                RuleId = existing?.RuleId ?? 0,
                Kind = XeAutoRuleKind.MaintainStock,
                TargetIdentifier = recipe.TargetItem.Identifier,
                RecipeHash = recipe.RecipeHash,
                TargetCount = Math.Clamp(state.EditTargetCount, 1, 9999),
                TriggerBelow = Math.Clamp(state.EditTargetCount, 1, 9999),
                Enabled = true
            }, Character.Controlled);
            ClosePopover();
            SyncBarVisuals(fab, state);
        }

        private static void DeleteAutoRule(Fabricator fab, OverlayState state)
        {
            if (SelectedItemField?.GetValue(fab) is not FabricationRecipe recipe || recipe.TargetItem == null) { return; }
            var existing = FindMaintainStockRule(state, recipe.TargetItem.Identifier);
            if (!existing.HasValue) { return; }
            XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
            {
                TerminalId = fab.Item.ID,
                Action = XeAutoRuleAction.Remove,
                RuleId = existing.Value.RuleId,
                Kind = XeAutoRuleKind.MaintainStock,
                TargetIdentifier = recipe.TargetItem.Identifier,
                RecipeHash = recipe.RecipeHash
            }, Character.Controlled);
            ClosePopover();
            SyncBarVisuals(fab, state);
        }

        private static void OnCommandFeedback(ushort entityId, XeCommandResult result)
        {
            if (entityId == 0 || !ActiveFabricatorIds.Contains(entityId)) { return; }
            if (result.Success && string.IsNullOrEmpty(result.MessageKey)) { return; }
            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed || item.GetComponent<Fabricator>() == null) { return; }
            string msg = TerminalViewModel.FormatFeedback(result);
            if (!string.IsNullOrEmpty(msg))
            {
                XeToastOverlay.Show(msg, result.Success ? XeToastTone.Ok : XeToastTone.Error);
            }
        }

        private static void OnAutomationStateReady(XeNetAutomationStateSync sync)
        {
            if (sync.TerminalId == 0 || !ActiveFabricatorIds.Contains(sync.TerminalId)) { return; }
            if (Entity.FindEntityByID(sync.TerminalId) is not Item item || item.Removed) { return; }
            if (item.GetComponent<Fabricator>() is not { } fab) { return; }
            if (!States.TryGetValue(fab, out var state)) { return; }
            state.AutoRules = sync.AutoRules ?? Array.Empty<XeNetAutoRuleEntry>();
            SyncBarVisuals(fab, state);
            if (ReferenceEquals(activePopoverFab, fab) && activePopover != null)
            {
                SyncPopoverVisuals(fab, state, activePopover);
            }
        }
    }
}
#endif
