using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    /// <summary>
    /// Contract tests executed directly against the installed vanilla Barotrauma Content XML and .sub files.
    /// Automatically returns early when running on a machine without Barotrauma installed.
    /// </summary>
    public sealed class VanillaDataContractTests
    {
        private static string? FindBarotraumaContentDir()
        {
            string? envDir = Environment.GetEnvironmentVariable("BAROTRAUMA_DIR");
            var candidates = new[]
            {
                envDir,
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", ".."))
            };
            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(c) && Directory.Exists(Path.Combine(c, "Content", "Items")) && Directory.Exists(Path.Combine(c, "Content", "Submarines")))
                {
                    return Path.Combine(c, "Content");
                }
            }
            return null;
        }

        [Fact]
        public void AutoZoningKnownContainerTagMap_ContainsZeroDeadTokensInVanillaXml()
        {
            string? contentDir = FindBarotraumaContentDir();
            if (contentDir == null) { return; }

            var mapField = typeof(AutoZoningService).GetField("KnownContainerTagMap", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(mapField);
            var map = mapField!.GetValue(null) as Dictionary<string, string[]>;
            Assert.NotNull(map);

            var allIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allCats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var xmlPath in Directory.EnumerateFiles(Path.Combine(contentDir, "Items"), "*.xml", SearchOption.AllDirectories))
            {
                XDocument doc;
                try { doc = XDocument.Load(xmlPath); }
                catch { continue; }
                var root = doc.Root;
                if (root == null) { continue; }
                var nodes = string.Equals(root.Name.LocalName, "Item", StringComparison.OrdinalIgnoreCase)
                    ? new[] { root }
                    : root.Elements();
                foreach (var el in nodes)
                {
                    string id = (el.Attribute("identifier") ?? el.Attribute("Identifier"))?.Value ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(id)) { allIds.Add(id.Trim()); }
                    foreach (var t in ((el.Attribute("tags") ?? el.Attribute("Tags"))?.Value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        allTags.Add(t);
                    }
                    foreach (var c in ((el.Attribute("category") ?? el.Attribute("Category"))?.Value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        allCats.Add(c);
                    }
                }
            }

            var dead = new List<string>();
            foreach (var kv in map!)
            {
                foreach (var tok in kv.Value)
                {
                    if (!allIds.Contains(tok) && !allTags.Contains(tok) && !allCats.Contains(tok))
                    {
                        dead.Add($"{kv.Key}:{tok}");
                    }
                }
            }

            Assert.True(dead.Count == 0, "Dead AutoZoning tokens found: " + string.Join(", ", dead));
        }

        [Fact]
        public void VanillaSubmarines_ToxCabinetsOverrideWithJobCardLocks()
        {
            string? contentDir = FindBarotraumaContentDir();
            if (contentDir == null) { return; }

            int subsWithTox = 0;
            var unlocked = new List<string>();
            foreach (var subPath in Directory.EnumerateFiles(Path.Combine(contentDir, "Submarines"), "*.sub"))
            {
                string xml;
                try
                {
                    using var fs = File.OpenRead(subPath);
                    using var gz = new GZipStream(fs, CompressionMode.Decompress);
                    using var sr = new StreamReader(gz);
                    xml = sr.ReadToEnd();
                }
                catch { continue; }

                if (!xml.Contains("identifier=\"toxcabinet\"", StringComparison.OrdinalIgnoreCase)) { continue; }
                subsWithTox++;
                var doc = XDocument.Parse(xml);
                foreach (var itemEl in doc.Descendants("Item").Where(e => string.Equals((string?)e.Attribute("identifier"), "toxcabinet", StringComparison.OrdinalIgnoreCase)))
                {
                    var req = itemEl.Descendants()
                        .FirstOrDefault(e => string.Equals(e.Name.LocalName, "requireditem", StringComparison.OrdinalIgnoreCase));
                    string reqItems = (string?)req?.Attribute("items") ?? string.Empty;
                    if (!Regex.IsMatch(reqItems, @"\bid_(medic|captain|security|engineer|mechanic)\b", RegexOptions.IgnoreCase))
                    {
                        unlocked.Add($"{Path.GetFileName(subPath)}[{itemEl.Attribute("ID")?.Value}]='{reqItems}'");
                    }
                }
            }

            Assert.True(subsWithTox >= 15, $"Expected >=15 vanilla subs with toxcabinet, found {subsWithTox}");
            Assert.True(unlocked.Count == 0, "Expected all vanilla toxcabinets to carry job ID locks, but found: " + string.Join(", ", unlocked));
        }
    }
}
