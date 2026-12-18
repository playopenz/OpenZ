using System;

namespace OpenZ
{
    public enum AdaptiveMusicTrack
    {
        Mobilization, Tension, Skirmish, Combat, Battle, TotalWar, FortAttack, FortDefense
    }

    public enum AdaptiveFortThreat { None, Attack, Defense }

    /// <summary>The first qualifying fort probe, in original coordinate units.</summary>
    public readonly struct AdaptiveFortProbe
    {
        public readonly AdaptiveFortThreat Threat;
        public readonly int DistanceSquared;

        public AdaptiveFortProbe(AdaptiveFortThreat threat, int distanceSquared)
        {
            if (distanceSquared < 0) throw new ArgumentOutOfRangeException(nameof(distanceSquared));
            Threat = threat;
            DistanceSquared = distanceSquared;
        }
    }

    public readonly struct AdaptiveMusicRequest
    {
        public readonly int OriginalSection;
        public readonly AdaptiveMusicTrack Track;

        public AdaptiveMusicRequest(int section)
        {
            OriginalSection = section;
            if (section >= 2 && section <= 7) Track = AdaptiveMusicTrack.Mobilization;
            else if (section >= 8 && section <= 17) Track = (AdaptiveMusicTrack)((section - 8) / 2 + 1);
            else if (section == 18 || section == 19) Track = AdaptiveMusicTrack.FortDefense;
            else if (section == 20 || section == 21) Track = AdaptiveMusicTrack.FortAttack;
            else throw new ArgumentOutOfRangeException(nameof(section));
        }
    }

    /// <summary>
    /// WINZ.EXE 0x415f7c controller, independent of audio scheduling and gameplay RNG.
    /// The original state byte is deliberately distinct from the eight authored tracks:
    /// state 7 is shared by ordinary Total War and the offensive fort branch.
    /// </summary>
    public sealed class AdaptiveMusicPolicy
    {
        public byte OriginalState { get; private set; } = 1;
        public int RepeatedStateTicks { get; private set; } = 1700;
        public int ShortGate { get; private set; }
        public bool DefenseWarning { get; private set; }

        public void Reset()
        {
            OriginalState = 1;
            RepeatedStateTicks = 1700;
            ShortGate = 0;
            DefenseWarning = false;
        }

        public AdaptiveMusicRequest? Evaluate(int recentGroups, AdaptiveFortProbe fort,
            Func<int> nextMusicRandom, bool bypass = false, bool musicEnabled = true)
        {
            if (recentGroups < 0) throw new ArgumentOutOfRangeException(nameof(recentGroups));
            if (nextMusicRandom == null) throw new ArgumentNullException(nameof(nextMusicRandom));
            if (bypass) return null;
            if (musicEnabled && ShortGate > 0) { ShortGate--; return null; }

            if (fort.Threat != AdaptiveFortThreat.None)
            {
                byte target = (byte)(fort.Threat == AdaptiveFortThreat.Defense ? 8 : 7);
                DefenseWarning = fort.Threat == AdaptiveFortThreat.Defense;
                if (OriginalState == target)
                {
                    // The successful proximity helpers return squared distance in EAX.
                    // 0x4162e8 jumps to the state store without replacing AL on timeout.
                    return Unchanged((byte)(fort.DistanceSquared & 255), nextMusicRandom);
                }
                if (unchecked((sbyte)OriginalState) < 6)
                    return Ordinary(7, 16, nextMusicRandom);
                OriginalState = target;
                RepeatedStateTicks = 255;
                return Request((target == 7 ? 20 : 18) + (nextMusicRandom() & 1));
            }

            DefenseWarning = false;
            if (recentGroups >= 5) return Ordinary(7, 16, nextMusicRandom);
            if (recentGroups == 3 || unchecked((sbyte)OriginalState) >= 7)
                return Ordinary(4, 12, nextMusicRandom);
            byte desired = (byte)(recentGroups + 1);
            return Ordinary(desired, recentGroups == 0 ? 2 : 6 + recentGroups * 2, nextMusicRandom);
        }

        AdaptiveMusicRequest? Ordinary(byte desired, int firstSection, Func<int> random)
        {
            if (OriginalState == desired) return Unchanged(desired, random);
            OriginalState = desired;
            RepeatedStateTicks = 255;
            int sample = random() & 15;
            return Request(desired == 1 ? CalmSection(sample) : firstSection + (sample & 1));
        }

        AdaptiveMusicRequest? Unchanged(byte accumulatorLow, Func<int> random)
        {
            RepeatedStateTicks--;
            if (RepeatedStateTicks != 0) return null;
            DefenseWarning = false;
            OriginalState = accumulatorLow;
            RepeatedStateTicks = 255;
            return Request(CalmSection(random() & 15));
        }

        static int CalmSection(int sample) => 2 + ((sample & 7) % 6);

        AdaptiveMusicRequest Request(int section)
        {
            ShortGate = 1;
            return new AdaptiveMusicRequest(section);
        }
    }
}
