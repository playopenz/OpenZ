using System;
using System.Collections.Generic;

namespace OpenZ.Sim
{
    /// <summary>
    /// Presentation-only bridge from simulation events to the original music activity table.
    /// Does not consume gameplay RNG, change objects, or change simulation state.
    /// </summary>
    internal sealed class AdaptiveMusicSimulation
    {
        readonly Dictionary<ZObject, int> groups = new Dictionary<ZObject, int>();
        readonly HashSet<ZObject> removed = new HashSet<ZObject>();
        readonly AdaptiveMusicActivity activity = new AdaptiveMusicActivity();
        readonly AdaptiveMusicForts forts = new AdaptiveMusicForts();
        readonly AdaptiveMusicPolicy policy = new AdaptiveMusicPolicy();
        readonly Func<int> random;
        internal AdaptiveMusicTrack Requested { get; private set; }
        long evaluatedTicks;
        int nextGroup;
        double nextTick;
        long ReferenceTicks { get; set; }

        internal AdaptiveMusicSimulation(double startTime)
        {
            nextTick = startTime;
            uint seed = 0x6d2b79f5u;
            random = () => { seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5; return (int)(seed & 0x7fffffff); };
        }

        internal void EndTick(ZWorld world)
        {
            if (evaluatedTicks == ReferenceTicks) return;
            forts.Prepare(world);
            var threat = forts.Read(world);
            while (evaluatedTicks < ReferenceTicks)
            {
                var request = policy.Evaluate(activity.Count, threat, random);
                if (request.HasValue) Requested = request.Value.Track;
                evaluatedTicks++;
            }
        }

        int Group(ZObject unit)
        {
            if (unit == null || !unit.IsUnit) return -1;
            var leader = unit.Leader ?? unit;
            if (!groups.TryGetValue(leader, out int key)) groups[leader] = key = nextGroup++;
            return key;
        }

        internal void Acquire(ZObject attacker, ZObject target)
        {
            activity.Refresh(Group(attacker));
            activity.Refresh(Group(target));
        }

        internal void Damage(ZObject victim) => activity.Refresh(Group(victim));

        internal void Revive(ZObject unit) => removed.Remove(unit);

        /// <summary>Called before death processing or group membership mutation.</summary>
        internal void Remove(ZObject unit)
        {
            if (unit == null || !unit.IsUnit || !removed.Add(unit)) return;
            int key = Group(unit);
            var leader = unit.Leader ?? unit;
            int survivors = leader != unit && !leader.Destroyed ? 1 : 0;
            foreach (var member in leader.Minions)
            {
                if (member == unit || member.Destroyed) continue;
                survivors++;
                // A promoted leader must inherit the same activity/suppression record.
                groups[member] = key;
            }
            activity.MemberRemoved(key, unit.Leader != null, survivors);
        }

        internal void Forget(ZObject unit)
        {
            groups.Remove(unit);
            removed.Remove(unit);
            // The activity record deliberately survives deletion until its timer expires.
        }

        /// <summary>Called before simulation events; advances in simulation time, including game speed.</summary>
        internal void BeginTick(double simulationTime)
        {
            if (simulationTime < 0 || double.IsNaN(simulationTime)) return;
            while (simulationTime + 1e-9 >= nextTick)
            {
                activity.BeginReferenceTick();
                ReferenceTicks++;
                nextTick += AdaptiveMusicActivity.ReferenceTickSeconds;
            }
        }
    }
}
