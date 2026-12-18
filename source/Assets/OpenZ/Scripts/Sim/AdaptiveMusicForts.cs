namespace OpenZ.Sim
{
    /// <summary>WINZ proximity probes, transposed to OpenZ's unit centres and fort origins.</summary>
    internal sealed class AdaptiveMusicForts
    {
        int firstX = 560, firstY = 128, secondX = 560, secondY = 1248;
        bool campaignLocations;

        internal void Prepare(ZWorld world)
        {
            if (campaignLocations) return;
            ZObject first = null, second = null;
            foreach (var o in world.Objects)
            {
                if (!o.IsFort) continue;
                if (first == null || Before(o, first)) { second = first; first = o; }
                else if (second == null || Before(o, second)) second = o;
            }
            // Campaign coordinates are map anchors, not live ownership queries.
            // WINZ 0x450019/0x450086 scans the first then the lower fort anchor.
            if (!campaignLocations && first != null && second != null)
            {
                firstX = first.LocX; firstY = first.LocY;
                secondX = second.LocX; secondY = second.LocY;
                campaignLocations = true;
            }
        }

        static bool Before(ZObject a, ZObject b) => a.LocY < b.LocY || a.LocY == b.LocY && a.LocX < b.LocX;
        static bool Active(ZObject unit) => unit.IsUnit && !unit.Destroyed && unit.Owner != Team.Neutral;
        static bool Near(ZObject unit, int x, int y, out int squared)
        {
            long dx = (long)unit.CenterX - (x + 80), dy = (long)unit.CenterY - (y + 80);
            long distance = dx * dx + dy * dy;
            squared = distance <= 197 * 197 ? (int)distance : 0;
            return distance <= 197 * 197;
        }

        internal AdaptiveFortProbe Read(ZWorld world)
        {
            if (!campaignLocations) return default;
            foreach (var unit in world.Objects)
                if (Active(unit) && unit.Owner == Team.Red && Near(unit, firstX, firstY, out int attack))
                    return new AdaptiveFortProbe(AdaptiveFortThreat.Attack, attack);
            foreach (var unit in world.Objects)
                if (Active(unit) && unit.Owner == Team.Blue && Near(unit, secondX, secondY, out int defense))
                    return new AdaptiveFortProbe(AdaptiveFortThreat.Defense, defense);
            return default;
        }
    }
}
