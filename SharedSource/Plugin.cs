using System;
using System.Reflection;
using Barotrauma.Plugins;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;

namespace XenoEnergistics
{
    /// <summary>
    /// Barotrauma plugin entry point for XenoEnergistics (Client and DedicatedServer).
    /// </summary>
    public sealed class Plugin : IBarotraumaPlugin
    {
        private bool disposed;

        public void Init()
        {
            var registrar = PluginServiceProvider.GetService<IItemComponentRegistrar>();
            registrar.RegisterAllItemComponents();

            var network = PluginServiceProvider.GetService<IGameNetwork>();
            network.RegisterNetworkHeaders<XeNetHeader>();

            var hooks = PluginServiceProvider.GetService<ISimpleHookService>();
            var harmony = PluginServiceProvider.GetService<IHarmonyProvider>();

            try
            {
                XeDebugMode.Initialize(PluginServiceProvider.GetService<ISettingsService>());
            }
            catch
            {
                XeDebugMode.Initialize(null);
            }

            XeRuntime.Initialize(hooks);
            XeHarmonyPatches.Apply(harmony);

            try
            {
                PluginServiceProvider.GetService<IAIObjectiveRegistrar>()
                    .RegisterObjectiveFactory(new XenoEnergistics.AI.XeCleanupOrderFactory());
            }
            catch
            {
                // Ignore if objective registrar is unavailable in a stripped test host
            }

#if SERVER
            XenoEnergistics.Net.ServerMessenger.Register(network, hooks);
#endif
#if CLIENT
            XenoEnergistics.Net.ClientMessenger.Initialize(network);
#endif

            try
            {
                XeConsoleCommands.Register(PluginServiceProvider.GetService<IDebugConsole>());
            }
            catch
            {
                // Ignore if console service is unavailable in a stripped test host
            }
        }

        public void OnContentLoaded()
        {
            XeRuntime.OnContentLoaded();
        }

        public void Dispose()
        {
            if (disposed) { return; }
            disposed = true;

            XeConsoleCommands.Deregister();
#if SERVER
            XenoEnergistics.Net.ServerMessenger.Unregister();
#endif
#if CLIENT
            XenoEnergistics.Net.ClientMessenger.Dispose();
#endif
            XeRuntime.Dispose();
            XeHarmonyPatches.Unpatch();
            XeCommandBus.ClearTransports();
            XeDebugMode.Dispose();
            XeServices.Clear();
        }
    }
}
