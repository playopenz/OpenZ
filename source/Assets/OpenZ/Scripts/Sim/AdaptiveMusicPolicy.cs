namespace OpenZ
{
    // The eight levels correspond to the numbered audio files.
    public enum AdaptiveMusicTrack
    {
        Mobilization, Tension, Skirmish, Combat, Battle, TotalWar, FortAttack, FortDefense
    }

    /// <summary>One decision per available musical boundary.</summary>
    internal sealed class AdaptiveMusicPolicy
    {
        int quieterBars;
        AdaptiveMusicTrack previousDemand;

        internal static bool IsFort(AdaptiveMusicTrack track) => track >= AdaptiveMusicTrack.FortAttack;

        internal AdaptiveMusicTrack Next(AdaptiveMusicTrack playing, AdaptiveMusicTrack demand, bool longPhraseEntrance)
        {
            var prior = previousDemand;
            previousDemand = demand;
            if (IsFort(demand))
            {
                quieterBars = 0;
                return longPhraseEntrance ? demand : playing;
            }
            if (IsFort(playing))
            {
                quieterBars = 0;
                // One phrase of aftermath above the remaining pressure, capped at Battle.
                return demand >= AdaptiveMusicTrack.Battle ? demand : demand + 1;
            }
            if (demand >= playing)
            {
                quieterBars = 0;
                if (demand == playing) return playing;
                if (playing == AdaptiveMusicTrack.Mobilization && demand >= AdaptiveMusicTrack.Combat)
                    return AdaptiveMusicTrack.Skirmish;
                // Confirm a vehicle battle across successive reads before leaving Combat.
                if (playing == AdaptiveMusicTrack.Combat && (prior < AdaptiveMusicTrack.Battle || !longPhraseEntrance))
                    return playing;
                return playing + 1;
            }

            // Clear the crest at its phrase boundary. If the vehicle battle has already
            // ended, start the quiet return without another whole phrase at Battle.
            if (playing >= AdaptiveMusicTrack.Battle)
                return demand >= AdaptiveMusicTrack.Battle ? demand : AdaptiveMusicTrack.Combat;
            if (++quieterBars < 2) return playing;
            quieterBars = 0;
            return playing - 1;
        }
    }
}
