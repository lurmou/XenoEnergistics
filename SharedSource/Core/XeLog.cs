using System;
using Barotrauma.Plugins;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Centralized safe logging helper replacing repeated
    /// <c>try { PluginServiceProvider.GetService&lt;IDebugConsole&gt;()?.ThrowError(...); } catch { }</c> blocks.
    /// </summary>
    public static class XeLog
    {
        public static void Error(string message)
        {
            if (string.IsNullOrEmpty(message)) { return; }
            try
            {
                PluginServiceProvider.GetService<IDebugConsole>()?.ThrowError($"[XE] {message}");
            }
            catch
            {
                // xe-ignore: console service may be unavailable during shutdown or headless unit tests
            }
        }

        public static void Error(string context, Exception ex)
        {
            if (ex == null) { return; }
            Error($"{context}: {ex.Message}");
        }

        public static void InvalidData(string context, System.IO.InvalidDataException ex)
        {
            if (ex == null) { return; }
            Error($"{context} rejected malformed/oversized data: {ex.Message}");
        }

        public static void Msg(string message)
        {
            if (string.IsNullOrEmpty(message)) { return; }
            try
            {
                PluginServiceProvider.GetService<IDebugConsole>()?.NewMessage($"[XE] {message}");
            }
            catch
            {
                // xe-ignore: console service may be unavailable during shutdown or headless unit tests
            }
        }
    }
}
