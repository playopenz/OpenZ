using System;

namespace OpenZ.Sim
{
    /// <summary>
    /// OpenZ deviation DV98 (a squad member left far behind becomes a squad of his own). A robot squad whose member stands farther
    /// than <see cref="SquadSplitPx"/> from every other member of his squad (about one screen at the standard camera) is split:
    /// that member leaves the squad and is a single robot from then on, with his own orders, health and grenades; the others stay one
    /// squad. When the one left alone is the leader, the first member of the others leads them (the hand-over the rules make when a
    /// leader dies). Nothing is created or removed: every count of robots stays the same; the number of squads grows by one.
    /// Checked once a second of game time; at most one split per squad and check. Zod has no such rule (a squad stays one squad
    /// until its members die), so a member that was held back could stretch the squad's frame across the whole map.
    /// Opt in to the old distance split. By default even a distant robot receives its squad's orders.
    /// </summary>
    public sealed partial class ZWorld
    {
        /// <summary>DV98 switch (off = Zod: a squad stays together whatever the distance).</summary>
        public static bool SquadSplitDeviation = false;
        /// <summary>The distance (px, 8 px a metre) to the nearest other member over which a member becomes a squad of his own: 640 px
        /// = 80 m = 40 tiles, about the width of the screen at the standard camera.</summary>
        public static int SquadSplitPx = 640;
        /// <summary>Counter for the checks: squads split in this world.</summary>
        public int SquadSplits;
        double nextSquadSplitCheck;

        void SquadSplitTick()
        {
            if (Time < nextSquadSplitCheck) return;
            nextSquadSplitCheck = Time + 1.0;
            for (int i = 0; i < Objects.Count; i++)
            {
                var l = Objects[i];
                if (l.Kind != ZKind.Robot || l.Leader != null || l.Minions.Count == 0 || l.Destroyed || l.KillAt >= 0) continue;
                var alone = FarMember(l);
                if (alone == null) continue;
                if (SquadSplitDeviation) SplitFromSquad(l, alone);
                else
                {
                    // With only two robots the distance test ties. Keep the leader on course.
                    if (alone == l && l.Minions.Count == 1) alone = l.Minions[0];
                    alone.BeginSquadReturn();
                }
            }
        }

        /// <summary>The member of the squad led by l (l included) whose nearest live squad mate is farther than SquadSplitPx; null = none.
        /// Members that are dead or being removed do not count.</summary>
        ZObject FarMember(ZObject l)
        {
            long lim = (long)SquadSplitPx * SquadSplitPx;
            int live = (l.Destroyed || l.KillAt >= 0) ? 0 : 1;
            foreach (var m in l.Minions) if (m != null && !m.Destroyed && m.KillAt < 0) live++;
            if (live < 2) return null;
            for (int a = -1; a < l.Minions.Count; a++)
            {
                var m = a < 0 ? l : l.Minions[a];
                if (m == null || m.Destroyed || m.KillAt >= 0) continue;
                long best = long.MaxValue;
                for (int b = -1; b < l.Minions.Count; b++)
                {
                    var n = b < 0 ? l : l.Minions[b];
                    if (n == null || n == m || n.Destroyed || n.KillAt >= 0) continue;
                    long dx = m.CenterX - n.CenterX, dy = m.CenterY - n.CenterY, d = dx * dx + dy * dy;
                    if (d < best) best = d;
                }
                if (best != long.MaxValue && best > lim) return m;
            }
            return null;
        }

        /// <summary>m leaves the squad led by l. A minion simply leaves; the leader leaves his squad to its first other member (the
        /// rules' own hand-over on a leader's death, ZWorld.RemoveObjectFromGroup), keeping his own grenades.</summary>
        void SplitFromSquad(ZObject l, ZObject m)
        {
            if (m != l)
            {
                l.Minions.Remove(m); m.Leader = null; m.MemberIndex = 0;
            }
            else
            {
                ZObject nl = null;
                foreach (var x in l.Minions) if (x != null && !x.Destroyed && x.KillAt < 0) { nl = x; break; }
                if (nl == null) return;
                nl.Leader = null;
                foreach (var x in l.Minions) if (x != null && x != nl) { x.Leader = nl; nl.Minions.Add(x); }
                l.Minions.Clear();
            }
            SquadSplits++;
        }
    }

    public partial class ZObject
    {
        internal bool SquadReturning;
        internal ZObject SquadErrand;
        bool OnErrand => SquadErrand != null && Waypoints.Count > 0 &&
            !Waypoints[0].playerGiven && Waypoints[0].refId == SquadErrand.Id &&
            (Waypoints[0].mode == WpMode.Move || Waypoints[0].mode == WpMode.Enter);

        // A change of destination updates the group's route behind the private leg.
        // An explicit stop or another task cancels the detour immediately.
        internal void AfterSquadCommand()
        {
            if (SquadErrand == null && !SquadReturning) return;
            if (Waypoints.Count == 0 || Waypoints[0].mode != WpMode.Move)
            {
                CancelSquadRun();
                return;
            }
            nextRendezvous = 0;
            if (SquadErrand != null && !OnErrand)
            {
                var target = SquadErrand;
                Waypoints.Insert(0, new ZWaypoint { mode = target.Type == "flag" ? WpMode.Move : WpMode.Enter,
                    refId = target.Id, x = target.CenterX, y = target.CenterY, attackTo = true });
                PathReissue();
            }
        }

        internal void CancelSquadRun()
        {
            InitRealMoveSpeed(World.Map);
            SquadReturning = false;
            SquadErrand = rendezvous = null;
        }

        void SquadRunTick(double now)
        {
            if (SquadErrand != null)
            {
                if (OnErrand && !SquadErrand.Destroyed && SquadErrand.KillAt < 0 &&
                    (SquadErrand.Type == "flag" ? SquadErrand.Owner != Owner : SquadErrand.CanBeEntered())) return;
                if (OnErrand) { Waypoints.RemoveAt(0); StopMove(); PathReissue(); }
                SquadErrand = null;
                BeginSquadReturn();
                if (!SquadReturning) CancelSquadRun();
            }
            if (SquadReturning) UpdateSquadReturn(now);
        }
        double nextRendezvous;
        ZObject rendezvous;

        internal void BeginSquadReturn()
        {
            if (SquadErrand != null || SquadReturning || HoldPosition || !CanMove || World.GameOver) return;
            SquadReturning = true;
            nextRendezvous = 0;
        }

        bool OnReturnLeg => SquadReturning && Waypoints.Count > 0 &&
            Waypoints[0].mode == WpMode.Move && Waypoints[0].refId == ZPathing.RefRegroup;

        void UpdateSquadReturn(double now)
        {
            // The leader can be the runner too. Follow a live member of the remaining group.
            var mate = Leader;
            if (mate == null)
                foreach (var m in Minions)
                    if (m != null && !m.Destroyed && m.KillAt < 0 && !m.SquadReturning) { mate = m; break; }
            bool leg = OnReturnLeg;
            if (World.GameOver || mate == null || mate.Destroyed || mate.KillAt >= 0 || mate.Owner != Owner || HoldPosition ||
                Dist(CenterX, CenterY, mate.CenterX, mate.CenterY) <= ZPathing.RegroupDistance)
            {
                if (leg) { Waypoints.RemoveAt(0); StopMove(); PathReissue(); }
                CancelSquadRun();
                if (leg && Leader != null && !Leader.Destroyed && Leader.KillAt < 0 && !Leader.OnReturnLeg && !Leader.OnErrand)
                {
                    Waypoints.Clear();
                    Waypoints.AddRange(Leader.Waypoints);
                }
                return;
            }
            if (!leg && Waypoints.Count > 0 && Waypoints[0].mode != WpMode.Move) return;
            rendezvous = mate;
            if (now < nextRendezvous) return;
            nextRendezvous = now + 0.25;
            if (leg && Dist(Waypoints[0].x, Waypoints[0].y, mate.CenterX, mate.CenterY) < 16) return;
            var goal = ZWaypoint.Move(mate.CenterX, mate.CenterY, false, ZPathing.RefRegroup);
            if (leg) Waypoints[0] = goal;
            else Waypoints.Insert(0, goal);
            PathReissue();
        }

        double SquadRunPace(double plain)
        {
            // WINZ.EXE adds three steps at 18 Hz. The 3x floor and closing margin are gameplay choices.
            double pace = Math.Max(plain + 54, plain * 3);
            if (rendezvous != null && rendezvous.IsMoving && !rendezvous.SquadReturning)
                pace = Math.Max(pace, rendezvous.RealMoveSpeed + plain);
            return Math.Min(216, pace);
        }
    }
}
