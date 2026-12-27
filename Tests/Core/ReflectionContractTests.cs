using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using XenoEnergistics.Core;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public class ReflectionContractTests
    {
        [Fact]
        public void VanillaIntegrationBridge_ReflectionBindings_AreValid()
        {
            var errors = XeVanillaIntegrationBridge.ValidateReflectionBindings();
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        }

        private static string ResolveBarotraumaDir()
        {
            string? envDir = Environment.GetEnvironmentVariable("BAROTRAUMA_DIR");
            if (!string.IsNullOrWhiteSpace(envDir))
            {
                return envDir;
            }
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        }

        [Fact]
        public void ClientBarotraumaDll_StoreAndCargoSignatures_Exist()
        {
            string clientDll = Path.Combine(ResolveBarotraumaDir(), "Barotrauma.dll");
            if (!File.Exists(clientDll))
            {
                return;
            }

            using var fs = File.OpenRead(clientDll);
            using var pe = new PEReader(fs);
            var mr = pe.GetMetadataReader();

            static TypeDefinition? FindType(MetadataReader reader, string ns, string name)
            {
                foreach (var handle in reader.TypeDefinitions)
                {
                    var td = reader.GetTypeDefinition(handle);
                    if (reader.GetString(td.Namespace) == ns && reader.GetString(td.Name) == name)
                    {
                        return td;
                    }
                }
                return null;
            }

            var storeType = FindType(mr, "Barotrauma", "Store");
            Assert.True(storeType.HasValue, "Missing Barotrauma.Store in Barotrauma.dll");

            var storeMethods = storeType!.Value.GetMethods()
                .Select(h => mr.GetMethodDefinition(h))
                .ToList();
            var ownedGetter = storeMethods.FirstOrDefault(m => mr.GetString(m.Name) == "get_OwnedItems");
            Assert.True(ownedGetter.Attributes != 0, "Missing Store.get_OwnedItems");
            Assert.False(ownedGetter.Attributes.HasFlag(System.Reflection.MethodAttributes.Static), "Store.get_OwnedItems must be instance");

            var activeGetter = storeMethods.FirstOrDefault(m => mr.GetString(m.Name) == "get_ActiveStore");
            Assert.True(activeGetter.Attributes != 0, "Missing Store.get_ActiveStore");
            Assert.False(activeGetter.Attributes.HasFlag(System.Reflection.MethodAttributes.Static), "Store.get_ActiveStore must be instance");

            var cargoGetter = storeMethods.FirstOrDefault(m => mr.GetString(m.Name) == "get_CargoManager");
            Assert.True(cargoGetter.Attributes != 0, "Missing Store.get_CargoManager");
            Assert.False(cargoGetter.Attributes.HasFlag(System.Reflection.MethodAttributes.Static), "Store.get_CargoManager must be instance");

            Assert.True(storeMethods.Any(m => mr.GetString(m.Name) == "UpdateOwnedItems"), "Missing Store.UpdateOwnedItems");
            Assert.True(storeMethods.Any(m => mr.GetString(m.Name) == "RefreshItemsToSellFromSub"), "Missing Store.RefreshItemsToSellFromSub");
            Assert.True(storeMethods.Any(m => mr.GetString(m.Name) == "BuyItems"), "Missing Store.BuyItems");

            bool hasItemsToSellField = storeType.Value.GetFields()
                .Select(h => mr.GetFieldDefinition(h))
                .Any(f => mr.GetString(f.Name) == "itemsToSellFromSub");
            Assert.True(hasItemsToSellField, "Missing Store.itemsToSellFromSub");

            bool hasDeliveryPromptField = storeType.Value.GetFields()
                .Select(h => mr.GetFieldDefinition(h))
                .Any(f => mr.GetString(f.Name) == "deliveryPrompt");
            Assert.True(hasDeliveryPromptField, "Missing Store.deliveryPrompt");

            var itemQtyHandle = storeType.Value.GetNestedTypes()
                .FirstOrDefault(h => mr.GetString(mr.GetTypeDefinition(h).Name) == "ItemQuantity");
            Assert.False(itemQtyHandle.IsNil, "Missing Store+ItemQuantity");
            var itemQty = mr.GetTypeDefinition(itemQtyHandle);
            var itemQtyMethods = itemQty.GetMethods().Select(h => mr.GetMethodDefinition(h)).ToList();
            Assert.True(itemQtyMethods.Any(m => mr.GetString(m.Name) == ".ctor"), "Missing Store+ItemQuantity .ctor");
            Assert.True(itemQtyMethods.Any(m => mr.GetString(m.Name) == "Add"), "Missing Store+ItemQuantity.Add");

            var cargoType = FindType(mr, "Barotrauma", "CargoManager");
            Assert.True(cargoType.HasValue, "Missing Barotrauma.CargoManager in Barotrauma.dll");
            var soldEntitiesGetter = cargoType!.Value.GetMethods()
                .Select(h => mr.GetMethodDefinition(h))
                .FirstOrDefault(m => mr.GetString(m.Name) == "get_SoldEntities");
            Assert.True(soldEntitiesGetter.Attributes != 0, "Missing CargoManager.get_SoldEntities in Barotrauma.dll");
            Assert.False(soldEntitiesGetter.Attributes.HasFlag(System.Reflection.MethodAttributes.Static), "CargoManager.get_SoldEntities must be instance");

            var cargoMethods = cargoType.Value.GetMethods().Select(h => mr.GetMethodDefinition(h)).ToList();
            Assert.True(cargoMethods.Any(m => mr.GetString(m.Name) == "PurchaseItems"), "Missing CargoManager.PurchaseItems");
            Assert.True(cargoMethods.Any(m => mr.GetString(m.Name) == "DeliverItemsToCharacter"), "Missing CargoManager.DeliverItemsToCharacter");
            Assert.True(cargoMethods.Any(m => mr.GetString(m.Name) == "ItemSpawned"), "Missing CargoManager.ItemSpawned");
        }

        [Fact]
        public void ClientSource_ReflectionTargets_ExistInBarotraumaDll()
        {
            string clientDll = Path.Combine(ResolveBarotraumaDir(), "Barotrauma.dll");
            if (!File.Exists(clientDll))
            {
                return;
            }

            using var fs = File.OpenRead(clientDll);
            using var pe = new PEReader(fs);
            var mr = pe.GetMetadataReader();

            static TypeDefinition? FindType(MetadataReader reader, string ns, string name)
            {
                foreach (var handle in reader.TypeDefinitions)
                {
                    var td = reader.GetTypeDefinition(handle);
                    if (reader.GetString(td.Namespace) == ns && reader.GetString(td.Name) == name)
                    {
                        return td;
                    }
                }
                return null;
            }

            static bool HasField(MetadataReader reader, TypeDefinition td, string fieldName) =>
                td.GetFields().Any(fh => reader.GetString(reader.GetFieldDefinition(fh).Name) == fieldName);

            static bool HasMethod(MetadataReader reader, TypeDefinition td, string methodName) =>
                td.GetMethods().Any(mh => reader.GetString(reader.GetMethodDefinition(mh).Name) == methodName);

            var holdable = FindType(mr, "Barotrauma.Items.Components", "Holdable");
            Assert.True(holdable.HasValue && HasMethod(mr, holdable.Value, "GetAttachPosition"), "Missing Holdable.GetAttachPosition");

            var miniMap = FindType(mr, "Barotrauma.Items.Components", "MiniMap");
            Assert.True(miniMap.HasValue, "Missing MiniMap");
            foreach (var f in new[] { "searchBar", "searchedPrefab", "itemsFoundOnSub", "miniMapFrame", "MiniMapBlips" })
            {
                Assert.True(HasField(mr, miniMap!.Value, f), $"Missing MiniMap.{f}");
            }

            var guiImage = FindType(mr, "Barotrauma", "GUIImage");
            Assert.True(guiImage.HasValue, "Missing GUIImage");
            Assert.True(HasField(mr, guiImage!.Value, "scaleToFit"), "Missing GUIImage.scaleToFit");
            Assert.True(HasMethod(mr, guiImage.Value, "RecalculateScale"), "Missing GUIImage.RecalculateScale");

            var gui = FindType(mr, "Barotrauma", "GUI");
            Assert.True(gui.HasValue && HasMethod(mr, gui!.Value, "RefreshUpdateList"), "Missing GUI.RefreshUpdateList");

            var fabricator = FindType(mr, "Barotrauma.Items.Components", "Fabricator");
            Assert.True(fabricator.HasValue && HasField(mr, fabricator!.Value, "selectedItem"), "Missing Fabricator.selectedItem");
        }

        [Fact]
        public void ClientAndServerHarmonyPatchParameters_MatchBarotraumaDll_AndRegistryIsComplete()
        {
            string baseDir = AppContext.BaseDirectory;
            string clientXeDll = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "bin", "Client", "XenoEnergistics.Client.dll"));
            string serverXeDll = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "bin", "Server", "XenoEnergistics.Server.dll"));
            string baroDir = ResolveBarotraumaDir();
            string clientBaroDll = Path.Combine(baroDir, "Barotrauma.dll");
            string serverBaroDll = Path.Combine(baroDir, "DedicatedServer.dll");
            if (!File.Exists(clientXeDll) || !File.Exists(clientBaroDll))
            {
                return;
            }

            static Dictionary<string, List<string>> LoadMethodParams(string dllPath, string fullTypeName)
            {
                using var fs = File.OpenRead(dllPath);
                using var pe = new PEReader(fs);
                var mr = pe.GetMetadataReader();
                var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var th in mr.TypeDefinitions)
                {
                    var td = mr.GetTypeDefinition(th);
                    string ns = mr.GetString(td.Namespace);
                    string name = mr.GetString(td.Name);
                    string full = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
                    if (!string.Equals(full, fullTypeName, StringComparison.Ordinal)) { continue; }
                    foreach (var mh in td.GetMethods())
                    {
                        var md = mr.GetMethodDefinition(mh);
                        string mName = mr.GetString(md.Name);
                        var pNames = md.GetParameters()
                            .Select(ph => mr.GetParameter(ph))
                            .Where(p => p.SequenceNumber > 0)
                            .OrderBy(p => p.SequenceNumber)
                            .Select(p => mr.GetString(p.Name))
                            .ToList();
                        map[mName] = pNames;
                    }
                    break;
                }
                return map;
            }

            static List<List<string>> LoadTargetOverloadParams(string dllPath, XeHarmonyPatchSpec spec)
            {
                using var fs = File.OpenRead(dllPath);
                using var pe = new PEReader(fs);
                var mr = pe.GetMetadataReader();
                var list = new List<List<string>>();

                static void CollectFromType(MetadataReader reader, TypeDefinition td, XeHarmonyPatchSpec s, List<List<string>> dest)
                {
                    foreach (var mh in td.GetMethods())
                    {
                        var md = reader.GetMethodDefinition(mh);
                        string mName = reader.GetString(md.Name);
                        bool nameMatch = s.TargetMethodNameContains
                            ? mName.Contains(s.TargetMethodName, StringComparison.Ordinal)
                            : string.Equals(mName, s.TargetMethodName, StringComparison.Ordinal);
                        if (!nameMatch) { continue; }
                        var pNames = md.GetParameters()
                            .Select(ph => reader.GetParameter(ph))
                            .Where(p => p.SequenceNumber > 0)
                            .OrderBy(p => p.SequenceNumber)
                            .Select(p => reader.GetString(p.Name))
                            .ToList();
                        if (!s.TargetParamCount.HasValue || pNames.Count == s.TargetParamCount.Value)
                        {
                            dest.Add(pNames);
                        }
                    }
                }

                foreach (var th in mr.TypeDefinitions)
                {
                    var td = mr.GetTypeDefinition(th);
                    string ns = mr.GetString(td.Namespace);
                    string name = mr.GetString(td.Name);
                    string full = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
                    if (!string.Equals(full, spec.TargetTypeName, StringComparison.Ordinal)) { continue; }

                    if (spec.SearchNestedTypes)
                    {
                        foreach (var nth in td.GetNestedTypes())
                        {
                            CollectFromType(mr, mr.GetTypeDefinition(nth), spec, list);
                        }
                    }
                    else
                    {
                        CollectFromType(mr, td, spec, list);
                    }
                    break;
                }
                return list;
            }

            // 1. Collect all Harmony patch handler methods actually compiled into Client & Server DLLs.
            var xePatchMethods = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var owner in new[] { "XeHarmonyPatches", "XeVanillaIntegrationBridge" })
            {
                string fullOwner = "XenoEnergistics.Core." + owner;
                foreach (var kv in LoadMethodParams(clientXeDll, fullOwner))
                {
                    xePatchMethods[$"{owner}.{kv.Key}"] = kv.Value;
                }
                if (File.Exists(serverXeDll))
                {
                    foreach (var kv in LoadMethodParams(serverXeDll, fullOwner))
                    {
                        xePatchMethods.TryAdd($"{owner}.{kv.Key}", kv.Value);
                    }
                }
            }

            var handlerPattern = new Regex(@"^On.+(Prefix|Postfix|Finalizer)$", RegexOptions.Compiled);
            var compiledHandlers = xePatchMethods.Keys
                .Where(k =>
                {
                    int dot = k.IndexOf('.');
                    return dot >= 0 && handlerPattern.IsMatch(k[(dot + 1)..]);
                })
                .ToHashSet(StringComparer.Ordinal);

            var registeredHandlers = XeHarmonyPatchRegistry.AllSpecs
                .Select(s => $"{s.PatchOwnerType}.{s.PatchMethodName}")
                .ToHashSet(StringComparer.Ordinal);

            var errors = new List<string>();

            // 2. Completeness gate: zero unregistered handlers and zero stale registry entries.
            foreach (var missing in compiledHandlers.Except(registeredHandlers).OrderBy(x => x))
            {
                errors.Add($"Unregistered Harmony patch method (add to XeHarmonyPatchRegistry.AllSpecs): {missing}");
            }
            foreach (var stale in registeredHandlers.Except(compiledHandlers).OrderBy(x => x))
            {
                errors.Add($"Stale XeHarmonyPatchRegistry entry (method not found in compiled DLLs): {stale}");
            }

            // 3. Validate every registered patch against Barotrauma.dll (and DedicatedServer.dll for Shared patches).
            foreach (var spec in XeHarmonyPatchRegistry.AllSpecs)
            {
                string patchKey = $"{spec.PatchOwnerType}.{spec.PatchMethodName}";
                if (!xePatchMethods.TryGetValue(patchKey, out var patchParams))
                {
                    continue;
                }

                var injectedParams = patchParams
                    .Where(p => !p.StartsWith("___", StringComparison.Ordinal) &&
                                p is not ("__instance" or "__result" or "__state" or "__args" or "__originalMethod" or "__runOriginal"))
                    .ToList();

                var dllsToCheck = spec.Scope switch
                {
                    XeHarmonyPatchScope.ServerOnly => File.Exists(serverBaroDll)
                        ? new List<string> { serverBaroDll }
                        : new List<string>(),
                    XeHarmonyPatchScope.Shared => File.Exists(serverBaroDll)
                        ? new List<string> { clientBaroDll, serverBaroDll }
                        : new List<string> { clientBaroDll },
                    _ => new List<string> { clientBaroDll }
                };

                foreach (var dllPath in dllsToCheck)
                {
                    var overloads = LoadTargetOverloadParams(dllPath, spec);
                    if (overloads.Count == 0)
                    {
                        errors.Add($"Target not found in {Path.GetFileName(dllPath)} for {patchKey}: {spec.TargetTypeName}.{spec.TargetMethodName} (params={spec.TargetParamCount}, contains={spec.TargetMethodNameContains}, nested={spec.SearchNestedTypes})");
                        continue;
                    }

                    bool anyMatch = overloads.Any(ov => injectedParams.All(ip => ov.Contains(ip, StringComparer.Ordinal)));
                    if (!anyMatch)
                    {
                        string ovText = string.Join(" | ", overloads.Select(ov => "(" + string.Join(", ", ov) + ")"));
                        errors.Add($"Param mismatch in {Path.GetFileName(dllPath)} for {patchKey}: injected=[{string.Join(", ", injectedParams)}] vs {spec.TargetTypeName}.{spec.TargetMethodName} overloads=[{ovText}]");
                    }
                }
            }

            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        }
    }
}
