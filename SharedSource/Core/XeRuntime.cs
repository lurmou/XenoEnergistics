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
            var asm = typeof(XeRuntime).Assembly;

            if (XeServices.Network == null)
            {
                var netType = asm.GetType("XenoEnergistics.Network.XeNetworkService");
                if (netType != null && typeof(INetworkService).IsAssignableFrom(netType))
                {
                    XeServices.Network = Activator.CreateInstance(netType) as INetworkService;
                }
            }

            if (XeServices.Storage == null)
            {
                var storageType = asm.GetType("XenoEnergistics.Storage.XeStorageService");
                if (storageType != null && typeof(IStorageService).IsAssignableFrom(storageType))
                {
                    XeServices.Storage = Activator.CreateInstance(storageType) as IStorageService;
                }
            }

            if (XeServices.Automation == null)
            {
                var autoType = asm.GetType("XenoEnergistics.Automation.XeAutomationService");
                if (autoType != null && typeof(IAutomationService).IsAssignableFrom(autoType))
                {
                    XeServices.Automation = Activator.CreateInstance(autoType) as IAutomationService;
                }
            }

#if SERVER
            XenoEnergistics.Net.ServerMessenger.BindServices();
#endif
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
                try
                {
                    PluginServiceProvider.GetService<IDebugConsole>()?.ThrowError(
                        "[XenoEnergistics] WARNING: XeDebugMode is ENABLED in Multiplayer! All permission, team, range, and power guards are bypassed.");
                }
                catch { }
            }
            XenoEnergistics.Automation.XeRecipeCatalog.WarmUp();
            if (Authority.IsServerAuthority)
            {
                XeServices.Network?.MarkTopologyDirty();
                XenoEnergistics.Display.XeDisplayClusterManager.MarkDirty();
                XenoEnergistics.Display.XeVanillaDisplayService.HydrateFromControllers();
                XenoEnergistics.Power.XeWirelessPowerGridService.HydrateFromControllers();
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
            XenoEnergistics.Power.XeWirelessPowerGridService.Reset();
            XenoEnergistics.Power.XePowerTrendHistory.Reset();
            XenoEnergistics.Power.XePowerTraceService.Reset();
            XenoEnergistics.Power.XePowerSimHarness.Reset();
            XeServices.Automation?.Reset();
            XeServices.Storage?.Reset();
            XeServices.Network?.Reset();
            XenoEnergistics.Network.XeNodeRegistry.Clear();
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
            XenoEnergistics.UI.XeFabricatorBridge.Reset();
            XenoEnergistics.UI.XeWirelessHotkeyController.Reset();
            XenoEnergistics.UI.XeVanillaDisplayUiBuilder.ClosePopup();
            XenoEnergistics.UI.XeCabinetQuickRuleOverlay.Reset();
            XenoEnergistics.UI.XeFloorCollectorOverlay.Reset();
            XenoEnergistics.UI.XeDockTransferOverlay.Reset();
            XenoEnergistics.UI.XeDragDropBridge.Clear();
            XenoEnergistics.Rendering.XeCabinetLocatorOverlay.Clear();
            XenoEnergistics.Rendering.XeDisplayChrome.Reset();
            XenoEnergistics.Net.ClientMessenger.ClearCaches();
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
#if CLIENT
            // Singleplayer Pause / Map tab / Settings / Console / Focus-Lost / Slideshow freezes
            // Screen.Selected.Update and Entity.Spawner.Update while still firing PluginOnPostUpdateDelegate at 60Hz.
            // Keep IsActiveGameplayContext() true for read-only HUD/display rendering, but pause all simulation ticks.
            if (GameMain.Instance?.Paused == true) { return; }
#endif

            if (pendingRoundStartInit)
            {
                RunRoundStartInitOnMainThread();
            }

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
            XenoEnergistics.Compat.HomeAndHarborCompat.ClearTransientSaveGuard();
            XenoEnergistics.Compat.HomeAndHarborCompat.Reset();
            XeSessionLifecycle.RunStaticCacheResets();
            XeSessionLifecycle.ClearRegistrations();
        }
    }
}
