using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Network;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Display
{
    /// <summary>
    /// Maintains cached rectangular wall-display clusters for deployed XeDisplayPanelComponent items.
    /// Recomputes automatically when dirty or every 0.75s when panels move (e.g., while wrench-detaching/reattaching).
    /// </summary>
    public static class XeDisplayClusterManager
    {
        private const float FallbackTileW = 72f;
        private const float FallbackTileH = 72f;
        private const float PollIntervalSeconds = 0.75f;

        private static readonly List<XeDisplayCluster> Clusters = new();
        private static readonly Dictionary<ushort, XeDisplayCluster> ClusterByPanelId = new();
        private static readonly Dictionary<ushort, (int SubId, float X, float Y, bool Standalone, int Group)> LastPositions = new();

        private static bool _dirty = true;
        private static float _pollAccum;

        public static event Action? OnClustersRebuilt;

        public static void MarkDirty()
        {
            _dirty = true;
        }

        public static IReadOnlyList<XeDisplayCluster> GetAllClusters()
        {
            EnsureFresh();
            return Clusters;
        }

        public static XeDisplayCluster? GetClusterForPanel(ushort panelId)
        {
            if (panelId == 0) { return null; }
            EnsureFresh();
            return ClusterByPanelId.TryGetValue(panelId, out var c) ? c : null;
        }

        public static ushort ResolveMasterPanelId(ushort panelId)
        {
            var cluster = GetClusterForPanel(panelId);
            return cluster != null ? cluster.MasterEntityId : panelId;
        }

        public static bool IsMasterPanel(ushort panelId)
        {
            var cluster = GetClusterForPanel(panelId);
            return cluster == null || cluster.MasterEntityId == panelId;
        }

        public static List<XeDisplayTileInput> GetMountedTileInputs(int submarineId, ushort excludeEntityId = 0)
        {
            var panels = XeNodeRegistry.GetDisplayPanels();
            var list = new List<XeDisplayTileInput>(panels.Count);
            if (submarineId == 0)
            {
                return list;
            }

            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p == null || p.Removed || p.ID == excludeEntityId) { continue; }
                if ((p.Submarine?.ID ?? 0) != submarineId) { continue; }
                var comp = XeNodeRegistry.GetCachedDisplayPanel(p);
                if (comp == null || !comp.IsMountedFast) { continue; }

                Vector2 pos = p.Position;
                float w = p.RectWidth > 4 ? p.RectWidth : FallbackTileW;
                float h = p.RectHeight > 4 ? p.RectHeight : FallbackTileH;
                list.Add(new XeDisplayTileInput
                {
                    EntityId = p.ID,
                    SubmarineId = submarineId,
                    WorldX = pos.X,
                    WorldY = pos.Y,
                    TileWidth = w,
                    TileHeight = h,
                    Standalone = comp.Standalone,
                    MergeGroup = comp.MergeGroup
                });
            }

            return list;
        }

        public static void Tick(float deltaTime)
        {
            _pollAccum += Math.Max(0f, deltaTime);
            if (_dirty || _pollAccum >= PollIntervalSeconds)
            {
                _pollAccum = 0f;
                if (_dirty || HavePanelsMoved())
                {
                    Rebuild();
                }
            }
        }

        public static void EnsureFresh()
        {
            if (_dirty)
            {
                Rebuild();
            }
        }

        public static bool IsPanelMounted(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return false;
            }
            if (XenoEnergistics.Network.XeNodeRegistry.GetCachedDisplayPanel(item) is { } panelComp)
            {
                return panelComp.IsMountedFast;
            }
            return item.GetComponent<Holdable>() is not { Attachable: true, Attached: false };
        }

        private static bool HavePanelsMoved()
        {
            var panels = XeNodeRegistry.GetDisplayPanels();
            int deployedCount = 0;
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                var comp = XeNodeRegistry.GetCachedDisplayPanel(p);
                if (comp != null ? !comp.IsMountedFast : !IsPanelMounted(p)) { continue; }
                deployedCount++;

                int subId = p.Submarine?.ID ?? 0;
                Vector2 pos = p.Submarine != null ? p.Position : p.WorldPosition;
                bool standalone = comp?.Standalone ?? false;
                int group = comp?.MergeGroup ?? 0;

                if (!LastPositions.TryGetValue(p.ID, out var prev) ||
                    prev.SubId != subId ||
                    prev.Standalone != standalone ||
                    prev.Group != group ||
                    Math.Abs(prev.X - pos.X) > 1f ||
                    Math.Abs(prev.Y - pos.Y) > 1f)
                {
                    return true;
                }
            }

            return deployedCount != LastPositions.Count;
        }

        private static void Rebuild()
        {
            _dirty = false;
            Clusters.Clear();
            ClusterByPanelId.Clear();
            LastPositions.Clear();

            var panels = XeNodeRegistry.GetDisplayPanels();
            var inputs = new List<XeDisplayTileInput>(panels.Count);

            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                var comp = XeNodeRegistry.GetCachedDisplayPanel(p);
                if (comp == null || !comp.IsMountedFast) { continue; }

                int subId = p.Submarine?.ID ?? 0;
                Vector2 pos = p.Submarine != null ? p.Position : p.WorldPosition;
                float w = p.RectWidth > 4 ? p.RectWidth : FallbackTileW;
                float h = p.RectHeight > 4 ? p.RectHeight : FallbackTileH;

                LastPositions[p.ID] = (subId, pos.X, pos.Y, comp.Standalone, comp.MergeGroup);
                inputs.Add(new XeDisplayTileInput
                {
                    EntityId = p.ID,
                    SubmarineId = subId,
                    WorldX = pos.X,
                    WorldY = pos.Y,
                    TileWidth = w,
                    TileHeight = h,
                    Standalone = comp.Standalone,
                    MergeGroup = comp.MergeGroup
                });
            }

            var solved = XeDisplayClusterSolver.Solve(inputs);
            for (int i = 0; i < solved.Count; i++)
            {
                var cluster = solved[i];
                Clusters.Add(cluster);
                for (int m = 0; m < cluster.MemberEntityIds.Count; m++)
                {
                    ClusterByPanelId[cluster.MemberEntityIds[m]] = cluster;
                }
            }

            OnClustersRebuilt?.Invoke();
        }

        public static void Reset()
        {
            Clusters.Clear();
            ClusterByPanelId.Clear();
            LastPositions.Clear();
            _dirty = true;
            _pollAccum = 0f;
            OnClustersRebuilt = null;
        }
    }
}
