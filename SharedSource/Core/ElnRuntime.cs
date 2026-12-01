using System;
using Barotrauma;
using Barotrauma.Plugins;

namespace ELN.Core
{
    /// <summary>
    /// Coordinates plugin lifecycle hooks, service instantiation, and per-tick flush ordering.
    /// </summary>
    public static class ElnRuntime
    {
        private static ISimpleHookService? hookService;
        private static PluginRoundStartedDelegate? roundStartedHook;
        private static PluginRoundEndedDelegate? roundEndedHook;
        private static PluginOnPostUpdateDelegate? postUpdateHook;
        private static bool initialized;

        public static void Initialize(ISimpleHookService hooks)
        {
            if (initialized) { return; }
            initialized = true;
            hookService = hooks;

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
            EnsureServicesCreated();
        }

        public static void EnsureServicesCreated()
        {
            var asm = typeof(ElnRuntime).Assembly;

            if (ElnServices.Network == null)
            {
                var netType = asm.GetType("ELN.Network.ElnNetworkService");
                if (netType != null && typeof(INetworkService).IsAssignableFrom(netType))
                {
                    ElnServices.Network = Activator.CreateInstance(netType) as INetworkService;
                }
            }

            if (ElnServices.Storage == null)
            {
                var storageType = asm.GetType("ELN.Storage.ElnStorageService");
                if (storageType != null && typeof(IStorageService).IsAssignableFrom(storageType))
                {
                    ElnServices.Storage = Activator.CreateInstance(storageType) as IStorageService;
                }
            }

            if (ElnServices.Automation == null)
            {
                var autoType = asm.GetType("ELN.Automation.ElnAutomationService");
                if (autoType != null && typeof(IAutomationService).IsAssignableFrom(autoType))
                {
                    ElnServices.Automation = Activator.CreateInstance(autoType) as IAutomationService;
                }
            }

#if SERVER
            ELN.Net.ServerMessenger.BindServices();
#endif
        }

        private static void OnRoundStarted(GameSession gameSession)
        {
            EnsureServicesCreated();
            if (Authority.IsServerAuthority)
            {
                ElnServices.Network?.MarkTopologyDirty();
                ELN.Display.ElnDisplayClusterManager.MarkDirty();
                ELN.Display.ElnVanillaDisplayService.HydrateFromControllers();
                ELN.Power.ElnWirelessPowerGridService.HydrateFromControllers();
            }
        }

        private static void OnRoundEnded(GameSession gameSession)
        {
            ELN.AI.ElnAiRequisitionBridge.Reset();
            ELN.Display.ElnVanillaDisplayService.Reset();
            ELN.Display.ElnDisplayTelemetryService.Reset();
            ELN.Display.ElnDisplayClusterManager.Reset();
            ELN.Power.ElnEnergyPoolService.Reset();
            ELN.Power.ElnWirelessPowerGridService.Reset();
            ELN.Power.ElnPowerTrendHistory.Reset();
            ElnServices.Automation?.Reset();
            ElnServices.Storage?.Reset();
            ElnServices.Network?.Reset();
            ELN.Network.ElnNodeRegistry.Clear();
#if CLIENT
            ELN.UI.ElnFabricatorBridge.Reset();
            ELN.UI.ElnWirelessHotkeyController.Reset();
            ELN.UI.ElnVanillaDisplayUiBuilder.ClosePopup();
            var clientMessenger = typeof(ElnRuntime).Assembly.GetType("ELN.Net.ClientMessenger");
            clientMessenger?.GetMethod("ClearCaches", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, Type.EmptyTypes, null)?.Invoke(null, null);
#endif
        }

        private static void OnPostUpdate(float deltaTime)
        {
            if (Authority.IsClientOnly)
            {
                ELN.Power.ElnPowerTrendHistory.Tick(deltaTime);
                ELN.Display.ElnDisplayClusterManager.Tick(deltaTime);
                return;
            }

            if (!Authority.IsServerAuthority) { return; }

            ElnServices.Network?.TickTopology(deltaTime);
            ELN.Power.ElnEnergyPoolService.Tick(deltaTime);
            ELN.Power.ElnPowerTrendHistory.Tick(deltaTime);
            ELN.Display.ElnDisplayClusterManager.Tick(deltaTime);
            ELN.Display.ElnDisplayTelemetryService.Tick(deltaTime);
            ELN.Display.ElnVanillaDisplayService.Tick(deltaTime);
            ElnServices.Storage?.FlushTick(deltaTime);
            ElnServices.Automation?.FlushTick(deltaTime);
        }

        public static void Dispose()
        {
            if (!initialized) { return; }
            initialized = false;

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

            ElnServices.Automation?.Reset();
            ElnServices.Storage?.Reset();
            ElnServices.Network?.Reset();
        }
    }
}
