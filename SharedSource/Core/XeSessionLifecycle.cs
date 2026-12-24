using System;
using System.Collections.Generic;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Lightweight round-end reset registry so new caches and overlays never get forgotten
    /// during round teardown or plugin disposal. Core services remain explicitly ordered in XeRuntime.
    /// </summary>
    public static class XeSessionLifecycle
    {
        private readonly record struct ResetEntry(string Name, Action Callback);

        private static readonly List<ResetEntry> RoundResets = new();
        private static readonly HashSet<string> RegisteredNames = new(StringComparer.Ordinal);

        public static void RegisterRoundReset(string name, Action callback)
        {
            if (string.IsNullOrWhiteSpace(name) || callback == null) { return; }
            if (!RegisteredNames.Add(name)) { return; }
            RoundResets.Add(new ResetEntry(name, callback));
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
                    Barotrauma.Plugins.PluginServiceProvider.GetService<Barotrauma.Plugins.IDebugConsole>()?.ThrowError($"[XE] Round reset '{RoundResets[i].Name}' failed: {ex.Message}");
                }
            }
        }

        public static void ClearRegistrations()
        {
            RoundResets.Clear();
            RegisteredNames.Clear();
        }
    }
}
