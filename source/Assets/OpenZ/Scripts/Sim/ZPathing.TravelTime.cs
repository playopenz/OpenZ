using System;
using System.Collections.Generic;

namespace OpenZ.Sim
{
    public sealed partial class ZPathing
    {
        // The reference planner remains available to automated comparison tests.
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
            if (order.mode != WpMode.Move || !order.playerGiven || order.refId <= RefStepAside) return false;

            int profile = ZRuleProf.Enter(ZRuleProf.Path);
            try
            {
                return PlanTravelTime(unit, throughRocks, out points);
            }
            finally
            {
                ZRuleProf.Exit(profile);
            }
        }

        bool PlanTravelTime(ZObject unit, bool throughRocks, out List<(int x, int y)> points)
        {
            points = null;
            var finder = W.Path;
            bool robot = unit.IsRobot;
            int x = unit.CenterX, y = unit.CenterY, gx = unit.PathTargetX, gy = unit.PathTargetY;
            if (x == gx && y == gy) return !finder.ForceSearch;

            bool direct = !finder.ForceSearch &&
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

            points = ParkedPath(unit, BridgePath(unit, route));
            return true;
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
