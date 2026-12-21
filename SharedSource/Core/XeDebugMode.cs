using System;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Manages XE unconditional debug mode, persisted via ISettingsService (ServerAuthority)
    /// and controllable in real time via F3 console commands or Mod Settings UI.
    /// </summary>
    public static class XeDebugMode
    {
        public static readonly Identifier SettingId = "xe_debug_mode".ToIdentifier();

        private static ISettingsService? _settingsService;
        private static BooleanSetting? _debugSetting;
        private static bool _fallbackEnabled;

        public static bool Enabled => _debugSetting?.Value ?? _fallbackEnabled;

        public static event Action<bool>? OnChanged;

        public static void Initialize(ISettingsService? settingsService)
        {
            _settingsService = settingsService;
            if (settingsService == null)
            {
                _debugSetting = null;
                return;
            }

            var label = TextManager.Get("xe.setting.debugmode").Fallback("Debug Mode (Unconditional)");
            var tooltip = TextManager.Get("xe.setting.debugmode.tooltip").Fallback(
                "Bypass power, condition, controller, wiring, bandwidth, range, team, and lock checks; auto-mount submarine storage containers.");

            var setting = new BooleanSetting(SettingId, false, label)
            {
                ToolTip = tooltip,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = static (_, client) =>
                    client == null ||
                    client.Permissions.HasFlag(ClientPermissions.ManageRound) ||
                    client.Permissions.HasFlag(ClientPermissions.ConsoleCommands)
            };

            settingsService.RegisterSetting(setting);
            settingsService.Load();

            _debugSetting = settingsService.RetrieveSetting<BooleanSetting>(SettingId) ?? setting;
            _fallbackEnabled = _debugSetting.Value;
        }

        public static bool SetEnabled(bool enabled)
        {
            bool previous = Enabled;
            _fallbackEnabled = enabled;

            if (_debugSetting != null)
            {
                _debugSetting.Set(enabled);
                _debugSetting.Apply();
                _debugSetting.IsDirty = true;
                _settingsService?.Save();
            }

            if (Authority.IsServerAuthority)
            {
                XeServices.Network?.MarkTopologyDirty();
                XeServices.Network?.FlushTopologyIfDirty();
            }

            if (previous != enabled)
            {
                OnChanged?.Invoke(enabled);
            }

            return enabled;
        }

        public static bool Toggle() => SetEnabled(!Enabled);

        public static void Dispose()
        {
            if (_debugSetting != null)
            {
                // Break plugin-assembly delegate reference before ALC unload (cf. Barotrauma #18640)
                _debugSetting.IsAllowedToSet = null!;
            }
            _settingsService = null;
            _debugSetting = null;
            _fallbackEnabled = false;
            OnChanged = null;
        }
    }
}
