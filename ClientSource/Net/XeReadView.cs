#if CLIENT
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.Net
{
    /// <summary>
    /// Unified read-only projection facade over local authority (SP/Host) and synced client caches (ClientOnly).
    /// UI code reads from <see cref="Current"/> instead of branching on <see cref="Authority.IsClientOnly"/>.
    /// </summary>
    public sealed class XeReadView : IXeReadView
    {
        public static IXeReadView Current { get; } = new XeReadView();

        private XeReadView() { }

        public int ProjectionVersion => ClientMessenger.ProjectionVersion;

        public bool IsContainerManaged(ushort cabinetId)
        {
            if (cabinetId == 0) { return false; }
            if (Authority.IsClientOnly)
            {
                return XeServices.Network != null
                    ? XeServices.Network.IsContainerManaged(cabinetId)
                    : ClientMessenger.IsCachedBus(cabinetId);
            }
            return XeServices.Network?.IsContainerManaged(cabinetId) ?? false;
        }

        public bool TryGetBusConfig(ushort busId, out XeBusConfig config)
        {
            config = new XeBusConfig();
            if (busId == 0) { return false; }

            if (Authority.IsClientOnly)
            {
                if (ClientMessenger.TryGetCachedBusConfig(busId, out var cached) && cached.Config != null)
                {
                    config = cached.Config.Clone();
                    return true;
                }
                return false;
            }

            if (XeServices.Network != null &&
                XeServices.Network.TryGetPrimaryHostForContainer(busId, out ushort hostId) &&
                Entity.FindEntityByID(hostId) is Item hostItem &&
                !hostItem.Removed &&
                hostItem.GetComponent<XeControllerComponent>() is { } hostCtrl)
            {
                config = hostCtrl.GetCabinetConfig(busId);
                return true;
            }

            return false;
        }

        public bool TryGetControllerConfig(ushort controllerId, out XeControllerConfig config)
        {
            config = new XeControllerConfig();
            if (controllerId == 0) { return false; }

            if (Authority.IsClientOnly)
            {
                if (ClientMessenger.TryGetCachedControllerConfig(controllerId, out var cached) && cached != null)
                {
                    config = cached.Clone();
                    return true;
                }
            }

            if (Entity.FindEntityByID(controllerId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                config = ctrl.GetConfig();
                return true;
            }

            return false;
        }

        public bool TryGetGridHeader(ushort gridId, out XeNetGridHeader header)
        {
            header = default;
            if (gridId == 0) { return false; }

            if (Authority.IsClientOnly)
            {
                return ClientMessenger.TryGetCachedGridHeader(gridId, out header);
            }

            XeGridSnapshot? grid = null;
            if (XeServices.Network != null)
            {
                var grids = XeServices.Network.GetAllGrids();
                for (int i = 0; i < grids.Count; i++)
                {
                    if (grids[i].GridId == gridId)
                    {
                        grid = grids[i];
                        break;
                    }
                }
            }
            if (grid == null) { return false; }
            header = new XeNetGridHeader
            {
                GridId = grid.GridId,
                Status = grid.Status,
                BandwidthUsed = grid.BandwidthUsed,
                BandwidthMax = grid.BandwidthMax,
                LinkedCabinetCount = grid.LinkedCabinetCount,
                IsDebugMode = grid.IsDebugGrid || XeDebugMode.Enabled
            };
            return true;
        }

        public bool TryGetTerminalPreset(ushort terminalId, out string defaultOpenFilter, out string pinnedFilterIds)
        {
            defaultOpenFilter = string.Empty;
            pinnedFilterIds = string.Empty;
            if (terminalId == 0) { return false; }

            if (Authority.IsClientOnly &&
                ClientMessenger.TryGetCachedTerminalPreset(terminalId, out defaultOpenFilter, out pinnedFilterIds))
            {
                return true;
            }

            if (Entity.FindEntityByID(terminalId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeTerminalComponent>() is { } term)
            {
                defaultOpenFilter = term.DefaultOpenFilter ?? string.Empty;
                pinnedFilterIds = term.PinnedFilterIds ?? string.Empty;
                return true;
            }

            return false;
        }

        public int GetDisplayConfigVersion(ushort panelId)
        {
            if (Authority.IsClientOnly)
            {
                return ClientMessenger.GetDisplayConfigVersion(panelId);
            }
            if (Entity.FindEntityByID(panelId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeDisplayPanelComponent>() is { } panel)
            {
                return panel.ConfigRevision;
            }
            return 0;
        }

        public bool HasAnyOnlineGrid()
        {
            if (Authority.IsClientOnly)
            {
                return ClientMessenger.HasAnyCachedOnlineGrid();
            }
            if (XeServices.Network == null) { return false; }
            var grids = XeServices.Network.GetAllGrids();
            for (int i = 0; i < grids.Count; i++)
            {
                if (grids[i].IsOnline) { return true; }
            }
            return false;
        }

        public XeGridEnergySnapshot GetEnergyPool(int submarineId)
        {
            return XeEnergyPoolService.GetSnapshot(submarineId);
        }
    }
}
#endif
