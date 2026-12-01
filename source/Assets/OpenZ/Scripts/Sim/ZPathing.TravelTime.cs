using System;
using System.Collections.Generic;

namespace OpenZ.Sim
{
    public sealed partial class ZPathing
    {
        // The reference planner remains available in Zod-exact mode.
        internal bool TravelTimeRouting { get; set; } = true;
        const int RoadTime = 59, GroundTime = 100, WaterTime = 143;
        const int ClearSearchLimit = 4096, BlockedSearchLimit = 8000;
        int[,] roadCounts;
        byte[,] terrainTime;

        internal bool TryTravelTimePath(ZObject unit, bool throughRocks, out List<(int x, int y)> points)
        {
            points = null;
            if (!TravelTimeRouting || !Enabled || unit.IsMinion || unit.Waypoints.Count == 0) return false;
            var order = unit.Waypoints[0];
            if (order.mode != WpMode.Move || !order.IsPlayerMoveOrder || order.directMove) return false;

            int profile = ZRuleProf.Enter(ZRuleProf.Path);
            try
            {
                if (TryGroupTravel(unit, order, out points)) return true;
                return PlanTravelTime(unit, unit.PathTargetX, unit.PathTargetY, throughRocks,
                    W.Path.ForceSearch, true, out points);
            }
            finally
            {
                ZRuleProf.Exit(profile);
            }
        }

        bool PlanTravelTime(ZObject unit, int gx, int gy, bool throughRocks, bool forceSearch,
            bool applyTraffic, out List<(int x, int y)> points)
        {
            points = null;
            var finder = W.Path;
            bool robot = unit.IsRobot;
            int x = unit.CenterX, y = unit.CenterY;
            if (x == gx && y == gy) return !forceSearch;

            bool direct = !forceSearch &&
                finder.DirectPathPossible(unit.LocX + 8, unit.LocY + 8, gx, gy, robot, throughRocks);
            // Rock-clearing orders retain their existing handling when the apparent shortcut crosses a barrier.
            if (direct && throughRocks && !finder.DirectPathPossible(unit.LocX + 8, unit.LocY + 8, gx, gy, robot, false))
                return false;

            EnsureTravelTerrain();
            double directTime = double.PositiveInfinity;
            if (direct)
            {
                double distance = Math.Sqrt((double)(gx - x) * (gx - x) + (double)(gy - y) * (gy - y));
                directTime = TravelLegTime(x, y, gx, gy);
                if (directTime <= distance * RoadTime / 16.0 ||
                    (directTime <= distance * GroundTime / 16.0 && !RoadCanPayForDetour(x, y, gx, gy, directTime)))
                    return true;
            }

            // The graph uses tile anchors. Leave room for the fractional first and last legs in the direct-time bound.
            int timeLimit = direct ? (int)Math.Ceiling(directTime) + 300 : int.MaxValue;
            var route = SearchW(unit, gx, gy, null, out bool found, out _, travelOrder: true,
                timeLimit: timeLimit, expansionLimit: direct ? ClearSearchLimit : BlockedSearchLimit);
            if (!found || route == null) return direct;

            double routeTime = 0;
            int px = x, py = y;
            foreach (var point in route)
            {
                if (!LegClear(px, py, point.x, point.y, robot, false, unit, px == x && py == y)) return direct;
                routeTime += TravelLegTime(px, py, point.x, point.y);
                px = point.x;
                py = point.y;
            }
            if (routeTime >= directTime) return direct;

            points = applyTraffic ? ParkedPath(unit, BridgePath(unit, route)) : route;
            return true;
        }

        internal sealed class GroupTravelRoute
        {
            internal ZObject anchor;
            internal int x, y, version;
            internal double expires;
            internal bool planned;
            internal List<(int x, int y)> points;
            internal readonly Dictionary<bool, bool> compatible =
                new Dictionary<bool, bool>();
        }

        internal static bool GroundRouteUnit(ZObject unit) => unit.CanMove && !unit.IsShuttle &&
            !unit.IsMinion && !unit.Destroyed && unit.KillAt < 0;

        internal static ZObject RepresentativeMoveUnit(IList<ZObject> units, Team owner)
        {
            long x = 0, y = 0;
            int count = 0;
            bool vehicles = false;
            foreach (var unit in units)
            {
                if (!GroundRouteUnit(unit) || unit.Owner != owner) continue;
                x += unit.CenterX;
                y += unit.CenterY;
                count++;
                vehicles |= !unit.IsRobot;
            }
            if (count == 0) return null;

            ZObject best = null;
            double bestDistance = double.PositiveInfinity;
            double centerX = (double)x / count, centerY = (double)y / count;
            foreach (var unit in units)
            {
                if (!GroundRouteUnit(unit) || unit.Owner != owner || (vehicles && unit.IsRobot)) continue;
                double dx = unit.CenterX - centerX, dy = unit.CenterY - centerY;
                double distance = dx * dx + dy * dy;
                if (distance < bestDistance || (distance == bestDistance && unit.Id < best.Id))
                {
                    best = unit;
                    bestDistance = distance;
                }
            }
            return best;
        }

        void AssignGroupTravel(List<ZObject> units, int x, int y)
        {
            if (!TravelTimeRouting || units[0].Waypoints.Count != 1 || !units[0].Waypoints[0].groupMove) return;
            Team owner = units[0].Owner;
            if (units.Exists(unit => unit.Owner != owner || unit.Waypoints.Count != 1 ||
                !unit.Waypoints[0].groupMove || !unit.Waypoints[0].IsPlayerMoveOrder ||
                unit.Waypoints[0].refId != -1 || unit.Waypoints[0].directMove))
                return;
            var anchor = RepresentativeMoveUnit(units, owner);
            if (anchor == null) return;

            var route = new GroupTravelRoute
            {
                anchor = anchor, x = x, y = y, version = W.Path.Version, expires = W.Time + 2
            };
            foreach (var unit in units)
            {
                unit.PS.groupTravel = route;
                unit.PS.groupTravelOrder = unit.Waypoints[0];
            }
        }

        bool TryGroupTravel(ZObject unit, ZWaypoint order, out List<(int x, int y)> points)
        {
            points = null;
            var group = unit.PS.groupTravel;
            unit.PS.groupTravel = null;
            if (group == null || group.anchor.Owner != unit.Owner || group.version != W.Path.Version ||
                group.expires < W.Time || !unit.PS.groupTravelOrder.Equals(order))
                return false;
            int dx = unit.CenterX - group.anchor.CenterX, dy = unit.CenterY - group.anchor.CenterY;
            const int MaxJoinDistance = 8 * 16;
            if ((long)dx * dx + (long)dy * dy > MaxJoinDistance * MaxJoinDistance) return false;

            if (!group.planned)
            {
                group.planned = true;
                if (GroundRouteUnit(group.anchor) &&
                    PlanTravelTime(group.anchor, group.x, group.y, false, false, false, out var route))
                    group.points = route ?? new List<(int x, int y)> { (group.x, group.y) };
            }
            if (group.points == null) return false;

            int gx = unit.PathTargetX, gy = unit.PathTargetY;
            int px = unit.CenterX, py = unit.CenterY;
            var first = group.points[0];
            var last = group.points[group.points.Count - 1];
            if (!LegClear(px, py, first.x, first.y, unit.IsRobot, false, unit, false) ||
                !LegClear(last.x, last.y, gx, gy, unit.IsRobot, false, unit, false)) return false;
            if (unit.IsRobot != group.anchor.IsRobot)
            {
                bool footprint = unit.IsRobot;
                if (!group.compatible.TryGetValue(footprint, out bool compatible))
                {
                    compatible = true;
                    px = first.x;
                    py = first.y;
                    foreach (var point in group.points)
                    {
                        if (!LegClear(px, py, point.x, point.y, unit.IsRobot, false, unit, false))
                        {
                            compatible = false;
                            break;
                        }
                        px = point.x;
                        py = point.y;
                    }
                    group.compatible.Add(footprint, compatible);
                }
                if (!compatible) return false;
            }

            var joined = new List<(int x, int y)>(group.points);
            if (last.x != gx || last.y != gy) joined.Add((gx, gy));
            points = ParkedPath(unit, BridgePath(unit, joined));
            return true;
        }

        internal MovePreview BeginMovePreview(ZObject unit, int gx, int gy)
        {
            if (!Enabled || !TravelTimeRouting || !GroundRouteUnit(unit)) return null;
            EnsureTravelTerrain();
            return new MovePreview(this, unit, gx, gy);
        }

        internal sealed class MovePreview
        {
            readonly ZPathing pathing;
            readonly ZObject unit;
            readonly bool robot, direct;
            readonly int gx, gy, goalX, goalY, start, width;
            readonly double directTime = double.PositiveInfinity;
            readonly SortedSet<(int estimate, int node, int cost)> open = new SortedSet<(int, int, int)>();
            readonly Dictionary<int, (int cost, int parent)> visited = new Dictionary<int, (int, int)>();
            int expanded;

            internal readonly int X, Y, Version;
            internal List<(int x, int y)> Points { get; private set; }
            internal bool Finished { get; private set; }

            internal MovePreview(ZPathing pathing, ZObject unit, int gx, int gy)
            {
                this.pathing = pathing;
                this.unit = unit;
                this.gx = gx;
                this.gy = gy;
                X = unit.CenterX;
                Y = unit.CenterY;
                robot = unit.IsRobot;
                var pf = pathing.W.Path;
                Version = pf.Version;
                width = pf.W;
                direct = pathing.LegClear(X, Y, gx, gy, robot, false, unit, false);
                if (direct)
                {
                    directTime = pathing.TravelLegTime(X, Y, gx, gy);
                    double dx = gx - X, dy = gy - Y;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    if (directTime <= distance * RoadTime / 16.0 ||
                        (directTime <= distance * GroundTime / 16.0 && !pathing.RoadCanPayForDetour(X, Y, gx, gy, directTime)))
                    {
                        FinishDirect();
                        return;
                    }
                }

                var (sx, sy) = ZReach.FootTile(unit.LocX, unit.LocY);
                (goalX, goalY) = ZReach.FootTileAt(gx, gy, robot);
                if (!pf.StepOk(sx, sy, sx, sy, robot, false) || !pf.TileOnMap(goalX, goalY))
                {
                    FinishDirect();
                    return;
                }
                start = sy * width + sx;
                open.Add((pathing.TravelHeuristic(sx, sy, goalX, goalY), start, 0));
                visited.Add(start, (0, -1));
            }

            internal void Advance()
            {
                if (Finished) return;
                var pf = pathing.W.Path;
                if (pf.Version != Version || !GroundRouteUnit(unit)) { Finished = true; return; }
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                long budget = System.Diagnostics.Stopwatch.Frequency / 2500;
                int limit = direct ? ClearSearchLimit : BlockedSearchLimit;
                for (int step = 0; step < 128; step++)
                {
                    if (step > 0 && step % 8 == 0 &&
                        System.Diagnostics.Stopwatch.GetTimestamp() - started >= budget) return;
                    if (open.Count == 0 || expanded >= limit) { FinishDirect(); return; }
                    var entry = open.Min;
                    open.Remove(entry);
                    if (entry.cost != visited[entry.node].cost) continue;
                    expanded++;
                    int x = entry.node % width, y = entry.node / width;
                    if (x == goalX && y == goalY) { FinishRoute(entry.node); return; }

                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = x + dx, ny = y + dy;
                            if (!pf.StepOk(x, y, nx, ny, robot, false)) continue;
                            int next = ny * width + nx;
                            int cost = entry.cost + pathing.TravelStepTime(x, y, nx, ny, robot);
                            if (visited.TryGetValue(next, out var previous) && previous.cost <= cost) continue;
                            int estimate = cost + pathing.TravelHeuristic(nx, ny, goalX, goalY);
                            if (estimate >= directTime + 300) continue;
                            visited[next] = (cost, entry.node);
                            open.Add((estimate, next, cost));
                        }
                }
            }

            void FinishDirect()
            {
                Finished = true;
                if (direct) Points = new List<(int, int)> { (gx, gy) };
            }

            void FinishRoute(int goal)
            {
                var tiles = new List<int>();
                for (int node = goal; node != start; node = visited[node].parent) tiles.Add(node);
                var points = new List<(int x, int y)>();
                for (int i = tiles.Count - 1; i >= 0; i--)
                {
                    int node = tiles[i];
                    if (i > 0 && i < tiles.Count - 1 && tiles[i + 1] + tiles[i - 1] == 2 * node) continue;
                    points.Add(ZReach.FootCentre(node % width, node / width, robot));
                }
                points.Add((gx, gy));

                int x = X, y = Y;
                double cost = 0;
                foreach (var point in points)
                {
                    if (!pathing.LegClear(x, y, point.x, point.y, robot, false, unit, false))
                    {
                        FinishDirect();
                        return;
                    }
                    cost += pathing.TravelLegTime(x, y, point.x, point.y);
                    x = point.x;
                    y = point.y;
                }
                if (cost >= directTime) { FinishDirect(); return; }
                Points = points;
                Finished = true;
            }
        }

        void EnsureTravelTerrain()
        {
            if (terrainTime != null) return;
            int width = W.Map.width, height = W.Map.height;
            terrainTime = new byte[width, height];
            roadCounts = new int[width + 1, height + 1];
            for (int y = 0; y < height; y++)
            {
                int rowRoads = 0;
                for (int x = 0; x < width; x++)
                {
                    var terrain = W.Map.ClassAt(x, y);
                    if (terrain == ZClass.Road) rowRoads++;
                    terrainTime[x, y] = (byte)(terrain == ZClass.Road ? RoadTime : terrain == ZClass.Water ? WaterTime : GroundTime);
                    roadCounts[x + 1, y + 1] = roadCounts[x + 1, y] + rowRoads;
                }
            }
        }

        bool RoadCanPayForDetour(int x, int y, int gx, int gy, double directTime)
        {
            // Any faster route fits in the ellipse whose foci are the endpoints and whose length assumes all-road speed.
            double length = directTime * 16.0 / RoadTime;
            double dx = gx - x, dy = gy - y;
            double rangeX = Math.Sqrt(Math.Max(0, length * length - dy * dy)) / 2;
            double rangeY = Math.Sqrt(Math.Max(0, length * length - dx * dx)) / 2;
            double midX = (x + gx) / 2.0, midY = (y + gy) / 2.0;
            int left = Math.Clamp((int)Math.Floor((midX - rangeX) / 16), 0, W.Map.width);
            int right = Math.Clamp((int)Math.Floor((midX + rangeX) / 16) + 1, 0, W.Map.width);
            int top = Math.Clamp((int)Math.Floor((midY - rangeY) / 16), 0, W.Map.height);
            int bottom = Math.Clamp((int)Math.Floor((midY + rangeY) / 16) + 1, 0, W.Map.height);
            return roadCounts[right, bottom] - roadCounts[left, bottom] - roadCounts[right, top] + roadCounts[left, top] > 0;
        }

        double TravelLegTime(int x, int y, int gx, int gy)
        {
            double dx = gx - x, dy = gy - y, distance = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)Math.Ceiling(distance / 4));
            int sum = 0;
            for (int i = 0; i < steps; i++)
            {
                double f = (i + 0.5) / steps;
                int tx = (int)(x + f * dx) >> 4, ty = (int)(y + f * dy) >> 4;
                sum += W.Path.TileOnMap(tx, ty) ? terrainTime[tx, ty] : GroundTime;
            }
            return distance * sum / (16.0 * steps);
        }

        int TravelStepTime(int x, int y, int nx, int ny, bool robot)
        {
            int length = x == nx || y == ny ? 100 : 141;
            if (robot) return length * (terrainTime[x, y] + terrainTime[nx, ny]) / 200;
            return length * terrainTime[Math.Min(x, nx) + 1, Math.Min(y, ny) + 1] / 100;
        }

        int TravelHeuristic(int x, int y, int gx, int gy)
        {
            int dx = Math.Abs(x - gx), dy = Math.Abs(y - gy);
            return roadCounts[W.Map.width, W.Map.height] == 0
                ? GroundTime * Math.Max(dx, dy) + 41 * Math.Min(dx, dy)
                : RoadTime * Math.Max(dx, dy) + 24 * Math.Min(dx, dy);
        }
    }
}
