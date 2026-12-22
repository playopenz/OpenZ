using System;
using System.Collections.Generic;

namespace OpenZ.Sim
{
    /// <summary>Recent hostile contacts, assessed from each listening team's perspective.</summary>
    internal sealed class AdaptiveMusicActivity
    {
        const double ContactSeconds = 2.75;
        const double FortSeconds = 4;
        const double ConsecutiveFightSeconds = 3.75;
        const double RepeatedFireSeconds = .2;
        const int FrontRadius = 208;
        const int LargeFightUnits = 8;
        const int LargeFightGroups = 3;
        const int TankFightUnits = 3;
        const int ApproachRadius = 256;
        const int FlagRadius = 144;

        readonly Dictionary<(int Source, int Target), Contact> contacts = new();
        readonly List<(int Source, int Target)> expired = new();
        readonly List<Front> fronts = new();
        readonly VehicleFight[] lastFights = new VehicleFight[9];
        int frontCount;

        readonly struct Contact
        {
            internal readonly ZObject Source, Target;
            internal readonly Team SourceTeam, TargetTeam;
            internal readonly int X, Y;
            internal readonly double Time, LastDamage, FirstShot, LastShot;

            internal Contact(ZObject source, Team sourceTeam, ZObject target, double time,
                double lastDamage, double firstShot, double lastShot)
            {
                Source = source;
                SourceTeam = sourceTeam;
                Target = target;
                TargetTeam = target.Owner;
                X = source == null || target.IsFort ? target.CenterX : (source.CenterX + target.CenterX) / 2;
                Y = source == null || target.IsFort ? target.CenterY : (source.CenterY + target.CenterY) / 2;
                Time = time;
                LastDamage = lastDamage;
                FirstShot = firstShot;
                LastShot = lastShot;
            }
        }

        sealed class Front
        {
            internal readonly HashSet<int> Units = new();
            internal readonly HashSet<int> Groups = new();
            internal readonly HashSet<int> Tanks = new();
            internal int X, Y;
            internal bool PlayerVehicle;

            internal void Reset(int x, int y)
            {
                Units.Clear();
                Groups.Clear();
                Tanks.Clear();
                X = x;
                Y = y;
                PlayerVehicle = false;
            }

            internal void Add(ZObject unit, bool known)
            {
                if (!known || unit == null || !unit.IsUnit) return;
                Units.Add(unit.Id);
                Groups.Add((unit.Leader ?? unit).Id);
                if (unit.Kind == ZKind.Vehicle && (unit.Type is "light" or "medium" or "heavy"))
                    Tanks.Add(unit.Id);
            }

            internal void Merge(Front other)
            {
                Units.UnionWith(other.Units);
                Groups.UnionWith(other.Groups);
                Tanks.UnionWith(other.Tanks);
                PlayerVehicle |= other.PlayerVehicle;
            }
        }

        struct VehicleFight
        {
            internal double LastActive, PeakUntil;
            internal int Opponent;
            internal bool Active, Seen;
        }

        internal static bool ActiveUnit(ZObject unit) =>
            unit.IsUnit && unit.Owner != Team.Neutral && !unit.Destroyed && unit.KillAt < 0;

        internal void Record(ZWorld world, ZObject source, int sourceId, Team sourceTeam, ZObject target, bool damage)
        {
            if (sourceTeam == Team.Neutral || target == null || target.Owner == Team.Neutral ||
                !(target.IsUnit || target.IsFort) || (sourceTeam == target.Owner)) return;
            var key = (sourceId, target.Id);
            double lastDamage = damage ? world.Time : double.NegativeInfinity;
            double firstShot = world.Time;
            double lastShot = damage ? double.NegativeInfinity : world.Time;
            if (contacts.TryGetValue(key, out var previous) &&
                previous.SourceTeam == sourceTeam && previous.TargetTeam == target.Owner)
            {
                if (!damage) lastDamage = previous.LastDamage;
                if (world.Time - previous.LastShot < ContactSeconds)
                {
                    firstShot = previous.FirstShot;
                    if (damage) lastShot = previous.LastShot;
                }
            }
            contacts[key] = new Contact(source, sourceTeam, target, world.Time, lastDamage, firstShot, lastShot);
        }

        internal void Expire(double now)
        {
            expired.Clear();
            foreach (var pair in contacts)
            {
                var contact = pair.Value;
                if (now - contact.Time >= (contact.Target.IsFort ? FortSeconds : ContactSeconds)) expired.Add(pair.Key);
            }
            foreach (var key in expired) contacts.Remove(key);
        }

        Front FrontAt(int x, int y, int source, int target)
        {
            Front joined = null;
            int nearby = -1;
            for (int i = 0; i < frontCount; i++)
            {
                var front = fronts[i];
                if (front.Units.Contains(source) || front.Units.Contains(target))
                {
                    if (joined == null) joined = front;
                    else
                    {
                        joined.Merge(front);
                        fronts[i] = fronts[--frontCount];
                        fronts[frontCount] = front;
                        nearby = -1;
                        i--;
                    }
                    continue;
                }
                int dx = x - front.X, dy = y - front.Y;
                if (nearby < 0 && dx * dx + dy * dy <= FrontRadius * FrontRadius) nearby = i;
            }
            if (joined != null) return joined;
            if (nearby >= 0) return fronts[nearby];
            if (frontCount == fronts.Count) fronts.Add(new Front());
            var next = fronts[frontCount++];
            next.Reset(x, y);
            return next;
        }

        internal AdaptiveMusicTrack Read(ZWorld world, Team team)
        {
            frontCount = 0;
            bool fortAttack = false, fortDefense = false;
            int vehicleOpponent = -1;
            double latestVehicleContact = double.NegativeInfinity;
            foreach (var contact in contacts.Values)
            {
                bool sourceAlly = (team == contact.SourceTeam);
                bool targetAlly = (team == contact.TargetTeam);
                if (sourceAlly == targetAlly) continue;
                bool sourceKnown = sourceAlly || contact.Source != null;
                bool targetKnown = true;
                double observedAt = sourceKnown ? contact.Time : contact.LastDamage;
                if (world.Time - observedAt >= (contact.Target.IsFort ? FortSeconds : ContactSeconds)) continue;
                if (contact.Target.IsFort)
                {
                    if (targetAlly) fortDefense = true;
                    else if (targetKnown) fortAttack = true;
                    continue;
                }
                if (!targetKnown && sourceAlly) continue;

                bool underFire = world.Time - contact.LastDamage < ContactSeconds || sourceKnown &&
                    (contact.Source?.Kind == ZKind.Vehicle || contact.LastShot - contact.FirstShot >= RepeatedFireSeconds);
                bool playerVehicle = contact.SourceTeam == team && contact.Source?.Kind == ZKind.Vehicle ||
                    contact.TargetTeam == team && contact.Target.Kind == ZKind.Vehicle && underFire;
                // An incoming hit is observable. A hidden shooter contributes no identity,
                // position, tank count or distinct front of its own.
                int x = sourceKnown ? contact.X : contact.Target.CenterX;
                int y = sourceKnown ? contact.Y : contact.Target.CenterY;
                int source = sourceKnown ? contact.Source?.Id ?? -1 : -1;
                var front = FrontAt(x, y, source, contact.Target.Id);
                front.Add(contact.Source, sourceKnown);
                front.Add(contact.Target, targetKnown);
                front.PlayerVehicle |= playerVehicle;
                if (playerVehicle && observedAt > latestVehicleContact)
                {
                    latestVehicleContact = observedAt;
                    vehicleOpponent = sourceAlly ? contact.Target.Id : source;
                }
            }

            int vehicleFronts = 0;
            bool majorFight = false;
            for (int i = 0; i < frontCount; i++)
            {
                var front = fronts[i];
                if (front.PlayerVehicle) vehicleFronts++;
                majorFight |= front.Units.Count >= LargeFightUnits && front.Groups.Count >= LargeFightGroups ||
                    front.PlayerVehicle && front.Tanks.Count >= TankFightUnits;
            }
            bool consecutive = UpdateVehicleFight(team, world.Time, vehicleFronts > 0, vehicleOpponent, latestVehicleContact);
            if (fortDefense) return AdaptiveMusicTrack.FortDefense;
            if (fortAttack) return AdaptiveMusicTrack.FortAttack;
            if (majorFight || vehicleFronts >= 2 || consecutive) return AdaptiveMusicTrack.TotalWar;
            if (vehicleFronts > 0) return AdaptiveMusicTrack.Battle;
            if (frontCount > 0) return AdaptiveMusicTrack.Combat;
            return Approach(world, team);
        }

        bool UpdateVehicleFight(Team team, double now, bool active, int opponent, double latestContact)
        {
            ref var fight = ref lastFights[(int)team];
            if (active)
            {
                // A fresh opponent after a break marks another engagement. A slow reload
                // against the same target doesn't count as a second fight.
                if (!fight.Active && fight.Seen && opponent >= 0 && opponent != fight.Opponent &&
                    latestContact - fight.LastActive <= ConsecutiveFightSeconds)
                    fight.PeakUntil = latestContact + ContactSeconds;
                fight.Seen = true;
                fight.LastActive = latestContact;
                fight.Opponent = opponent;
            }
            fight.Active = active;
            return active && now < fight.PeakUntil;
        }

        static AdaptiveMusicTrack Approach(ZWorld world, Team team)
        {
            var target = AdaptiveMusicTrack.Mobilization;
            var units = world.Objects;
            foreach (var unit in units)
            {
                if (unit.Owner != team || !ActiveUnit(unit)) continue;
                foreach (var enemy in units)
                {
                    if (!ActiveUnit(enemy) || (team == enemy.Owner)) continue;
                    int dx = enemy.CenterX - unit.CenterX, dy = enemy.CenterY - unit.CenterY;
                    int distance = dx * dx + dy * dy;
                    if (distance > ApproachRadius * ApproachRadius) continue;
                    bool aimed = unit.AttackObject == enemy || enemy.AttackObject == unit ||
                        unit.Waypoints.Count > 0 && unit.Waypoints[0].mode == WpMode.Attack &&
                        unit.Waypoints[0].refId == enemy.Id;
                    bool closing = (unit.Dx - enemy.Dx) * dx + (unit.Dy - enemy.Dy) * dy > 0;
                    if ((!aimed && !closing)) continue;
                    int reach = Math.Min(ApproachRadius, Math.Max(unit.AttackRadius, enemy.AttackRadius) + 32);
                    if (distance <= reach * reach && !world.EngageBarrierBetween(unit.CenterX, unit.CenterY, enemy.CenterX, enemy.CenterY))
                        return AdaptiveMusicTrack.Skirmish;
                    target = AdaptiveMusicTrack.Tension;
                }
            }
            if (target == AdaptiveMusicTrack.Tension) return target;

            foreach (var flag in world.Flags)
            {
                if (flag.Owner != team) continue;
                foreach (var enemy in units)
                {
                    if (!ActiveUnit(enemy) || (team == enemy.Owner)) continue;
                    int dx = flag.CenterX - enemy.CenterX, dy = flag.CenterY - enemy.CenterY;
                    if (dx * dx + dy * dy <= FlagRadius * FlagRadius && enemy.Dx * dx + enemy.Dy * dy > 0) return AdaptiveMusicTrack.Tension;
                }
            }
            return target;
        }
    }
}
