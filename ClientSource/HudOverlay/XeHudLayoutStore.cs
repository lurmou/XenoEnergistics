#if CLIENT
using System;
using System.IO;
using XenoEnergistics.Display;

namespace XenoEnergistics.HudOverlay
{
    /// <summary>
    /// Client-local JSON persistence for player HUD canvas layouts.
    /// Stores outside saves and mod installation folders so layouts persist across rounds without touching server state.
    /// </summary>
    public static class XeHudLayoutStore
    {
        private static string? _resolvedPath;

        public static string GetStoragePath()
        {
            if (!string.IsNullOrEmpty(_resolvedPath))
            {
                return _resolvedPath;
            }

            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localApp))
                {
                    string dir = Path.Combine(localApp, "Daedalic Entertainment GmbH", "Barotrauma", "ModSettings");
                    Directory.CreateDirectory(dir);
                    _resolvedPath = Path.Combine(dir, "XenoEnergistics_HudLayout.json");
                    return _resolvedPath;
                }
            }
            catch
            {
                // Fallback below
            }

            string fallbackDir = Path.Combine(Path.GetTempPath(), "XenoEnergistics");
            try
            {
                Directory.CreateDirectory(fallbackDir);
            }
            catch
            {
                // Ignore temp directory creation failures safely
            }
            _resolvedPath = Path.Combine(fallbackDir, "XenoEnergistics_HudLayout.json");
            return _resolvedPath;
        }

        public static XeHudLayoutConfig Load()
        {
            try
            {
                string path = GetStoragePath();
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    if (fi.Length > XeHudLayoutCore.MaxSerializedLength)
                    {
                        return XeHudLayoutCore.CreateDefault();
                    }
                    string json = File.ReadAllText(path);
                    return XeHudLayoutCore.Deserialize(json);
                }
            }
            catch
            {
                // Ignore corrupted/inaccessible file and fall back to default preset
            }

            return XeHudLayoutCore.CreateDefault();
        }

        public static void Save(XeHudLayoutConfig config)
        {
            if (config == null) { return; }
            try
            {
                string path = GetStoragePath();
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = XeHudLayoutCore.Serialize(config);
                string tmpPath = path + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, path, overwrite: true);
            }
            catch
            {
                // Best effort client-local persistence
            }
        }
    }
}
#endif
