using System;
using Barotrauma;
using Barotrauma.Plugins;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Coordinates plugin lifecycle hooks, service instantiation, and per-tick flush ordering.
    /// </summary>
    public static class XeRuntime
    {
        private static ISimpleHookService? hookService;
        private static PluginRoundStartedDelegate? roundStartedHook;
        private static PluginRoundEndedDelegate? roundEndedHook;
        private static PluginOnPostUpdateDelegate? postUpdateHook;
        private static int mainThreadId;
        private static volatile bool pendingRoundStartInit;
        private static bool initialized;

        public static bool IsMainThread
        {
            get
            {
                var engineMain = GameMain.MainThread;
                if (engineMain != null)
                {
                    return ReferenceEquals(System.Threading.Thread.CurrentThread, engineMain);
                }
                return mainThreadId == 0 || Environment.CurrentManagedThreadId == mainThreadId;
            }
        }

        public static bool IsItemRemovalBlocked() =>
            !IsMainThread ||
            Submarine.Unloading ||
            GameMain.GameSession is not { IsRunning: true, RoundEnding: false } ||
            XenoEnergistics.Compat.HomeAndHarborCompat.IsSavingOutpost;

        public static bool IsGameplayServerActive() =>
            Authority.IsServerAuthority && IsActiveGameplayContext();

        private static void RegisterCoreStaticCacheResets()
        {
            XeSessionLifecycle.RegisterStaticCacheReset("VaultSerializer", XenoEnergistics.Storage.XeVaultSerializer.ClearStaticCaches);
            XeSessionLifecycle.RegisterStaticCacheReset("ConditionStorageBridge", XenoEnergistics.Storage.XeConditionStorageBridge.ClearStaticCaches);
            XeSessionLifecycle.RegisterStaticCacheReset("IoStorageSlotStackAdapter", XenoEnergistics.Compat.IoStorageSlotStackAdapter.ClearStaticCaches);
            XeSessionLifecycle.RegisterStaticCacheReset("StorageService", XenoEnergistics.Storage.XeStorageService.ClearStaticCaches);
            XeSessionLifecycle.RegisterStaticCacheReset("ItemVariantHelper", XenoEnergistics.Storage.XeItemVariantHelper.ClearStaticCaches);
            XeSessionLifecycle.RegisterStaticCacheReset("InventorySnapshotPool", XenoEnergistics.Storage.XeInventorySnapshot.ClearPool);
            XeSessionLifecycle.RegisterStaticCacheReset("XeItemPolicy", XenoEnergistics.Storage.XeItemPolicy.ClearCaches);
            XeSessionLifecycle.RegisterRoundReset("XeItemPolicy", XenoEnergistics.Storage.XeItemPolicy.ClearCaches);
            XeSessionLifecycle.RegisterStaticCacheReset("RecipeCatalog", XenoEnergistics.Automation.XeRecipeCatalog.Invalidate);
#if CLIENT
            XeSessionLifecycle.RegisterStaticCacheReset("RuleIconHelper", XenoEnergistics.UI.XeRuleIconHelper.DisposeCachedSprites);
#endif
        }

        public static void Initialize(ISimpleHookService hooks)
        {
            if (initialized) { return; }
            initialized = true;
            // On Client, ContentPackageManager.Init() runs Plugin.Init() on a background loader thread.
            // Never capture Environment.CurrentManagedThreadId here; always bind to GameMain.MainThread.
            mainThreadId = GameMain.MainThread?.ManagedThreadId ?? 0;
            hookService = hooks;

            RegisterCoreStaticCacheResets();
            EnsureServicesCreated();

            roundStartedHook = OnRoundStarted;
            roundEndedHook = OnRoundEnded;
            postUpdateHook = OnPostUpdate;

            hooks.RegisterHook(roundStartedHook);
            hooks.RegisterHook(roundEndedHook);
            hooks.RegisterHook(postUpdateHook);
        }

        public static void OnContentLoaded()
        {
            RegisterCoreStaticCacheResets();
            EnsureServicesCreated();
            XeSessionLifecycle.RunStaticCacheResets();
            XeHarmonyPatches.RetryOptionalCompatPatches();
        }

        public static void EnsureServicesCreated()
        {
            XeServices.Network ??= new XenoEnergistics.Network.XeNetworkService();
            XeServices.Storage ??= new XenoEnergistics.Storage.XeStorageService();
            XeServices.Automation ??= new XenoEnergistics.Automation.XeAutomationService();

#if SERVER
            XenoEnergistics.Net.ServerMessenger.BindServices();
#endif
        }

        internal static void EnsureRoundStartInitialized()
        {
            if (pendingRoundStartInit && IsActiveGameplayContext())
            {
                RunRoundStartInitOnMainThread();
            }
        }

        private static void OnRoundStarted(GameSession gameSession)
        {
            _ = gameSession;
            // Barotrauma runs PluginRoundStartedDelegate inside CampaignMode.SelectSummaryScreen's
            // background Task.Run(StartRound) thread before IsRunning becomes true. Defer non-thread-safe
            // Harmony.Patch, recipe catalog warmup, and controller hydration to the first main-thread tick.
            if (!IsActiveGameplayContext())
            {
                pendingRoundStartInit = true;
                return;
            }
            RunRoundStartInitOnMainThread();
        }

        private static void RunRoundStartInitOnMainThread()
        {
            pendingRoundStartInit = false;
            EnsureServicesCreated();
            XeHarmonyPatches.RetryOptionalCompatPatches();
            if (Authority.IsMultiplayer && XeDebugMode.Enabled)
            {
                XeLog.Error("WARNING: XeDebugMode is ENABLED in Multiplayer! All permission, team, range, and power guards are bypassed.");
            }
            XenoEnergistics.Automation.XeRecipeCatalog.WarmUp();
            if (Authority.IsServerAuthority)
            {
                XenoEnergistics.Network.XeNodeRegistry.ForceReseed();
                XenoEnergistics.Power.XeEnergyPoolService.MarkDirty();
                XeServices.Network?.MarkTopologyDirty();
                XenoEnergistics.Display.XeDisplayClusterManager.MarkDirty();
                XenoEnergistics.Display.XeVanillaDisplayService.HydrateFromControllers();
                XenoEnergistics.Power.XeWirelessPowerGridService.HydrateFromControllers();
            }
            else if (Authority.IsClientOnly)
            {
                XenoEnergistics.Network.XeNodeRegistry.ForceReseed();
                XenoEnergistics.Power.XeEnergyPoolService.MarkDirty();
            }
        }

        private static void RunAllRoundResets()
        {
            XeMissionBridge.Reset();
            XeVanillaIntegrationBridge.Reset();
            XeStressFloodService.Reset();
            XenoEnergistics.AI.XeAiRequisitionBridge.Reset();
            XenoEnergistics.Display.XeVanillaDisplayService.Reset();
            XenoEnergistics.Display.XeDisplayTelemetryService.Reset();
            XenoEnergistics.Display.XeDisplayClusterManager.Reset();
            XenoEnergistics.Power.XeEnergyPoolService.Reset();
            XenoEnergistics.Power.XeVirtualPowerGridService.Reset();
            XenoEnergistics.Power.XeWirelessPowerGridService.Reset();
            XenoEnergistics.Power.XePowerTelemetrySync.Reset();
            XenoEnergistics.Power.XePowerTrendHistory.Reset();
            XenoEnergistics.Power.XePowerTraceService.Reset();
            XenoEnergistics.Power.XePowerSimHarness.Reset();
            XeServices.Automation?.Reset();
            XeServices.Storage?.Reset();
            XeServices.Network?.Reset();
            XenoEnergistics.Network.SubmarineEntityIndex.Reset();
            XenoEnergistics.Network.XeNodeRegistry.Clear();
            XeConsoleCommands.ResetSelfTestState();
            XeSessionLifecycle.RunRoundResets();
        }

        private static void OnRoundEnded(GameSession gameSession)
        {
            pendingRoundStartInit = false;
            RunAllRoundResets();
            XenoEnergistics.Compat.HomeAndHarborCompat.ClearTransientSaveGuard();
#if SERVER
            XenoEnergistics.Net.ServerMessenger.ClearRoundCaches();
#endif
#if CLIENT
            // Single owner for client overlay/UI/render cache resets (avoids double-resetting overlays).
            XenoEnergistics.Net.ClientMessenger.ClearCaches();
            XenoEnergistics.Rendering.XeRenderLabels.Invalidate();
#endif
        }

        public static bool IsActiveGameplayContext()
        {
            if (!IsMainThread || Submarine.Unloading) { return false; }
            if (GameMain.GameSession is not { IsRunning: true, RoundEnding: false }) { return false; }
#if CLIENT
            if (Screen.Selected != GameMain.GameScreen) { return false; }
#endif
            return true;
        }

        private static void OnPostUpdate(float deltaTime)
        {
            // Never tick simulation/accounting while on RoundSummaryScreen, main menu, unloading, or
            // during CampaignMode.SelectSummaryScreen's background Task.Run(StartRound) transition.
            if (!IsActiveGameplayContext()) { return; }
            // Run deferred round-start initialization even if singleplayer starts paused so
            // controllers, energy pools, wireless power, and optional compat patches initialize immediately.
            if (pendingRoundStartInit)
            {
                RunRoundStartInitOnMainThread();
            }

#if CLIENT
            // Singleplayer Pause / Map tab / Settings / Console / Focus-Lost / Slideshow freezes
            // Screen.Selected.Update and Entity.Spawner.Update while still firing PluginOnPostUpdateDelegate at 60Hz.
            // Keep IsActiveGameplayContext() true for read-only HUD/display rendering, but pause all simulation ticks.
            if (GameMain.Instance?.Paused == true) { return; }
#endif

            if (Authority.IsClientOnly)
            {
                XenoEnergistics.Power.XePowerTrendHistory.Tick(deltaTime);
                XenoEnergistics.Display.XeDisplayClusterManager.Tick(deltaTime);
                return;
            }

            if (!Authority.IsServerAuthority) { return; }

            long xeStart = XeStressFloodService.IsActive ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

            XeServices.Network?.TickTopology(deltaTime);
            XenoEnergistics.Power.XeEnergyPoolService.Tick(deltaTime);
            XenoEnergistics.Power.XePowerTelemetrySync.Tick(deltaTime);
            XenoEnergistics.Power.XePowerTrendHistory.Tick(deltaTime);
            XenoEnergistics.Power.XePowerTraceService.Tick(deltaTime);
            XenoEnergistics.Power.XePowerSimHarness.Tick(deltaTime);
            XenoEnergistics.Display.XeDisplayClusterManager.Tick(deltaTime);
            XenoEnergistics.Display.XeDisplayTelemetryService.Tick(deltaTime);
            XenoEnergistics.Display.XeVanillaDisplayService.Tick(deltaTime);
            XeServices.Storage?.FlushTick(deltaTime);
            XeServices.Automation?.FlushTick(deltaTime);

            if (XeStressFloodService.IsActive)
            {
                double xeRuntimeTickMs = (System.Diagnostics.Stopwatch.GetTimestamp() - xeStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                XeStressFloodService.RecordEngineFrame(xeRuntimeTickMs);
                XeStressFloodService.Tick(deltaTime);
            }
        }

        public static void Dispose()
        {
            if (!initialized) { return; }
            initialized = false;
            mainThreadId = 0;

            if (hookService != null)
            {
                if (roundStartedHook != null) { hookService.DeregisterHook(roundStartedHook); }
                if (roundEndedHook != null) { hookService.DeregisterHook(roundEndedHook); }
                if (postUpdateHook != null) { hookService.DeregisterHook(postUpdateHook); }
            }

            roundStartedHook = null;
            roundEndedHook = null;
            postUpdateHook = null;
            hookService = null;

            RunAllRoundResets();
            XeVanillaIntegrationBridge.ClearEventHandlers();
            XenoEnergistics.Display.XeDisplayClusterManager.ClearEventHandlers();
            XenoEnergistics.Display.XeVanillaDisplayService.ClearEventHandlers();
            XenoEnergistics.Compat.HomeAndHarborCompat.ClearTransientSaveGuard();
            XenoEnergistics.Compat.HomeAndHarborCompat.Reset();
            XeSessionLifecycle.RunStaticCacheResets();
            XeSessionLifecycle.ClearRegistrations();
        }
    }
}
