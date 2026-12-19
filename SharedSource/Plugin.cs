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
            InvokeClientMessenger("Initialize", network);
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
            InvokeClientMessenger("Dispose", null);
#endif
            XeRuntime.Dispose();
            XeHarmonyPatches.Unpatch();
            XeCommandBus.ClearTransports();
            XeDebugMode.Dispose();
            XeServices.Clear();
        }

#if CLIENT
        private static void InvokeClientMessenger(string methodName, IGameNetwork? network)
        {
            var type = typeof(Plugin).Assembly.GetType("XenoEnergistics.Net.ClientMessenger");
            if (type == null) { return; }

            if (network != null)
            {
                var reg = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(IGameNetwork) }, null);
                if (reg != null)
                {
                    reg.Invoke(null, new object[] { network });
                    return;
                }
            }

            var noArg = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            noArg?.Invoke(null, null);
        }
#endif
    }
}
