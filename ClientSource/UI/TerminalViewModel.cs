#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.UI
{
    public enum TerminalStatusFilter
    {
        All = 0,
        UsableOnly = 1,
        DegradedOnly = 2
    }

    public enum TerminalContentFilter
    {
        StoredAndCraftable = 0,
        StoredOnly = 1,
        CraftableOnly = 2
    }

    public enum TerminalSortMode
    {
        CountDesc = 0,
        NameAsc = 1
    }

    public enum TerminalViewMode
    {
        Grid = 0,
        List = 1
    }

    public enum TerminalTab
    {
        Storage = 0,
        Crafting = 1,
        Network = 2,
        PowerCore = 3
    }

    public readonly struct XeTerminalGridItem
    {
        public XeAggregatedEntry Entry { get; }
        public bool IsCraftable { get; }
        public bool IsPinned { get; }
        public bool IsInProgress { get; }

        public XeTerminalGridItem(XeAggregatedEntry entry, bool isCraftable, bool isPinned, bool isInProgress)
        {
            Entry = entry;
            IsCraftable = isCraftable;
            IsPinned = isPinned;
            IsInProgress = isInProgress;
        }
    }

    /// <summary>
    /// Client-side state and filter/sort view model for the XE Terminal UI.
    /// Updated from local services in singleplayer/server authority, or from ClientMessenger in multiplayer.
    /// </summary>
    public sealed class TerminalViewModel
    {
        private static readonly TerminalViewModel FallbackInstance = new TerminalViewModel();
        private static readonly Dictionary<ushort, TerminalViewModel> Sessions = new Dictionary<ushort, TerminalViewModel>();

        public static ushort CurrentActiveTerminalId { get; private set; }
        public static TerminalViewModel Active =>
            CurrentActiveTerminalId != 0 && Sessions.TryGetValue(CurrentActiveTerminalId, out var session)
                ? session
                : FallbackInstance;
        public static TerminalViewModel Instance => Active;

        public static TerminalViewModel GetOrCreate(ushort terminalId)
        {
            if (terminalId == 0) { return FallbackInstance; }
            if (!Sessions.TryGetValue(terminalId, out var vm))
            {
                vm = new TerminalViewModel();
                vm.InitializeSession(terminalId);
                Sessions[terminalId] = vm;
            }
            return vm;
        }

        public static bool TryGetSession(ushort terminalId, out TerminalViewModel vm)
        {
            return Sessions.TryGetValue(terminalId, out vm!);
        }

        public static void SetFeedbackForTerminal(ushort entityId, XeCommandResult result)
        {
            if (entityId != 0 && Sessions.TryGetValue(entityId, out var session))
            {
                session.SetFeedback(entityId, result);
                return;
            }
            Active.SetFeedback(entityId, result);
        }

        public static void Release(ushort terminalId)
        {
            if (terminalId == 0) { return; }
            if (Sessions.TryGetValue(terminalId, out var vm))
            {
                vm.ClearActiveTerminal(terminalId);
                Sessions.Remove(terminalId);
            }
            if (CurrentActiveTerminalId == terminalId)
            {
                CurrentActiveTerminalId = 0;
            }
        }

        public static void ResetAllSessions(bool clearSessionMap = true)
        {
            if (clearSessionMap)
            {
                foreach (var vm in Sessions.Values) { vm.ResetAll(); }
                Sessions.Clear();
            }
            else
            {
                foreach (var kv in Sessions)
                {
                    kv.Value.ResetAll();
                    kv.Value.ActiveTerminalId = kv.Key;
                }
            }
            CurrentActiveTerminalId = 0;
            FallbackInstance.ResetAll();
        }

        private readonly Dictionary<XeItemKey, XeAggregatedEntry> entries = new Dictionary<XeItemKey, XeAggregatedEntry>();
        private readonly Dictionary<Identifier, string> cachedDisplayNames = new Dictionary<Identifier, string>();
        private readonly HashSet<Identifier> activeCraftingTargets = new HashSet<Identifier>();
        private readonly HashSet<Identifier> recentPinnedTargets = new HashSet<Identifier>();
        private readonly HashSet<Identifier> supportedFabricatorIds = new HashSet<Identifier>();
        private readonly HashSet<Identifier> craftableTargets = new HashSet<Identifier>();
        private ushort _cachedFavoriteTerminalId;
        private string _cachedFavoriteRaw = string.Empty;
        private HashSet<Identifier> _cachedFavoriteIds = new HashSet<Identifier>();

        public ushort ActiveTerminalId { get; private set; }
        public XeNetGridHeader Header { get; private set; }
        public bool HasReceivedServerHeader { get; private set; }
        public int Version { get; private set; }
        public int HeaderVersion { get; private set; }
        public int AutomationHudVersion { get; private set; }
        public int ActiveJobCount { get; private set; }

        public string SearchQuery { get; set; } = string.Empty;
        public MapEntityCategory? CategoryFilter { get; set; }
        public bool WhitelistOnlyFilter { get; set; }
        public TerminalStatusFilter StatusFilter { get; set; } = TerminalStatusFilter.All;
        public TerminalContentFilter ContentFilter { get; set; } = TerminalContentFilter.StoredOnly;
        public TerminalSortMode SortMode { get; set; } = TerminalSortMode.CountDesc;
        public TerminalViewMode ViewMode { get; set; } = TerminalViewMode.Grid;
        public TerminalTab ActiveTab { get; set; } = TerminalTab.Storage;
        public bool IsLayoutFrozen { get; set; }

        public string FeedbackText { get; private set; } = string.Empty;
        public string FeedbackMessageKey { get; private set; } = string.Empty;
        public bool FeedbackIsError { get; private set; }
        public double FeedbackExpiresAt { get; private set; }
        public int FeedbackVersion { get; private set; }

        /// <summary>
        /// Associates this session instance with <paramref name="terminalId"/> without stealing
        /// <see cref="CurrentActiveTerminalId"/> from whichever terminal the player is actually viewing.
        /// </summary>
        private void InitializeSession(ushort terminalId)
        {
            if (terminalId == 0) { return; }
            Sessions[terminalId] = this;
            ActiveTerminalId = terminalId;
        }

        public void SetActiveTerminal(ushort terminalId)
        {
            if (terminalId != 0)
            {
                Sessions[terminalId] = this;
                CurrentActiveTerminalId = terminalId;
            }
            if (ActiveTerminalId != terminalId)
            {
                ActiveTerminalId = terminalId;
                entries.Clear();
                activeCraftingTargets.Clear();
                recentPinnedTargets.Clear();
                supportedFabricatorIds.Clear();
                craftableTargets.Clear();
                ActiveJobCount = 0;
                Header = default;
                HasReceivedServerHeader = false;
                InvalidateTerminalFavoritesCache();
                FeedbackText = string.Empty;
                FeedbackMessageKey = string.Empty;
                FeedbackExpiresAt = 0;
                ApplyTerminalOpenPreset(terminalId);
                Version++;
                HeaderVersion++;
                AutomationHudVersion++;
                FeedbackVersion++;
            }
        }

        public void ApplyTerminalOpenPreset(ushort terminalId)
        {
            if (Entity.FindEntityByID(terminalId) is not Item item ||
                item.Removed ||
                item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is not { } term)
            {
                return;
            }

            if (term.IsAccessPanel)
            {
                ActiveTab = TerminalTab.Storage;
            }

            string preset = Barotrauma.Items.Components.XeTerminalComponent.NormalizeDefaultOpenFilter(term.DefaultOpenFilter);
            if (string.IsNullOrEmpty(preset))
            {
                return;
            }

            if (string.Equals(preset, "all", StringComparison.OrdinalIgnoreCase))
            {
                CategoryFilter = null;
                WhitelistOnlyFilter = false;
            }
            else if (string.Equals(preset, "whitelist", StringComparison.OrdinalIgnoreCase))
            {
                CategoryFilter = null;
                WhitelistOnlyFilter = true;
            }
            else if (Enum.TryParse<MapEntityCategory>(preset, ignoreCase: true, out var cat))
            {
                CategoryFilter = cat;
                WhitelistOnlyFilter = false;
            }
        }

        public void InvalidateTerminalFavoritesCache()
        {
            _cachedFavoriteTerminalId = 0;
            _cachedFavoriteRaw = string.Empty;
            _cachedFavoriteIds.Clear();
        }

        public static void CollectAllSessionTotalsByIdentifier(Dictionary<Identifier, int> totals)
        {
            if (CurrentActiveTerminalId != 0)
            {
                Active.GetTotalCountsByIdentifier(totals);
                return;
            }
            foreach (var session in Sessions.Values)
            {
                if (session.entries.Count == 0) { continue; }
                session.GetTotalCountsByIdentifier(totals);
                if (totals.Count > 0) { return; }
            }
        }

        public static void ApplyGridStatusToMatchingSessions(XeNetGridHeader header)
        {
            if (header.GridId == 0) { return; }
            foreach (var session in Sessions.Values)
            {
                session.ApplyGridStatus(header);
            }
        }

        public HashSet<Identifier> GetActiveTerminalPinnedIds()
        {
            if (ActiveTerminalId != 0 &&
                XenoEnergistics.Net.XeReadView.Current.TryGetTerminalPreset(ActiveTerminalId, out _, out string raw))
            {
                if (_cachedFavoriteTerminalId != ActiveTerminalId ||
                    !string.Equals(_cachedFavoriteRaw, raw, StringComparison.Ordinal))
                {
                    _cachedFavoriteTerminalId = ActiveTerminalId;
                    _cachedFavoriteRaw = raw;
                    _cachedFavoriteIds = Barotrauma.Items.Components.XeTerminalComponent.ParsePinnedFilterIds(raw);
                }
                return _cachedFavoriteIds;
            }
            if (_cachedFavoriteIds.Count > 0 || _cachedFavoriteTerminalId != 0)
            {
                InvalidateTerminalFavoritesCache();
            }
            return _cachedFavoriteIds;
        }

        public bool ToggleItemFavorite(ushort terminalId, Identifier itemId)
        {
            if (terminalId == 0 || itemId.IsEmpty) { return false; }
            if (!XenoEnergistics.Net.XeReadView.Current.TryGetTerminalPreset(terminalId, out string defaultFilter, out string currentPinned))
            {
                return false;
            }
            string updated = Barotrauma.Items.Components.XeTerminalComponent.TogglePinnedFilterId(currentPinned, itemId, out bool added);
            InvalidateTerminalFavoritesCache();
            XeCommandBus.RequestUpdateTerminalPreset(terminalId, defaultFilter, updated, Character.Controlled);
            string msgKey = added ? "xe.msg.whitelistadded" : "xe.msg.whitelistremoved";
            SetFeedback(terminalId, XeCommandResult.Ok(1, msgKey));
            Version++;
            return added;
        }

        public void ClearActiveTerminal(ushort terminalId)
        {
            if (ActiveTerminalId == terminalId)
            {
                if (CurrentActiveTerminalId == terminalId)
                {
                    CurrentActiveTerminalId = 0;
                }
                ActiveTerminalId = 0;
                entries.Clear();
                activeCraftingTargets.Clear();
                recentPinnedTargets.Clear();
                supportedFabricatorIds.Clear();
                craftableTargets.Clear();
                InvalidateTerminalFavoritesCache();
                ActiveJobCount = 0;
                Header = default;
                HasReceivedServerHeader = false;
                Version++;
                HeaderVersion++;
                AutomationHudVersion++;
            }
        }

        public void PinRecentlyOrdered(Identifier targetId)
        {
            if (!targetId.IsEmpty && recentPinnedTargets.Add(targetId))
            {
                Version++;
            }
        }

        public bool IsItemFavorited(Identifier targetId)
        {
            if (targetId.IsEmpty) { return false; }
            return GetActiveTerminalPinnedIds().Contains(targetId);
        }

        public void ApplyAutomationHud(XeNetAutomationStateSync state)
        {
            if (ActiveTerminalId != 0 && state.TerminalId != ActiveTerminalId)
            {
                return;
            }

            int nextJobsCount = state.Jobs?.Length ?? 0;
            bool hudChanged = ActiveJobCount != nextJobsCount;
            ActiveJobCount = nextJobsCount;

            var nextActiveTargets = new HashSet<Identifier>();
            if (state.Jobs != null)
            {
                for (int i = 0; i < state.Jobs.Length; i++)
                {
                    if (state.Jobs[i].Kind == XeJobKind.Craft && !state.Jobs[i].TargetIdentifier.IsEmpty)
                    {
                        nextActiveTargets.Add(state.Jobs[i].TargetIdentifier);
                    }
                }
            }

            bool activeTargetsChanged = !activeCraftingTargets.SetEquals(nextActiveTargets);
            if (activeTargetsChanged)
            {
                activeCraftingTargets.Clear();
                foreach (var id in nextActiveTargets)
                {
                    activeCraftingTargets.Add(id);
                }
                hudChanged = true;
            }

            var nextSupported = new HashSet<Identifier>();
            if (state.Machines != null)
            {
                for (int i = 0; i < state.Machines.Length; i++)
                {
                    var m = state.Machines[i];
                    if (m.Kind == XeMachineKind.VanillaDeconstructor || m.Kind == XeMachineKind.AutoDeconstructor || !m.HasPower) { continue; }
                    if (string.IsNullOrWhiteSpace(m.SupportedFabricators)) { continue; }
                    var parts = m.SupportedFabricators.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    for (int p = 0; p < parts.Length; p++)
                    {
                        nextSupported.Add(new Identifier(parts[p]));
                    }
                }
            }

            bool supportedChanged = !supportedFabricatorIds.SetEquals(nextSupported);
            if (supportedChanged)
            {
                supportedFabricatorIds.Clear();
                foreach (var id in nextSupported)
                {
                    supportedFabricatorIds.Add(id);
                }
                RebuildCraftableTargets();
                hudChanged = true;
            }

            if (hudChanged)
            {
                AutomationHudVersion++;
                Version++;
            }
        }

        private void RebuildCraftableTargets()
        {
            craftableTargets.Clear();
            if (supportedFabricatorIds.Count == 0) { return; }

            var specs = XeRecipeCatalog.GetAllSpecs();
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (spec.HideForNonTraitors || spec.RequiredMoney > 0 || spec.TargetIdentifier.IsEmpty) { continue; }
                if (!XeCraftingPlanner.IsRecipeSupported(spec, supportedFabricatorIds)) { continue; }
                if (!ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out var prefab) || prefab == null) { continue; }
                if (spec.RequiresRecipe && !VanillaFabricatorAdapter.AnyCrewHasRecipe(Character.Controlled, prefab)) { continue; }
                craftableTargets.Add(spec.TargetIdentifier);
            }
        }

        public void ApplySnapshot(XeNetTerminalSnapshot snapshot)
        {
            if (ActiveTerminalId != 0 && snapshot.TerminalId != ActiveTerminalId)
            {
                return;
            }

            ActiveTerminalId = snapshot.TerminalId;
            Header = snapshot.Header;
            HasReceivedServerHeader = true;
            entries.Clear();

            if (snapshot.Entries != null)
            {
                for (int i = 0; i < snapshot.Entries.Length; i++)
                {
                    var raw = snapshot.Entries[i];
                    if (raw.UsableCount + raw.DegradedCount <= 0)
                    {
                        continue;
                    }
                    var key = new XeItemKey(raw.Identifier, raw.Quality, raw.VariantKey);
                    entries[key] = new XeAggregatedEntry(
                        key,
                        raw.UsableCount,
                        raw.DegradedCount,
                        raw.MaxStackSize,
                        raw.VariantItemId,
                        raw.AmmoCount,
                        raw.AmmoCapacity,
                        raw.AmmoFillPct,
                        raw.PayloadSummary,
                        raw.IsAiLocked);
                }
            }

            Version++;
            HeaderVersion++;
        }

        public void ApplyDelta(XeNetTerminalDelta delta)
        {
            if (ActiveTerminalId != 0 && delta.TerminalId != ActiveTerminalId)
            {
                return;
            }

            Header = delta.Header;
            HasReceivedServerHeader = true;

            if (delta.Removed != null)
            {
                for (int i = 0; i < delta.Removed.Length; i++)
                {
                    entries.Remove(delta.Removed[i]);
                }
            }

            if (delta.Upserted != null)
            {
                for (int i = 0; i < delta.Upserted.Length; i++)
                {
                    var raw = delta.Upserted[i];
                    var key = new XeItemKey(raw.Identifier, raw.Quality, raw.VariantKey);
                    if (raw.UsableCount + raw.DegradedCount <= 0)
                    {
                        entries.Remove(key);
                    }
                    else
                    {
                        entries[key] = new XeAggregatedEntry(
                            key,
                            raw.UsableCount,
                            raw.DegradedCount,
                            raw.MaxStackSize,
                            raw.VariantItemId,
                            raw.AmmoCount,
                            raw.AmmoCapacity,
                            raw.AmmoFillPct,
                            raw.PayloadSummary,
                            raw.IsAiLocked);
                    }
                }
            }

            Version++;
            HeaderVersion++;
        }

        public void ApplyGridStatus(XeNetGridHeader header)
        {
            if (ActiveTerminalId == 0)
            {
                return;
            }

            if (Header.GridId != 0 && header.GridId == Header.GridId)
            {
                Header = header;
                HasReceivedServerHeader = true;
                HeaderVersion++;
            }
        }

        public void RefreshFromLocalAuthority(ushort terminalId)
        {
            if (!Authority.IsServerAuthority)
            {
                return;
            }
            HasReceivedServerHeader = true;

            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null || storage == null)
            {
                return;
            }

            bool isWireless = (Entity.FindEntityByID(terminalId) as Item)?.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless == true;
            var grid = net.ResolveGridForTerminal(terminalId, Character.Controlled);
            if (grid == null || !grid.IsOnline)
            {
                bool coldStart = !isWireless;
                var targetStatus = grid != null ? grid.Status : (isWireless ? XeNetworkStatus.OutOfRange : XeNetworkStatus.Offline);
                ushort gridId = grid?.GridId ?? 0;
                var coldEntries = coldStart
                    ? storage.GetEmergencyColdStartEntries(terminalId)
                    : Array.Empty<XeAggregatedEntry>();

                var coldHeader = new XeNetGridHeader
                {
                    GridId = gridId,
                    Status = targetStatus,
                    BandwidthUsed = grid?.BandwidthUsed ?? 0,
                    BandwidthMax = grid?.BandwidthMax ?? 0,
                    LinkedCabinetCount = grid?.LinkedCabinetCount ?? 0,
                    UsedSlots = 0,
                    TotalSlots = 0,
                    MountedCellCount = 0,
                    UsedBytes = 0,
                    TotalBytes = 0,
                    IsDebugMode = (grid?.IsDebugGrid ?? false) || XeDebugMode.Enabled,
                    IsWireless = isWireless,
                    IsEmergencyColdStart = coldStart
                };

                if (!HeadersEqual(Header, coldHeader))
                {
                    Header = coldHeader;
                    HeaderVersion++;
                }

                if (HasEntryDiff(coldEntries))
                {
                    entries.Clear();
                    for (int i = 0; i < coldEntries.Count; i++)
                    {
                        var e = coldEntries[i];
                        if (e.TotalCount > 0)
                        {
                            entries[e.Key] = new XeAggregatedEntry(
                                e.Key,
                                e.UsableCount,
                                e.DegradedCount,
                                e.MaxStackSize,
                                e.VariantItemId,
                                e.AmmoCount,
                                e.AmmoCapacity,
                                e.AmmoFillPct,
                                e.PayloadSummary,
                                e.IsAiLocked);
                        }
                    }
                    Version++;
                }
                return;
            }

            var capacity = storage.GetGridCapacity(grid.GridId);
            var newHeader = new XeNetGridHeader
            {
                GridId = grid.GridId,
                Status = grid.Status,
                BandwidthUsed = grid.BandwidthUsed,
                BandwidthMax = grid.BandwidthMax,
                LinkedCabinetCount = capacity.LinkedCabinetCount,
                UsedSlots = capacity.UsedSlots,
                TotalSlots = capacity.TotalSlots,
                MountedCellCount = capacity.MountedCellCount,
                UsedBytes = capacity.UsedBytes,
                TotalBytes = capacity.TotalBytes,
                IsDebugMode = grid.IsDebugGrid || XeDebugMode.Enabled,
                IsWireless = isWireless
            };

            if (!HeadersEqual(Header, newHeader))
            {
                Header = newHeader;
                HeaderVersion++;
            }

            var list = storage.GetAggregatedEntries(grid.GridId);
            if (HasEntryDiff(list))
            {
                entries.Clear();
                for (int i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    if (e.TotalCount > 0)
                    {
                        entries[e.Key] = new XeAggregatedEntry(
                            e.Key,
                            e.UsableCount,
                            e.DegradedCount,
                            e.MaxStackSize,
                            e.VariantItemId,
                            e.AmmoCount,
                            e.AmmoCapacity,
                            e.AmmoFillPct,
                            e.PayloadSummary,
                            e.IsAiLocked);
                    }
                }
                Version++;
            }
        }

        private bool HasEntryDiff(IReadOnlyList<XeAggregatedEntry> list)
        {
            int nonEmptyCount = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e.TotalCount <= 0)
                {
                    continue;
                }
                nonEmptyCount++;
                if (!entries.TryGetValue(e.Key, out var existing) ||
                    existing.UsableCount != e.UsableCount ||
                    existing.DegradedCount != e.DegradedCount ||
                    existing.MaxStackSize != e.MaxStackSize ||
                    existing.VariantItemId != e.VariantItemId ||
                    existing.AmmoCount != e.AmmoCount ||
                    existing.AmmoCapacity != e.AmmoCapacity ||
                    MathF.Abs(existing.AmmoFillPct - e.AmmoFillPct) > 0.005f ||
                    !string.Equals(existing.PayloadSummary, e.PayloadSummary, StringComparison.Ordinal) ||
                    existing.IsAiLocked != e.IsAiLocked)
                {
                    return true;
                }
            }
                return nonEmptyCount != entries.Count;
            }

        private static bool HeadersEqual(XeNetGridHeader a, XeNetGridHeader b)
        {
            return a.GridId == b.GridId &&
                   a.Status == b.Status &&
                   a.BandwidthUsed == b.BandwidthUsed &&
                   a.BandwidthMax == b.BandwidthMax &&
                   a.LinkedCabinetCount == b.LinkedCabinetCount &&
                   a.UsedSlots == b.UsedSlots &&
                   a.TotalSlots == b.TotalSlots &&
                   a.MountedCellCount == b.MountedCellCount &&
                   a.UsedBytes == b.UsedBytes &&
                   a.TotalBytes == b.TotalBytes &&
                   a.IsDebugMode == b.IsDebugMode &&
                   a.IsWireless == b.IsWireless &&
                   a.IsEmergencyColdStart == b.IsEmergencyColdStart;
        }

        public void SetFeedback(ushort entityId, XeCommandResult result)
        {
            if (ActiveTerminalId != 0 && entityId != ActiveTerminalId)
            {
                return;
            }

            string text = FormatFeedback(result);
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            FeedbackText = text;
            FeedbackMessageKey = result.MessageKey ?? string.Empty;
            FeedbackIsError = !result.Success;
            FeedbackExpiresAt = Timing.TotalTime + 4.0;
            FeedbackVersion++;
        }

        public void ClearExpiredFeedback()
        {
            if (!string.IsNullOrEmpty(FeedbackText) && Timing.TotalTime >= FeedbackExpiresAt)
            {
                FeedbackText = string.Empty;
                FeedbackMessageKey = string.Empty;
                FeedbackIsError = false;
                FeedbackVersion++;
            }
        }

        public static string FormatFeedback(XeCommandResult result)
        {
            string key = string.IsNullOrEmpty(result.MessageKey)
                ? (result.Success ? "xe.msg.ok" : $"xe.result.{result.Code.ToString().ToLowerInvariant()}")
                : result.MessageKey;

            string localized = result.MovedCount > 0
                ? TextManager.GetWithVariable(key, "%1", result.MovedCount.ToString()).Fallback(key).Value
                : TextManager.Get(key).Fallback(key).Value;
            if (localized.Contains("%1", StringComparison.Ordinal))
            {
                localized = localized.Replace("%1", result.MovedCount.ToString(), StringComparison.Ordinal);
            }

            if (result.Success && result.MovedCount > 0 && !localized.Contains(result.MovedCount.ToString(), StringComparison.Ordinal))
            {
                return $"{localized} (x{result.MovedCount})";
            }
            return localized;
        }

        public void GetFilteredEntries(List<XeAggregatedEntry> destination)
        {
            var gridBuffer = new List<XeTerminalGridItem>();
            GetFilteredGridItems(gridBuffer, freezeLayout: false);
            destination.Clear();
            for (int i = 0; i < gridBuffer.Count; i++)
            {
                if (gridBuffer[i].Entry.TotalCount > 0)
                {
                    destination.Add(gridBuffer[i].Entry);
                }
            }
        }

        public void GetFilteredGridItems(List<XeTerminalGridItem> destination, bool freezeLayout = false)
        {
            if (freezeLayout && destination.Count > 0)
            {
                var favoriteIds = GetActiveTerminalPinnedIds();
                var seenKeys = new HashSet<XeItemKey>(destination.Count);
                for (int i = 0; i < destination.Count; i++)
                {
                    var cur = destination[i];
                    var key = cur.Entry.Key;
                    seenKeys.Add(key);
                    var updatedEntry = entries.TryGetValue(key, out var live)
                        ? live
                        : new XeAggregatedEntry(key, 0, 0, cur.Entry.MaxStackSize);
                    bool craftable = craftableTargets.Contains(key.Identifier);
                    bool inProgress = activeCraftingTargets.Contains(key.Identifier);
                    bool pinned = inProgress || recentPinnedTargets.Contains(key.Identifier) || favoriteIds.Contains(key.Identifier);
                    destination[i] = new XeTerminalGridItem(updatedEntry, craftable, pinned, inProgress);
                }

                // Append any newly matching items while holding Shift without moving existing slots
                var candidates = new List<XeTerminalGridItem>();
                BuildNormalGridItems(candidates);
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (!seenKeys.Contains(candidates[i].Entry.Key))
                    {
                        destination.Add(candidates[i]);
                    }
                }
                return;
            }

            destination.Clear();
            BuildNormalGridItems(destination);
        }

        private void BuildNormalGridItems(List<XeTerminalGridItem> destination)
        {
            string query = SearchQuery?.Trim() ?? string.Empty;
            var representedIds = new HashSet<Identifier>();
            var favoriteIds = GetActiveTerminalPinnedIds();
            var pinnedIds = new HashSet<Identifier>(activeCraftingTargets);
            foreach (var r in recentPinnedTargets)
            {
                pinnedIds.Add(r);
            }
            foreach (var m in favoriteIds)
            {
                pinnedIds.Add(m);
            }

            foreach (var entry in entries.Values)
            {
                if (entry.TotalCount <= 0)
                {
                    continue;
                }

                bool inProgress = activeCraftingTargets.Contains(entry.Key.Identifier);
                bool isFav = favoriteIds.Contains(entry.Key.Identifier);
                bool isAutoPinned = inProgress || recentPinnedTargets.Contains(entry.Key.Identifier);
                bool isPinned = isAutoPinned || isFav;
                bool isCraftable = craftableTargets.Contains(entry.Key.Identifier);
                representedIds.Add(entry.Key.Identifier);

                if (!isAutoPinned)
                {
                    if (isFav)
                    {
                        if (CategoryFilter.HasValue || query.Length > 0)
                        {
                            ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? favPrefab);
                            if (CategoryFilter.HasValue && (favPrefab == null || !favPrefab.Category.HasFlag(CategoryFilter.Value)))
                            {
                                continue;
                            }
                            if (query.Length > 0)
                            {
                                string favName = GetLocalizedName(entry.Key.Identifier, favPrefab);
                                if (!XeSearchMatcher.Matches(query, favName, entry.Key.Identifier.Value, favPrefab?.Description?.Value, favPrefab?.Tags))
                                {
                                    continue;
                                }
                            }
                        }
                    }
                    else
                    {
                        if (WhitelistOnlyFilter)
                        {
                            continue;
                        }
                        if (ContentFilter == TerminalContentFilter.CraftableOnly && !isCraftable)
                        {
                            continue;
                        }
                        if (StatusFilter == TerminalStatusFilter.UsableOnly && entry.UsableCount <= 0)
                        {
                            continue;
                        }
                        if (StatusFilter == TerminalStatusFilter.DegradedOnly && entry.DegradedCount <= 0)
                        {
                            continue;
                        }

                        ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? prefab);

                        if (CategoryFilter.HasValue && (prefab == null || !prefab.Category.HasFlag(CategoryFilter.Value)))
                        {
                            continue;
                        }

                        if (query.Length > 0)
                        {
                            string displayName = GetLocalizedName(entry.Key.Identifier, prefab);
                            if (!XeSearchMatcher.Matches(query, displayName, entry.Key.Identifier.Value, prefab?.Description?.Value, prefab?.Tags))
                            {
                                continue;
                            }
                        }
                    }
                }

                destination.Add(new XeTerminalGridItem(entry, isCraftable, isPinned, inProgress));
            }

            // Include pinned active/recent/favorited targets even if current stored count is 0
            foreach (var pinnedId in pinnedIds)
            {
                if (pinnedId.IsEmpty || representedIds.Contains(pinnedId))
                {
                    continue;
                }
                ItemPrefab.Prefabs.TryGet(pinnedId, out ItemPrefab? prefab);
                bool isAuto = activeCraftingTargets.Contains(pinnedId) || recentPinnedTargets.Contains(pinnedId);
                if (!isAuto)
                {
                    if (CategoryFilter.HasValue && (prefab == null || !prefab.Category.HasFlag(CategoryFilter.Value)))
                    {
                        continue;
                    }
                    if (query.Length > 0)
                    {
                        string displayName = GetLocalizedName(pinnedId, prefab);
                        if (!XeSearchMatcher.Matches(query, displayName, pinnedId.Value, prefab?.Description?.Value, prefab?.Tags))
                        {
                            continue;
                        }
                    }
                }
                int maxStack = prefab?.MaxStackSize ?? 1;
                var zeroEntry = new XeAggregatedEntry(new XeItemKey(pinnedId, 0), 0, 0, maxStack);
                bool isCraftable = craftableTargets.Contains(pinnedId);
                bool inProgress = activeCraftingTargets.Contains(pinnedId);
                destination.Add(new XeTerminalGridItem(zeroEntry, isCraftable, isPinned: true, inProgress));
                representedIds.Add(pinnedId);
            }

            // Include zero-stock craftable recipes when viewing Stored+Craftable or CraftableOnly
            if (ContentFilter != TerminalContentFilter.StoredOnly && StatusFilter != TerminalStatusFilter.DegradedOnly)
            {
                foreach (var craftId in craftableTargets)
                {
                    if (representedIds.Contains(craftId))
                    {
                        continue;
                    }
                    if (!ItemPrefab.Prefabs.TryGet(craftId, out ItemPrefab? prefab) || prefab == null)
                    {
                        continue;
                    }
                    if (CategoryFilter.HasValue && !prefab.Category.HasFlag(CategoryFilter.Value))
                    {
                        continue;
                    }
                    if (WhitelistOnlyFilter && !favoriteIds.Contains(craftId))
                    {
                        continue;
                    }
                    if (query.Length > 0)
                    {
                        string displayName = GetLocalizedName(craftId, prefab);
                        if (!XeSearchMatcher.Matches(query, displayName, craftId.Value, prefab.Description?.Value, prefab.Tags))
                        {
                            continue;
                        }
                    }

                    var zeroEntry = new XeAggregatedEntry(new XeItemKey(craftId, 0), 0, 0, prefab.MaxStackSize);
                    destination.Add(new XeTerminalGridItem(zeroEntry, isCraftable: true, isPinned: false, isInProgress: false));
                }
            }

            destination.Sort((a, b) =>
            {
                int favCmp = favoriteIds.Contains(b.Entry.Key.Identifier).CompareTo(favoriteIds.Contains(a.Entry.Key.Identifier));
                if (favCmp != 0) { return favCmp; }

                int pinCmp = b.IsPinned.CompareTo(a.IsPinned);
                if (pinCmp != 0) { return pinCmp; }

                int progCmp = b.IsInProgress.CompareTo(a.IsInProgress);
                if (progCmp != 0) { return progCmp; }

                bool aHasStock = a.Entry.TotalCount > 0;
                bool bHasStock = b.Entry.TotalCount > 0;
                int stockCmp = bHasStock.CompareTo(aHasStock);
                if (stockCmp != 0) { return stockCmp; }

                if (SortMode == TerminalSortMode.CountDesc)
                {
                    int cmp = b.Entry.TotalCount.CompareTo(a.Entry.TotalCount);
                    if (cmp != 0) { return cmp; }
                }

                string nameA = GetLocalizedName(a.Entry.Key.Identifier);
                string nameB = GetLocalizedName(b.Entry.Key.Identifier);
                int nameCmp = string.Compare(nameA, nameB, StringComparison.OrdinalIgnoreCase);
                if (nameCmp != 0) { return nameCmp; }

                int qCmp = b.Entry.Key.Quality.CompareTo(a.Entry.Key.Quality);
                if (qCmp != 0) { return qCmp; }

                int loadedCmp = b.Entry.Key.HasVariant.CompareTo(a.Entry.Key.HasVariant);
                if (loadedCmp != 0) { return loadedCmp; }

                int fillCmp = b.Entry.AmmoFillPct.CompareTo(a.Entry.AmmoFillPct);
                if (fillCmp != 0) { return fillCmp; }

                int varCmp = string.Compare(a.Entry.Key.NormalizedVariantKey, b.Entry.Key.NormalizedVariantKey, StringComparison.Ordinal);
                if (varCmp != 0) { return varCmp; }

                return b.Entry.TotalCount.CompareTo(a.Entry.TotalCount);
            });
        }

        public string GetLocalizedName(Identifier identifier, ItemPrefab? prefab = null)
        {
            if (cachedDisplayNames.TryGetValue(identifier, out var cached))
            {
                return cached;
            }

            if (prefab == null)
            {
                ItemPrefab.Prefabs.TryGet(identifier, out prefab);
            }

            string name = prefab != null && !string.IsNullOrEmpty(prefab.Name?.Value)
                ? prefab.Name.Value
                : TextManager.Get("entityname." + identifier.Value).Fallback(identifier.Value).Value;

            cachedDisplayNames[identifier] = name;
            return name;
        }

        public void GetAllEntries(List<XeAggregatedEntry> destination)
        {
            destination.Clear();
            foreach (var entry in entries.Values)
            {
                if (entry.TotalCount > 0)
                {
                    destination.Add(entry);
                }
            }
        }

        internal bool TryGetCountsForIdentifier(Identifier id, out int total, out int usable)
        {
            total = 0;
            usable = 0;
            if (id.IsEmpty) { return false; }
            bool found = false;
            foreach (var entry in entries.Values)
            {
                if (entry.Key.Identifier != id) { continue; }
                found = true;
                if (entry.TotalCount > 0) { total += entry.TotalCount; }
                if (entry.UsableCount > 0) { usable += entry.UsableCount; }
            }
            return found;
        }

        public void GetUsableCountsByIdentifier(Dictionary<Identifier, int> destination, bool excludeAiLocked = false)
        {
            destination.Clear();
            foreach (var entry in entries.Values)
            {
                if (entry.UsableCount <= 0 || entry.Key.Identifier.IsEmpty || (excludeAiLocked && entry.IsAiLocked))
                {
                    continue;
                }
                destination.TryGetValue(entry.Key.Identifier, out int prev);
                destination[entry.Key.Identifier] = prev + entry.UsableCount;
            }
        }

        public void GetTotalCountsByIdentifier(Dictionary<Identifier, int> destination, bool excludeAiLocked = false)
        {
            destination.Clear();
            foreach (var entry in entries.Values)
            {
                if (entry.TotalCount <= 0 || entry.Key.Identifier.IsEmpty || (excludeAiLocked && entry.IsAiLocked))
                {
                    continue;
                }
                destination.TryGetValue(entry.Key.Identifier, out int prev);
                destination[entry.Key.Identifier] = prev + entry.TotalCount;
            }
        }

        public void ResetAll()
        {
            ActiveTerminalId = 0;
            Header = default;
            HasReceivedServerHeader = false;
            entries.Clear();
            cachedDisplayNames.Clear();
            activeCraftingTargets.Clear();
            recentPinnedTargets.Clear();
            supportedFabricatorIds.Clear();
            craftableTargets.Clear();
            InvalidateTerminalFavoritesCache();
            ActiveJobCount = 0;
            SearchQuery = string.Empty;
            CategoryFilter = null;
            WhitelistOnlyFilter = false;
            StatusFilter = TerminalStatusFilter.All;
            ContentFilter = TerminalContentFilter.StoredOnly;
            SortMode = TerminalSortMode.CountDesc;
            ViewMode = TerminalViewMode.Grid;
            ActiveTab = TerminalTab.Storage;
            FeedbackText = string.Empty;
            FeedbackMessageKey = string.Empty;
            FeedbackIsError = false;
            FeedbackExpiresAt = 0;
            Version++;
            HeaderVersion++;
            AutomationHudVersion++;
            FeedbackVersion++;
        }
    }
}
#endif
