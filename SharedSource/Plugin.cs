using System;
using System.Reflection;
using Barotrauma.Plugins;
using ELN.Core;
using ELN.Protocol;

namespace ELN
{
    /// <summary>
    /// Barotrauma plugin entry point for Europa Logistics Network (Client and DedicatedServer).
    /// </summary>
    public sealed class Plugin : IBarotraumaPlugin
    {
        private bool disposed;

        public void Init()
        {
            var registrar = PluginServiceProvider.GetService<IItemComponentRegistrar>();
            registrar.RegisterAllItemComponents();

            var network = PluginServiceProvider.GetService<IGameNetwork>();
            network.RegisterNetworkHeaders<ElnNetHeader>();

            var hooks = PluginServiceProvider.GetService<ISimpleHookService>();
            var harmony = PluginServiceProvider.GetService<IHarmonyProvider>();

            try
            {
                ElnDebugMode.Initialize(PluginServiceProvider.GetService<ISettingsService>());
            }
            catch
            {
                ElnDebugMode.Initialize(null);
            }

            ElnRuntime.Initialize(hooks);
            ElnHarmonyPatches.Apply(harmony);

#if SERVER
            ELN.Net.ServerMessenger.Register(network, hooks);
#endif
#if CLIENT
            InvokeClientMessenger("Initialize", network);
#endif

            try
            {
                ElnConsoleCommands.Register(PluginServiceProvider.GetService<IDebugConsole>());
            }
            catch
            {
                // Ignore if console service is unavailable in a stripped test host
            }
        }

        public void OnContentLoaded()
        {
            ElnRuntime.OnContentLoaded();
        }

        public void Dispose()
        {
            if (disposed) { return; }
            disposed = true;

            ElnConsoleCommands.Deregister();
#if SERVER
            ELN.Net.ServerMessenger.Unregister();
#endif
#if CLIENT
            InvokeClientMessenger("Dispose", null);
#endif
            ElnRuntime.Dispose();
            ElnHarmonyPatches.Unpatch();
            ElnCommandBus.ClearTransports();
            ElnDebugMode.Dispose();
            ElnServices.Clear();
        }

#if CLIENT
        private static void InvokeClientMessenger(string methodName, IGameNetwork? network)
        {
            var type = typeof(Plugin).Assembly.GetType("ELN.Net.ClientMessenger");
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
