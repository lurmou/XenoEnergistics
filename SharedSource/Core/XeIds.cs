using Barotrauma;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Single source of truth for all XenoEnergistics prefab identifiers.
    /// Avoid scattering raw "xe_*" string literals across services and components.
    /// </summary>
    public static class XeIds
    {
        public static readonly Identifier Controller = new("xe_controller");
        public static readonly Identifier Terminal = new("xe_terminal");
        public static readonly Identifier WirelessTerminal = new("xe_wireless_terminal");
        public static readonly Identifier AccessPanel = new("xe_access_panel");
        public static readonly Identifier Drive = new("xe_drive");
        public static readonly Identifier AutoAssembler = new("xe_auto_assembler");
        public static readonly Identifier DisplayPanel = new("xe_display_panel");
        public static readonly Identifier Linker = new("xe_linker");
        public static readonly Identifier Relocator = new("xe_relocator");
        public static readonly Identifier PackedFixture = new("xe_packed_fixture");

        public static readonly Identifier StorageCell = new("xe_storage_cell");
        public static readonly Identifier EnergyCell = new("xe_energy_cell");

        public static readonly Identifier CoreModule2 = new("xe_core_module_2");
        public static readonly Identifier CoreModule3 = new("xe_core_module_3");
        public static readonly Identifier WirelessPowerModule = new("xe_module_wireless_power");
        public static readonly Identifier WirelessApModule = new("xe_module_wireless_ap");
        public static readonly Identifier WirelessBridgeModule = new("xe_module_wireless_bridge");
        public static readonly Identifier FloorCollectorModule = new("xe_module_floor_collector");

        public const string PowerDataPrefix = "xe_data";
    }

    /// <summary>
    /// Single source of truth for shared vanilla and XE tags used across policies and queries.
    /// </summary>
    public static class XeTags
    {
        /// <summary>Vanilla <see cref="Tags.DontTakeItems"/> alias for policy readability.</summary>
        public static readonly Identifier DontTakeItems = Tags.DontTakeItems;
        public static readonly Identifier IgnoredByAI = Tags.IgnoredByAI;
        public static readonly Identifier AllowCleanup = Tags.AllowCleanup;

        public static readonly Identifier IdCard = new("idcard");
        public static readonly Identifier Hidden = new("hidden");
        public static readonly Identifier TurretAmmoSource = new("turretammosource");
        public static readonly Identifier MobileBattery = new("mobilebattery");
        public static readonly Identifier AlienArtifact = new("alienartifact");
        public static readonly Identifier GeneticMaterial = new("geneticmaterial");
        public static readonly Identifier DivingSuit = new("divingsuit");

        public static readonly Identifier XeController = XeIds.Controller;
        public static readonly Identifier XeLinker = XeIds.Linker;
        public static readonly Identifier XeStorageCell = XeIds.StorageCell;
        public static readonly Identifier XeEnergyCell = XeIds.EnergyCell;
        public static readonly Identifier XeWirelessTerminal = XeIds.WirelessTerminal;
    }
}
