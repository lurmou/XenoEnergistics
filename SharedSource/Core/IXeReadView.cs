using XenoEnergistics.Power;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Single read-only projection contract consumed by UI layers so views never branch on
    /// <see cref="Authority.IsClientOnly"/> or touch mutable server-side components directly.
    /// </summary>
    public interface IXeReadView
    {
        /// <summary>
        /// Monotonically incremented whenever authoritative synced client projections change.
        /// </summary>
        int ProjectionVersion { get; }

        bool IsContainerManaged(ushort cabinetId);
        bool TryGetBusConfig(ushort busId, out XeBusConfig config);
        bool TryGetControllerConfig(ushort controllerId, out XeControllerConfig config);
        bool TryGetGridHeader(ushort gridId, out XeNetGridHeader header);
        bool TryGetTerminalPreset(ushort terminalId, out string defaultOpenFilter, out string pinnedFilterIds);
        int GetDisplayConfigVersion(ushort panelId);
        bool HasAnyOnlineGrid();
        XeGridEnergySnapshot GetEnergyPool(int submarineId);
    }
}
