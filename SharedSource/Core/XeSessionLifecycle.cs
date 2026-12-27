using System;
using System.Collections.Generic;
using Barotrauma;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Centralized round-reset, static-cache-reset, and gameplay-safe item-removal hub so new
    /// caches, overlays, and listeners never get forgotten during round teardown, content reload,
    /// unloading, or plugin disposal. Core services remain explicitly ordered in XeRuntime.
    /// </summary>
    public static class XeSessionLifecycle
    {
        private readonly record struct ResetEntry(string Name, Action Callback);
        private readonly record struct ItemRemovedEntry(string Name, Action<Item> Callback);

        private static readonly List<ResetEntry> RoundResets = new();
        private static readonly HashSet<string> RegisteredNames = new(StringComparer.Ordinal);
        private static readonly List<ResetEntry> StaticCacheResets = new();
        private static readonly HashSet<string> RegisteredStaticCacheNames = new(StringComparer.Ordinal);
        private static readonly List<ItemRemovedEntry> GameplayItemRemovedHandlers = new();
        private static readonly HashSet<string> RegisteredItemRemovedNames = new(StringComparer.Ordinal);

        public static bool IsUnloading => Submarine.Unloading;

        public static bool IsUnloadingOrRoundEnding =>
            Submarine.Unloading || GameMain.GameSession?.RoundEnding == true;

        public static bool CanTouchWorldEntities =>
            XeRuntime.IsMainThread && !IsUnloading;

        public static bool CanCommitCacheFresh =>
            XeRuntime.IsActiveGameplayContext();

        public static bool CanMutatePersistentState =>
            XeRuntime.IsMainThread &&
            !IsUnloading &&
            XeRuntime.IsActiveGameplayContext() &&
            !XenoEnergistics.Compat.HomeAndHarborCompat.IsSavingOutpost;

        /// <summary>
        /// Single canonical fan-out when an item leaves the world during active gameplay
        /// (both vanilla <c>Item.Remove</c> postfix and Relocator fixture packing route here).
        /// </summary>
        public static void NotifyItemRemovedFromWorld(Item? item)
        {
            if (item == null || !XeRuntime.IsMainThread) { return; }
            bool unloading = XeRuntime.IsItemRemovalBlocked();
            bool wasDisplayPanel = XenoEnergistics.Network.XeNodeRegistry.IsDisplayPanel(item.ID);
            XenoEnergistics.Network.XeNodeRegistry.Unregister(item.ID);
            if (unloading) { return; }

            XenoEnergistics.Network.SubmarineEntityIndex.OnItemRemoved(item);
            XenoEnergistics.Display.XeVanillaDisplayService.OnItemRemoved(item);
            XenoEnergistics.Display.XeDisplayTelemetryService.OnItemRemoved(item);
            XenoEnergistics.Power.XeWirelessPowerGridService.OnItemRemoved(item);
            XenoEnergistics.Power.XePowerTrendHistory.OnItemRemoved(item);
            if (wasDisplayPanel)
            {
                XenoEnergistics.Display.XeDisplayClusterManager.MarkDirty();
            }
            XeServices.Automation?.OnItemRemoved(item);
            XeServices.Storage?.OnItemRemoved(item);
            NotifyGameplayItemRemoved(item);
            if (Authority.IsServerAuthority)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public static void RegisterRoundReset(string name, Action callback)
        {
            if (string.IsNullOrWhiteSpace(name) || callback == null) { return; }
            if (!RegisteredNames.Add(name)) { return; }
            RoundResets.Add(new ResetEntry(name, callback));
        }

        public static void RegisterStaticCacheReset(string name, Action callback)
        {
            if (string.IsNullOrWhiteSpace(name) || callback == null) { return; }
            if (!RegisteredStaticCacheNames.Add(name)) { return; }
            StaticCacheResets.Add(new ResetEntry(name, callback));
        }

        public static void RegisterGameplayItemRemoved(string name, Action<Item> callback)
        {
            if (string.IsNullOrWhiteSpace(name) || callback == null) { return; }
            if (!RegisteredItemRemovedNames.Add(name)) { return; }
            GameplayItemRemovedHandlers.Add(new ItemRemovedEntry(name, callback));
        }

        public static void NotifyGameplayItemRemoved(Item? item)
        {
            if (item == null || XeRuntime.IsItemRemovalBlocked()) { return; }
            for (int i = 0; i < GameplayItemRemovedHandlers.Count; i++)
            {
                try
                {
                    GameplayItemRemovedHandlers[i].Callback(item);
                }
                catch (Exception ex)
                {
                    XeLog.Error($"ItemRemoved handler '{GameplayItemRemovedHandlers[i].Name}' failed: {ex.Message}");
                }
            }
        }

        public static void RunRoundResets()
        {
            for (int i = 0; i < RoundResets.Count; i++)
            {
                try
                {
                    RoundResets[i].Callback();
                }
                catch (Exception ex)
                {
                    XeLog.Error($"Round reset '{RoundResets[i].Name}' failed: {ex.Message}");
                }
            }
        }

        public static void RunStaticCacheResets()
        {
            for (int i = 0; i < StaticCacheResets.Count; i++)
            {
                try
                {
                    StaticCacheResets[i].Callback();
                }
                catch (Exception ex)
                {
                    XeLog.Error($"Static cache reset '{StaticCacheResets[i].Name}' failed: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Single flush entry point for all persistent item-backed runtime state
        /// (ME storage cell payloads + energy cell charge levels) before submarine switch or outpost save.
        /// </summary>
        public static void FlushAllPersistentItemState()
        {
            if (!XeRuntime.IsMainThread || IsUnloading) { return; }
            (XeServices.Storage as XenoEnergistics.Storage.XeStorageService)?.FlushDirtyCellPayloads();
            XenoEnergistics.Power.XeEnergyPoolService.FlushDirtyPools();
        }

        public static void ClearRegistrations()
        {
            RoundResets.Clear();
            RegisteredNames.Clear();
            StaticCacheResets.Clear();
            RegisteredStaticCacheNames.Clear();
            GameplayItemRemovedHandlers.Clear();
            RegisteredItemRemovedNames.Clear();
        }
    }
}
