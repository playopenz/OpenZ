namespace OpenZ.Sim
{
    internal sealed class AdaptiveMusicSimulation
    {
        readonly AdaptiveMusicActivity activity = new AdaptiveMusicActivity();
        double nextSample;
        internal Team Listener;
        internal AdaptiveMusicTrack Requested { get; private set; }

        internal void Contact(ZWorld world, ZObject source, int id, Team team, ZObject target, bool damage = false)
            => activity.Record(world, source, id, team, target, damage);

        internal void EndTick(ZWorld world)
        {
            if (world.Time < nextSample) return;
            nextSample = world.Time + .25;
            activity.Expire(world.Time);
            Requested = activity.Read(world, Listener);
        }
    }
}
