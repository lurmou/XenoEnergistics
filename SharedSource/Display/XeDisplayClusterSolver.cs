using System;
using System.Collections.Generic;

namespace XenoEnergistics.Display
{
    public readonly struct XeDisplayTileInput
    {
        public ushort EntityId { get; init; }
        public int SubmarineId { get; init; }
        public float WorldX { get; init; }
        public float WorldY { get; init; }
        public float TileWidth { get; init; }
        public float TileHeight { get; init; }
        public bool Standalone { get; init; }
        public int MergeGroup { get; init; }
    }

    public sealed class XeDisplayCluster
    {
        public ushort MasterEntityId { get; init; }
        public int SubmarineId { get; init; }
        public int MergeGroup { get; init; }
        public int TilesWide { get; init; }
        public int TilesHigh { get; init; }
        public int LogicalCols => Math.Max(1, TilesWide);
        public int LogicalRows => Math.Max(1, TilesHigh);
        public float MinWorldX { get; init; }
        public float MaxWorldX { get; init; }
        public float MinWorldY { get; init; }
        public float MaxWorldY { get; init; }
        public float MinRelX { get; init; }
        public float MaxRelX { get; init; }
        public float MinRelY { get; init; }
        public float MaxRelY { get; init; }
        public IReadOnlyList<ushort> MemberEntityIds { get; init; } = Array.Empty<ushort>();
        public IReadOnlyDictionary<ushort, (int TileCol, int TileRow)> TileCoords { get; init; } = new Dictionary<ushort, (int, int)>();
    }

    /// <summary>
    /// Deterministic rectangular wall-screen cluster solver.
    /// Merges adjacent displays of identical (SubmarineId, MergeGroup) within tolerance into maximal solid rectangles.
    /// Non-rectangular components (L-shapes/holes) decompose cleanly into maximal solid rectangles without losing tiles.
    /// </summary>
    public static class XeDisplayClusterSolver
    {
        public const float DefaultSnapTolerancePx = 14f;

        public static List<XeDisplayCluster> Solve(
            IReadOnlyList<XeDisplayTileInput> tiles,
            float snapTolerancePx = DefaultSnapTolerancePx)
        {
            var result = new List<XeDisplayCluster>();
            if (tiles == null || tiles.Count == 0)
            {
                return result;
            }

            float tol = Math.Clamp(snapTolerancePx, 1f, 64f);
            var unique = new List<XeDisplayTileInput>(tiles.Count);
            var seenIds = new HashSet<ushort>();
            for (int i = 0; i < tiles.Count; i++)
            {
                var t = tiles[i];
                if (t.EntityId == 0 || !seenIds.Add(t.EntityId)) { continue; }
                unique.Add(t);
            }
            unique.Sort(static (a, b) => a.EntityId.CompareTo(b.EntityId));

            var buckets = new Dictionary<(int SubId, int Group), List<XeDisplayTileInput>>();
            for (int i = 0; i < unique.Count; i++)
            {
                var t = unique[i];
                if (t.Standalone || t.SubmarineId == 0)
                {
                    result.Add(BuildSingleTileCluster(t));
                    continue;
                }

                var key = (t.SubmarineId, Math.Clamp(t.MergeGroup, 0, 3));
                if (!buckets.TryGetValue(key, out var list))
                {
                    list = new List<XeDisplayTileInput>();
                    buckets[key] = list;
                }
                list.Add(t);
            }

            foreach (var bucket in buckets.Values)
            {
                SolveBucket(bucket, tol, result);
            }

            result.Sort(static (a, b) => a.MasterEntityId.CompareTo(b.MasterEntityId));
            return result;
        }

        private static XeDisplayCluster BuildSingleTileCluster(XeDisplayTileInput t)
        {
            float halfW = Math.Max(8f, t.TileWidth * 0.5f);
            float halfH = Math.Max(8f, t.TileHeight * 0.5f);
            return new XeDisplayCluster
            {
                MasterEntityId = t.EntityId,
                SubmarineId = t.SubmarineId,
                MergeGroup = Math.Clamp(t.MergeGroup, 0, 3),
                TilesWide = 1,
                TilesHigh = 1,
                MinWorldX = t.WorldX - halfW,
                MaxWorldX = t.WorldX + halfW,
                MinWorldY = t.WorldY - halfH,
                MaxWorldY = t.WorldY + halfH,
                MinRelX = -halfW,
                MaxRelX = halfW,
                MinRelY = -halfH,
                MaxRelY = halfH,
                MemberEntityIds = new[] { t.EntityId },
                TileCoords = new Dictionary<ushort, (int, int)> { [t.EntityId] = (0, 0) }
            };
        }

        private static void SolveBucket(
            List<XeDisplayTileInput> group,
            float tol,
            List<XeDisplayCluster> output)
        {
            int n = group.Count;
            if (n == 0) { return; }
            if (n == 1)
            {
                output.Add(BuildSingleTileCluster(group[0]));
                return;
            }

            var visited = new bool[n];
            var queue = new Queue<int>();

            for (int start = 0; start < n; start++)
            {
                if (visited[start]) { continue; }
                visited[start] = true;

                var compIndices = new List<int> { start };
                var coordsByIdx = new Dictionary<int, (int Col, int Row)> { [start] = (0, 0) };
                var occupied = new HashSet<(int Col, int Row)> { (0, 0) };
                queue.Clear();
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    var curTile = group[cur];
                    var (cCol, cRow) = coordsByIdx[cur];
                    float stepW = Math.Max(16f, curTile.TileWidth);
                    float stepH = Math.Max(16f, curTile.TileHeight);

                    for (int cand = 0; cand < n; cand++)
                    {
                        if (visited[cand]) { continue; }
                        var other = group[cand];
                        float dx = other.WorldX - curTile.WorldX;
                        float dy = other.WorldY - curTile.WorldY;

                        int dCol = 0;
                        int dRow = 0;
                        bool isHorizontal = Math.Abs(Math.Abs(dx) - stepW) <= tol && Math.Abs(dy) <= tol;
                        bool isVertical = Math.Abs(Math.Abs(dy) - stepH) <= tol && Math.Abs(dx) <= tol;

                        if (isHorizontal && !isVertical)
                        {
                            dCol = dx > 0f ? 1 : -1;
                        }
                        else if (isVertical && !isHorizontal)
                        {
                            // Barotrauma world Y increases upward; row 0 is the topmost tile.
                            dRow = dy > 0f ? -1 : 1;
                        }
                        else
                        {
                            continue;
                        }

                        var nextCoord = (cCol + dCol, cRow + dRow);
                        if (!occupied.Add(nextCoord))
                        {
                            continue;
                        }

                        visited[cand] = true;
                        coordsByIdx[cand] = nextCoord;
                        compIndices.Add(cand);
                        queue.Enqueue(cand);
                    }
                }

                if (compIndices.Count == 1)
                {
                    output.Add(BuildSingleTileCluster(group[compIndices[0]]));
                    continue;
                }

                // Normalize component coordinates so minCol = 0, minRow = 0
                int minC = int.MaxValue;
                int minR = int.MaxValue;
                foreach (var idx in compIndices)
                {
                    var (c, r) = coordsByIdx[idx];
                    if (c < minC) minC = c;
                    if (r < minR) minR = r;
                }

                var gridMap = new Dictionary<(int Col, int Row), XeDisplayTileInput>(compIndices.Count);
                foreach (var idx in compIndices)
                {
                    var (c, r) = coordsByIdx[idx];
                    gridMap[(c - minC, r - minR)] = group[idx];
                }

                DecomposeIntoSolidRectangles(gridMap, output);
            }
        }

        private static void DecomposeIntoSolidRectangles(
            Dictionary<(int Col, int Row), XeDisplayTileInput> remaining,
            List<XeDisplayCluster> output)
        {
            while (remaining.Count > 0)
            {
                if (remaining.Count == 1)
                {
                    foreach (var single in remaining.Values)
                    {
                        output.Add(BuildSingleTileCluster(single));
                    }
                    remaining.Clear();
                    return;
                }

                int maxC = 0;
                int maxR = 0;
                foreach (var pos in remaining.Keys)
                {
                    if (pos.Col > maxC) maxC = pos.Col;
                    if (pos.Row > maxR) maxR = pos.Row;
                }

                int bestArea = 0;
                int bestMinC = 0;
                int bestMinR = 0;
                int bestW = 1;
                int bestH = 1;
                ushort bestTopLeftId = ushort.MaxValue;

                foreach (var start in remaining.Keys)
                {
                    int maxPossibleW = 0;
                    while (remaining.ContainsKey((start.Col + maxPossibleW, start.Row)))
                    {
                        maxPossibleW++;
                    }

                    int minWidthSeen = maxPossibleW;
                    for (int h = 1; start.Row + h - 1 <= maxR; h++)
                    {
                        int rowRow = start.Row + h - 1;
                        int w = 0;
                        while (w < minWidthSeen && remaining.ContainsKey((start.Col + w, rowRow)))
                        {
                            w++;
                        }
                        if (w == 0) { break; }
                        minWidthSeen = w;

                        int area = minWidthSeen * h;
                        ushort tlId = remaining[start].EntityId;
                        if (area > bestArea || (area == bestArea && tlId < bestTopLeftId))
                        {
                            bestArea = area;
                            bestMinC = start.Col;
                            bestMinR = start.Row;
                            bestW = minWidthSeen;
                            bestH = h;
                            bestTopLeftId = tlId;
                        }
                    }
                }

                if (bestArea <= 1)
                {
                    foreach (var tile in remaining.Values)
                    {
                        output.Add(BuildSingleTileCluster(tile));
                    }
                    remaining.Clear();
                    return;
                }

                var members = new List<ushort>(bestArea);
                var tileCoords = new Dictionary<ushort, (int, int)>(bestArea);
                float minX = float.MaxValue;
                float maxX = float.MinValue;
                float minY = float.MaxValue;
                float maxY = float.MinValue;
                int subId = 0;
                int mergeGroup = 0;
                XeDisplayTileInput masterTile = default;

                for (int r = 0; r < bestH; r++)
                {
                    for (int c = 0; c < bestW; c++)
                    {
                        var key = (bestMinC + c, bestMinR + r);
                        var tile = remaining[key];
                        if (r == 0 && c == 0) { masterTile = tile; }
                        remaining.Remove(key);

                        subId = tile.SubmarineId;
                        mergeGroup = Math.Clamp(tile.MergeGroup, 0, 3);
                        members.Add(tile.EntityId);
                        tileCoords[tile.EntityId] = (c, r);

                        float hw = Math.Max(8f, tile.TileWidth * 0.5f);
                        float hh = Math.Max(8f, tile.TileHeight * 0.5f);
                        minX = Math.Min(minX, tile.WorldX - hw);
                        maxX = Math.Max(maxX, tile.WorldX + hw);
                        minY = Math.Min(minY, tile.WorldY - hh);
                        maxY = Math.Max(maxY, tile.WorldY + hh);
                    }
                }

                output.Add(new XeDisplayCluster
                {
                    MasterEntityId = bestTopLeftId,
                    SubmarineId = subId,
                    MergeGroup = mergeGroup,
                    TilesWide = bestW,
                    TilesHigh = bestH,
                    MinWorldX = minX,
                    MaxWorldX = maxX,
                    MinWorldY = minY,
                    MaxWorldY = maxY,
                    MinRelX = minX - masterTile.WorldX,
                    MaxRelX = maxX - masterTile.WorldX,
                    MinRelY = minY - masterTile.WorldY,
                    MaxRelY = maxY - masterTile.WorldY,
                    MemberEntityIds = members,
                    TileCoords = tileCoords
                });
            }
        }
    }
}
