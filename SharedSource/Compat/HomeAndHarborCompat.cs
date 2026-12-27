using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using XenoEnergistics.Core;
using XenoEnergistics.Storage;

namespace XenoEnergistics.Compat
{
    /// <summary>
    /// Zero-dependency optional compatibility bridge for the official Home &amp; Harbor DLC.
    /// Completely dormant (no Harmony patches, no runtime cost, no UI entries) when the DLC is absent.
    /// </summary>
    public static class HomeAndHarborCompat
    {
        private const string PersistentOutpostDataTypeName = "HomeAndHarbor.PersistentOutpostData";
        private const string SaveCurrentOutpostMethodName = "SaveCurrentOutpost";
        private const string ItemResourceTypeName = "HomeAndHarbor.Resources.ItemResource";
        private const string ServerAssemblyName = "HomeAndHarborServer";
        private const string ClientAssemblyName = "HomeAndHarborClient";

        private static readonly object PatchedMarker = new();
        private static readonly ConditionalWeakTable<Assembly, object> PatchedAssemblies = new();
        private static int _savingOutpostDepth;
        private static bool _isActive;
        private static MethodInfo? _getPersistentOutpostDataMethod;
        private static PropertyInfo? _isPlayerOwnedProp;
        private static PropertyInfo? _resourceManagerProp;
        private static PropertyInfo? _resourcesProp;
        private static Type? _itemResourceType;
        private static MethodInfo? _itemResourceBelongsInMethod;

        /// <summary>
        /// True while Home &amp; Harbor is executing PersistentOutpostData.SaveCurrentOutpost.
        /// </summary>
        public static bool IsSavingOutpost => System.Threading.Volatile.Read(ref _savingOutpostDepth) > 0;

        /// <summary>
        /// True only when the Home &amp; Harbor DLC assembly was detected by the most recent probe
        /// (at plugin Init, OnContentLoaded, or RoundStarted). Never scans assemblies per frame.
        /// </summary>
        public static bool IsActive => _isActive;

        /// <summary>
        /// Idempotently probes for Home &amp; Harbor and installs the SaveCurrentOutpost prefix.
        /// Safe to call across Init, OnContentLoaded, and OnRoundStarted because Barotrauma runs
        /// Init/OnContentLoaded per ContentPackage, so the DLC may load after XenoEnergistics.
        /// Tracks patched assemblies via ConditionalWeakTable so collectible PluginLoadContext reloads
        /// do not leak old contexts or miss patching a newly loaded assembly instance.
        /// </summary>
        public static void TryInstall(Harmony? harmony)
        {
            bool foundAny = false;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string? name = asm.GetName().Name;
                if (!string.Equals(name, ServerAssemblyName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(name, ClientAssemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foundAny = true;
                if (harmony == null || PatchedAssemblies.TryGetValue(asm, out _))
                {
                    continue;
                }

                Type? persistentOutpostType = asm.GetType(PersistentOutpostDataTypeName, throwOnError: false);
                if (persistentOutpostType == null) { continue; }

                CacheResourceReflection(asm, persistentOutpostType);

                MethodInfo? saveMethod = AccessTools.Method(
                    persistentOutpostType,
                    SaveCurrentOutpostMethodName,
                    new[] { typeof(Submarine) });
                if (saveMethod == null) { continue; }

                var prefix = new HarmonyMethod(typeof(HomeAndHarborCompat), nameof(OnBeforeSaveCurrentOutpost));
                var finalizer = new HarmonyMethod(typeof(HomeAndHarborCompat), nameof(OnAfterSaveCurrentOutpostFinalizer));
                if (XeHarmonyPatchRunner.TryPatch(harmony, saveMethod, prefix: prefix, finalizer: finalizer))
                {
                    PatchedAssemblies.AddOrUpdate(asm, PatchedMarker);
                }
            }

            _isActive = foundAny;
        }

        private static void CacheResourceReflection(Assembly asm, Type persistentOutpostType)
        {
            _getPersistentOutpostDataMethod = AccessTools.Method(
                persistentOutpostType,
                "GetPersistentOutpostData",
                new[] { typeof(Location) });
            _isPlayerOwnedProp = persistentOutpostType.GetProperty("IsPlayerOwned", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _resourceManagerProp = persistentOutpostType.GetProperty("ResourceManager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _resourcesProp = _resourceManagerProp?.PropertyType.GetProperty("Resources", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _itemResourceType = asm.GetType(ItemResourceTypeName, throwOnError: false);
            _itemResourceBelongsInMethod = _itemResourceType != null
                ? AccessTools.Method(_itemResourceType, "BelongsIn", new[] { typeof(ItemPrefab) })
                : null;
        }

        /// <summary>
        /// Returns true when <paramref name="item"/> belongs to any active Home &amp; Harbor
        /// ItemResource on the current player-owned colony so automatic floor collection will not
        /// zero out the colony's physical resource ledger.
        /// </summary>
        private static bool TryResolveOwnedOutpostData(Submarine? sub, out object? outpostData)
        {
            outpostData = null;
            if (!_isActive || sub?.Info == null) { return false; }
            if (sub.Info.Type != SubmarineType.Outpost && sub.Info.Type != SubmarineType.OutpostModule) { return false; }
            if (_getPersistentOutpostDataMethod == null || _isPlayerOwnedProp == null) { return false; }
            if (GameMain.GameSession?.Campaign == null || Level.Loaded is not { } level)
            {
                return false;
            }

            Location? matchedLocation = null;
            if (level.StartOutpost != null &&
                (ReferenceEquals(sub, level.StartOutpost) ||
                 (sub.Info.Type == SubmarineType.OutpostModule && sub.IsConnectedTo(level.StartOutpost))))
            {
                matchedLocation = level.StartLocation;
            }
            else if (level.EndOutpost != null &&
                     (ReferenceEquals(sub, level.EndOutpost) ||
                      (sub.Info.Type == SubmarineType.OutpostModule && sub.IsConnectedTo(level.EndOutpost))))
            {
                matchedLocation = level.EndLocation;
            }

            if (matchedLocation == null)
            {
                return false;
            }

            try
            {
                object? data = _getPersistentOutpostDataMethod.Invoke(null, new object[] { matchedLocation });
                if (data == null || _isPlayerOwnedProp.GetValue(data) is not true)
                {
                    return false;
                }
                outpostData = data;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsTrackedColonyResourceItem(Item? item)
        {
            if (!_isActive || item?.Prefab == null || !TryResolveOwnedOutpostData(item.Submarine, out object? outpostData) || outpostData == null)
            {
                return false;
            }
            if (_resourceManagerProp == null ||
                _resourcesProp == null ||
                _itemResourceType == null ||
                _itemResourceBelongsInMethod == null)
            {
                return false;
            }

            try
            {
                object? resMgr = _resourceManagerProp.GetValue(outpostData);
                if (resMgr == null) { return false; }
                if (_resourcesProp.GetValue(resMgr) is not System.Collections.IEnumerable resources)
                {
                    return false;
                }

                var args = new object[] { item.Prefab };
                foreach (var res in resources)
                {
                    if (res != null && _itemResourceType.IsInstanceOfType(res) &&
                        _itemResourceBelongsInMethod.Invoke(res, args) is true)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore optional DLC schema mismatches safely without disrupting gameplay.
            }
            return false;
        }

        public static void ClearTransientSaveGuard()
        {
            System.Threading.Interlocked.Exchange(ref _savingOutpostDepth, 0);
        }

        public static void Reset()
        {
            _isActive = false;
            ClearTransientSaveGuard();
            PatchedAssemblies.Clear();
            _getPersistentOutpostDataMethod = null;
            _isPlayerOwnedProp = null;
            _resourceManagerProp = null;
            _resourcesProp = null;
            _itemResourceType = null;
            _itemResourceBelongsInMethod = null;
        }

        /// <summary>
        /// Ensures dirty virtual ME cell payloads are flushed into entity fields before
        /// Home &amp; Harbor snapshots a player-owned colony into XML mid-campaign.
        /// </summary>
        private static bool _flushingOutpostPayload;

        private static void OnBeforeSaveCurrentOutpost(Submarine? outpost)
        {
            _ = outpost;
            System.Threading.Interlocked.Increment(ref _savingOutpostDepth);
            if (_flushingOutpostPayload || !XeRuntime.IsMainThread || Submarine.Unloading) { return; }
            _flushingOutpostPayload = true;
            try
            {
                XeSessionLifecycle.FlushAllPersistentItemState();
            }
            finally
            {
                _flushingOutpostPayload = false;
            }
        }

        private static Exception? OnAfterSaveCurrentOutpostFinalizer(Exception? __exception)
        {
            if (System.Threading.Interlocked.Decrement(ref _savingOutpostDepth) < 0)
            {
                System.Threading.Interlocked.Exchange(ref _savingOutpostDepth, 0);
            }
            return __exception;
        }

        /// <summary>
        /// Returns true only when <paramref name="sub"/> matches a loaded player-owned Home &amp; Harbor
        /// outpost (StartOutpost or EndOutpost) or one of its connected outpost modules.
        /// </summary>
        public static bool IsActiveForSubmarine(Submarine? sub)
        {
            return TryResolveOwnedOutpostData(sub, out _);
        }
    }
}
