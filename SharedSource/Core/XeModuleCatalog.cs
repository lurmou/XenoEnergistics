using System.Collections.Generic;
using Barotrauma;

namespace XenoEnergistics.Core
{
    public enum XeModuleRole
    {
        CoreTier = 0,
        WirelessPower = 1,
        WirelessAp = 2,
        WirelessBridge = 3,
        FloorCollector = 4
    }

    public readonly record struct XeModuleDescriptor(
        Identifier ItemId,
        XeModuleRole Role,
        int CoreTier);

    /// <summary>
    /// Single descriptor catalog for XE Controller Host Bay core chips and expansion modules.
    /// Adding a new module starts here rather than scattering ID fields across controller/linker/UI files.
    /// </summary>
    public static class XeModuleCatalog
    {
        private static readonly XeModuleDescriptor[] AllDescriptors =
        {
            new(XeIds.CoreModule2, XeModuleRole.CoreTier, 2),
            new(XeIds.CoreModule3, XeModuleRole.CoreTier, 3),
            new(XeIds.WirelessPowerModule, XeModuleRole.WirelessPower, 0),
            new(XeIds.WirelessApModule, XeModuleRole.WirelessAp, 0),
            new(XeIds.WirelessBridgeModule, XeModuleRole.WirelessBridge, 0),
            new(XeIds.FloorCollectorModule, XeModuleRole.FloorCollector, 0)
        };

        private static readonly Dictionary<Identifier, XeModuleDescriptor> ById = BuildMap();

        private static Dictionary<Identifier, XeModuleDescriptor> BuildMap()
        {
            var map = new Dictionary<Identifier, XeModuleDescriptor>(AllDescriptors.Length);
            for (int i = 0; i < AllDescriptors.Length; i++)
            {
                map[AllDescriptors[i].ItemId] = AllDescriptors[i];
            }
            return map;
        }

        public static IReadOnlyList<XeModuleDescriptor> All => AllDescriptors;

        public static bool TryGet(Identifier itemId, out XeModuleDescriptor descriptor)
        {
            if (itemId.IsEmpty)
            {
                descriptor = default;
                return false;
            }
            return ById.TryGetValue(itemId, out descriptor);
        }

        public static bool IsModule(Identifier itemId) => !itemId.IsEmpty && ById.ContainsKey(itemId);
    }
}
