using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Display
{
    public enum XeDisplaySnapStatus
    {
        None = 0,
        WillMerge = 1,
        NeedsRectCompletion = 2,
        BlockedStandalone = 3,
        BlockedGroupMismatch = 4
    }

    public readonly struct XeDisplayCandidateSlot
    {
        public readonly Vector2 LocalPos;
        public readonly float TileWidth;
        public readonly float TileHeight;
        public readonly int AnchorGroup;
        public readonly bool AnchorStandalone;

        public XeDisplayCandidateSlot(Vector2 localPos, float tileWidth, float tileHeight, int anchorGroup, bool anchorStandalone)
        {
            LocalPos = localPos;
            TileWidth = tileWidth;
            TileHeight = tileHeight;
            AnchorGroup = anchorGroup;
            AnchorStandalone = anchorStandalone;
        }
    }

    public sealed class XeDisplaySnapEvaluation
    {
        public XeDisplaySnapStatus Status { get; init; } = XeDisplaySnapStatus.None;
        public Vector2 SnappedLocalPos { get; init; }
        public int ResultTilesWide { get; init; } = 1;
        public int ResultTilesHigh { get; init; } = 1;
        public float PreviewMinLocalX { get; init; }
        public float PreviewMaxLocalX { get; init; }
        public float PreviewMinLocalY { get; init; }
        public float PreviewMaxLocalY { get; init; }
        public int BlockingNeighborGroup { get; init; }
        public List<Vector2> MissingCornerSlots { get; init; } = new();
    }

    /// <summary>
    /// Deterministic placement-snap and merge-preview solver for 1x1 modular display tiles.
    /// Shared across client DrawHUD overlay and Holdable.GetAttachPosition magnet postfix.
    /// </summary>
    public static class XeDisplaySnapSolver
    {
        public const float DefaultTileSizePx = 72f;
        public const float SnapMagnetRadiusPx = 34f;
        private const float SlotOccupyTolerancePx = 20f;

        public static List<XeDisplayCandidateSlot> ListCandidateSlots(
            IReadOnlyList<XeDisplayTileInput> existingMounted,
            int submarineId,
            float tileWidth = DefaultTileSizePx,
            float tileHeight = DefaultTileSizePx)
        {
            var result = new List<XeDisplayCandidateSlot>();
            if (existingMounted == null || existingMounted.Count == 0 || submarineId == 0)
            {
                return result;
            }

            float stepW = tileWidth > 8f ? tileWidth : DefaultTileSizePx;
            float stepH = tileHeight > 8f ? tileHeight : DefaultTileSizePx;
            Span<Vector2> dirs = stackalloc Vector2[4];

            for (int i = 0; i < existingMounted.Count; i++)
            {
                var tile = existingMounted[i];
                if (tile.SubmarineId != submarineId) { continue; }

                float w = tile.TileWidth > 8f ? tile.TileWidth : stepW;
                float h = tile.TileHeight > 8f ? tile.TileHeight : stepH;

                dirs[0] = new Vector2(tile.WorldX + w, tile.WorldY);
                dirs[1] = new Vector2(tile.WorldX - w, tile.WorldY);
                dirs[2] = new Vector2(tile.WorldX, tile.WorldY + h);
                dirs[3] = new Vector2(tile.WorldX, tile.WorldY - h);

                for (int d = 0; d < 4; d++)
                {
                    Vector2 cand = dirs[d];
                    if (IsOccupied(existingMounted, submarineId, cand.X, cand.Y))
                    {
                        continue;
                    }

                    int dupIdx = -1;
                    for (int k = 0; k < result.Count; k++)
                    {
                        if (Vector2.DistanceSquared(result[k].LocalPos, cand) <= 100f)
                        {
                            dupIdx = k;
                            break;
                        }
                    }

                    var entry = new XeDisplayCandidateSlot(cand, w, h, Math.Clamp(tile.MergeGroup, 0, 3), tile.Standalone);
                    if (dupIdx < 0)
                    {
                        result.Add(entry);
                    }
                    else if (result[dupIdx].AnchorStandalone && !entry.AnchorStandalone)
                    {
                        // Prefer non-standalone neighbor metadata when sharing a gap between two displays
                        result[dupIdx] = entry;
                    }
                }
            }

            return result;
        }

        public static XeDisplaySnapEvaluation EvaluatePlacementSnap(
            IReadOnlyList<XeDisplayTileInput> existingMounted,
            int submarineId,
            Vector2 candidateLocalPos,
            float tileWidth,
            float tileHeight,
            int mergeGroup,
            bool standalone,
            float magnetRadius = SnapMagnetRadiusPx)
        {
            if (existingMounted == null || existingMounted.Count == 0 || submarineId == 0)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = XeDisplaySnapStatus.None,
                    SnappedLocalPos = candidateLocalPos
                };
            }

            float stepW = tileWidth > 8f ? tileWidth : DefaultTileSizePx;
            float stepH = tileHeight > 8f ? tileHeight : DefaultTileSizePx;
            int safeGroup = Math.Clamp(mergeGroup, 0, 3);

            var slots = ListCandidateSlots(existingMounted, submarineId, stepW, stepH);
            if (slots.Count == 0)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = XeDisplaySnapStatus.None,
                    SnappedLocalPos = candidateLocalPos
                };
            }

            // Pick closest slot within magnet radius
            int bestIdx = -1;
            float bestDistSq = magnetRadius * magnetRadius;
            for (int i = 0; i < slots.Count; i++)
            {
                float dSq = Vector2.DistanceSquared(slots[i].LocalPos, candidateLocalPos);
                if (dSq <= bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = XeDisplaySnapStatus.None,
                    SnappedLocalPos = candidateLocalPos
                };
            }

            var chosen = slots[bestIdx];
            Vector2 snapped = chosen.LocalPos;

            if (standalone)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = XeDisplaySnapStatus.BlockedStandalone,
                    SnappedLocalPos = candidateLocalPos
                };
            }

            // Collect all mounted neighbors directly orthogonal to the snapped coordinate
            bool hasMergeableNeighbor = false;
            bool hasStandaloneBlocker = false;
            int mismatchGroup = -1;

            for (int i = 0; i < existingMounted.Count; i++)
            {
                var t = existingMounted[i];
                if (t.SubmarineId != submarineId) { continue; }
                float tw = t.TileWidth > 8f ? t.TileWidth : stepW;
                float th = t.TileHeight > 8f ? t.TileHeight : stepH;
                float dx = Math.Abs(t.WorldX - snapped.X);
                float dy = Math.Abs(t.WorldY - snapped.Y);
                bool horiz = Math.Abs(dx - tw) <= XeDisplayClusterSolver.DefaultSnapTolerancePx && dy <= XeDisplayClusterSolver.DefaultSnapTolerancePx;
                bool vert = Math.Abs(dy - th) <= XeDisplayClusterSolver.DefaultSnapTolerancePx && dx <= XeDisplayClusterSolver.DefaultSnapTolerancePx;
                if (!horiz && !vert) { continue; }

                if (t.Standalone)
                {
                    hasStandaloneBlocker = true;
                    continue;
                }

                int tg = Math.Clamp(t.MergeGroup, 0, 3);
                if (tg != safeGroup)
                {
                    if (mismatchGroup < 0) { mismatchGroup = tg; }
                    continue;
                }

                hasMergeableNeighbor = true;
            }

            if (!hasMergeableNeighbor)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = hasStandaloneBlocker
                        ? XeDisplaySnapStatus.BlockedStandalone
                        : (mismatchGroup >= 0 ? XeDisplaySnapStatus.BlockedGroupMismatch : XeDisplaySnapStatus.None),
                    SnappedLocalPos = candidateLocalPos,
                    BlockingNeighborGroup = mismatchGroup >= 0 ? mismatchGroup : safeGroup
                };
            }

            // Simulate hypothetical cluster formation at the snapped position
            const ushort hypotheticalId = ushort.MaxValue;
            var simulatedInput = new List<XeDisplayTileInput>(existingMounted.Count + 1);
            for (int i = 0; i < existingMounted.Count; i++)
            {
                if (existingMounted[i].SubmarineId == submarineId)
                {
                    simulatedInput.Add(existingMounted[i]);
                }
            }
            simulatedInput.Add(new XeDisplayTileInput
            {
                EntityId = hypotheticalId,
                SubmarineId = submarineId,
                WorldX = snapped.X,
                WorldY = snapped.Y,
                TileWidth = stepW,
                TileHeight = stepH,
                Standalone = false,
                MergeGroup = safeGroup
            });

            var solved = XeDisplayClusterSolver.Solve(simulatedInput);
            XeDisplayCluster? mergedCluster = null;
            for (int i = 0; i < solved.Count; i++)
            {
                var c = solved[i];
                for (int m = 0; m < c.MemberEntityIds.Count; m++)
                {
                    if (c.MemberEntityIds[m] == hypotheticalId)
                    {
                        mergedCluster = c;
                        break;
                    }
                }
                if (mergedCluster != null) { break; }
            }

            // Check connected component bounding box to detect non-rectangular shapes (e.g., L-shape with 3 tiles)
            CollectSameGroupComponentBounds(
                simulatedInput,
                snapped,
                stepW,
                stepH,
                safeGroup,
                out int compTiles,
                out float minX,
                out float maxX,
                out float minY,
                out float maxY,
                out var missingSlots);

            if (mergedCluster != null && missingSlots.Count == 0 && mergedCluster.MemberEntityIds.Count > 1)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = XeDisplaySnapStatus.WillMerge,
                    SnappedLocalPos = snapped,
                    ResultTilesWide = mergedCluster.TilesWide,
                    ResultTilesHigh = mergedCluster.TilesHigh,
                    PreviewMinLocalX = mergedCluster.MinWorldX,
                    PreviewMaxLocalX = mergedCluster.MaxWorldX,
                    PreviewMinLocalY = mergedCluster.MinWorldY,
                    PreviewMaxLocalY = mergedCluster.MaxWorldY
                };
            }

            if (missingSlots.Count > 0 && compTiles >= 2)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = XeDisplaySnapStatus.NeedsRectCompletion,
                    SnappedLocalPos = snapped,
                    ResultTilesWide = mergedCluster?.TilesWide ?? 1,
                    ResultTilesHigh = mergedCluster?.TilesHigh ?? 1,
                    PreviewMinLocalX = mergedCluster?.MinWorldX ?? (snapped.X - stepW * 0.5f),
                    PreviewMaxLocalX = mergedCluster?.MaxWorldX ?? (snapped.X + stepW * 0.5f),
                    PreviewMinLocalY = mergedCluster?.MinWorldY ?? (snapped.Y - stepH * 0.5f),
                    PreviewMaxLocalY = mergedCluster?.MaxWorldY ?? (snapped.Y + stepH * 0.5f),
                    MissingCornerSlots = missingSlots
                };
            }

            if (mergedCluster != null && mergedCluster.MemberEntityIds.Count > 1)
            {
                return new XeDisplaySnapEvaluation
                {
                    Status = XeDisplaySnapStatus.WillMerge,
                    SnappedLocalPos = snapped,
                    ResultTilesWide = mergedCluster.TilesWide,
                    ResultTilesHigh = mergedCluster.TilesHigh,
                    PreviewMinLocalX = mergedCluster.MinWorldX,
                    PreviewMaxLocalX = mergedCluster.MaxWorldX,
                    PreviewMinLocalY = mergedCluster.MinWorldY,
                    PreviewMaxLocalY = mergedCluster.MaxWorldY
                };
            }

            return new XeDisplaySnapEvaluation
            {
                Status = XeDisplaySnapStatus.WillMerge,
                SnappedLocalPos = snapped,
                ResultTilesWide = 1,
                ResultTilesHigh = 1,
                PreviewMinLocalX = snapped.X - stepW * 0.5f,
                PreviewMaxLocalX = snapped.X + stepW * 0.5f,
                PreviewMinLocalY = snapped.Y - stepH * 0.5f,
                PreviewMaxLocalY = snapped.Y + stepH * 0.5f
            };
        }

        private static bool IsOccupied(IReadOnlyList<XeDisplayTileInput> tiles, int subId, float x, float y)
        {
            for (int i = 0; i < tiles.Count; i++)
            {
                var t = tiles[i];
                if (t.SubmarineId != subId) { continue; }
                if (Math.Abs(t.WorldX - x) <= SlotOccupyTolerancePx &&
                    Math.Abs(t.WorldY - y) <= SlotOccupyTolerancePx)
                {
                    return true;
                }
            }
            return false;
        }

        private static void CollectSameGroupComponentBounds(
            List<XeDisplayTileInput> allTiles,
            Vector2 seedPos,
            float stepW,
            float stepH,
            int safeGroup,
            out int count,
            out float minX,
            out float maxX,
            out float minY,
            out float maxY,
            out List<Vector2> missingSlots)
        {
            missingSlots = new List<Vector2>();
            int seedIdx = allTiles.Count - 1;
            var visited = new bool[allTiles.Count];
            var coords = new Dictionary<int, (int C, int R)>();
            var occupied = new Dictionary<(int C, int R), Vector2>();
            var q = new Queue<int>();

            visited[seedIdx] = true;
            coords[seedIdx] = (0, 0);
            occupied[(0, 0)] = new Vector2(allTiles[seedIdx].WorldX, allTiles[seedIdx].WorldY);
            q.Enqueue(seedIdx);

            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                var curTile = allTiles[cur];
                var (cCol, cRow) = coords[cur];

                for (int i = 0; i < allTiles.Count; i++)
                {
                    if (visited[i]) { continue; }
                    var o = allTiles[i];
                    if (o.Standalone || Math.Clamp(o.MergeGroup, 0, 3) != safeGroup) { continue; }

                    float dx = o.WorldX - curTile.WorldX;
                    float dy = o.WorldY - curTile.WorldY;
                    bool horiz = Math.Abs(Math.Abs(dx) - stepW) <= XeDisplayClusterSolver.DefaultSnapTolerancePx && Math.Abs(dy) <= XeDisplayClusterSolver.DefaultSnapTolerancePx;
                    bool vert = Math.Abs(Math.Abs(dy) - stepH) <= XeDisplayClusterSolver.DefaultSnapTolerancePx && Math.Abs(dx) <= XeDisplayClusterSolver.DefaultSnapTolerancePx;
                    if (!horiz && !vert) { continue; }

                    int dC = horiz ? (dx > 0f ? 1 : -1) : 0;
                    int dR = vert ? (dy > 0f ? -1 : 1) : 0;
                    var next = (cCol + dC, cRow + dR);
                    if (occupied.ContainsKey(next)) { continue; }

                    visited[i] = true;
                    coords[i] = next;
                    occupied[next] = new Vector2(o.WorldX, o.WorldY);
                    q.Enqueue(i);
                }
            }

            count = occupied.Count;
            int minC = 0, maxC = 0, minR = 0, maxR = 0;
            minX = seedPos.X - stepW * 0.5f;
            maxX = seedPos.X + stepW * 0.5f;
            minY = seedPos.Y - stepH * 0.5f;
            maxY = seedPos.Y + stepH * 0.5f;

            foreach (var kv in occupied)
            {
                if (kv.Key.C < minC) minC = kv.Key.C;
                if (kv.Key.C > maxC) maxC = kv.Key.C;
                if (kv.Key.R < minR) minR = kv.Key.R;
                if (kv.Key.R > maxR) maxR = kv.Key.R;

                minX = Math.Min(minX, kv.Value.X - stepW * 0.5f);
                maxX = Math.Max(maxX, kv.Value.X + stepW * 0.5f);
                minY = Math.Min(minY, kv.Value.Y - stepH * 0.5f);
                maxY = Math.Max(maxY, kv.Value.Y + stepH * 0.5f);
            }

            int spanW = maxC - minC + 1;
            int spanH = maxR - minR + 1;
            if (spanW * spanH > count && spanW * spanH <= 16)
            {
                for (int r = minR; r <= maxR; r++)
                {
                    for (int c = minC; c <= maxC; c++)
                    {
                        if (!occupied.ContainsKey((c, r)))
                        {
                            float mx = seedPos.X + c * stepW;
                            float my = seedPos.Y - r * stepH;
                            missingSlots.Add(new Vector2(mx, my));
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Interior overlap test used after Barotrauma's Holdable.CanBeAttached check.
        /// Allows flush edge-to-edge placement (even with +/- 1px float/int truncation in WorldRect)
        /// while still blocking stacked panels that genuinely overlap another panel's interior.
        /// </summary>
        public static bool HasInteriorOverlap(
            IReadOnlyList<XeDisplayTileInput> existingMounted,
            int submarineId,
            Vector2 localPos,
            float tileWidth = DefaultTileSizePx,
            float tileHeight = DefaultTileSizePx,
            float edgeTolerancePx = 8f)
        {
            if (existingMounted == null || existingMounted.Count == 0 || submarineId == 0)
            {
                return false;
            }

            float safeTol = Math.Max(0f, edgeTolerancePx);
            for (int i = 0; i < existingMounted.Count; i++)
            {
                var tile = existingMounted[i];
                if (tile.SubmarineId != submarineId) { continue; }

                float w = Math.Max(16f, tile.TileWidth > 4f ? tile.TileWidth : tileWidth);
                float h = Math.Max(16f, tile.TileHeight > 4f ? tile.TileHeight : tileHeight);
                float limitX = Math.Max(4f, (w + Math.Max(16f, tileWidth)) * 0.5f - safeTol);
                float limitY = Math.Max(4f, (h + Math.Max(16f, tileHeight)) * 0.5f - safeTol);

                if (Math.Abs(tile.WorldX - localPos.X) < limitX &&
                    Math.Abs(tile.WorldY - localPos.Y) < limitY)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
