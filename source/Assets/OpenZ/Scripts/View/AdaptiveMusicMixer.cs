using System;
using System.Threading;

namespace OpenZ
{
    /// <summary>
    /// Audio-thread mixer for eight equal-length stereo tracks on one musical clock.
    /// Buffers remain owned by the caller and must be immutable during playback.
    /// Render performs no allocation, locks, file access or Unity calls.
    /// </summary>
    public sealed class AdaptiveMusicMixer
    {
        const int LongPhraseBars = 4;
        readonly float[][] tracks;
        readonly int frames, barFrames;
        int fadeFrames;
        readonly AdaptiveMusicPolicy policy = new AdaptiveMusicPolicy();
        int requested, current, previous, fadePosition, phaseOffset;
        long elapsed, nextGate, peakRequestFrame = -1;
        // Optional Desert rhythm prints occupy slots 8 and 9, never network levels.
        readonly bool hasBeds;
        readonly float[] curve = new float[49];
        long entry = -1, exitStart, exitEnd;
        float exitFrom, exitTo;
        bool leaving;

        public long ElapsedFrames => Interlocked.Read(ref elapsed);
        public int CurrentTrack => Volatile.Read(ref current);

        public AdaptiveMusicMixer(float[][] stereoTracks, int barFrames, int fadeFrames, int initialTrack = 0)
        {
            if (stereoTracks == null || (stereoTracks.Length != 8 && stereoTracks.Length != 10))
                throw new ArgumentException("Expected eight mixes and optionally two Fort beds.", nameof(stereoTracks));
            if (stereoTracks[0] == null || stereoTracks[0].Length == 0 || stereoTracks[0].Length % 2 != 0)
                throw new ArgumentException("Invalid stereo buffer.", nameof(stereoTracks));
            frames = stereoTracks[0].Length / 2;
            if (barFrames <= 0 || frames % barFrames != 0 || fadeFrames < 2 || fadeFrames >= barFrames)
                throw new ArgumentOutOfRangeException(nameof(barFrames));
            for (int i = 0; i < stereoTracks.Length; i++)
                if (stereoTracks[i] == null || stereoTracks[i].Length != frames * 2)
                    throw new ArgumentException("Tracks must share one loop length.", nameof(stereoTracks));
            if ((uint)initialTrack >= 8) throw new ArgumentOutOfRangeException(nameof(initialTrack));
            tracks = (float[][])stereoTracks.Clone();
            hasBeds = tracks.Length == 10;
            for (int i = 0; i <= 48; i++) curve[i] = (float)(.47 * (1 - Math.Cos(Math.PI * i / 48)));
            this.barFrames = barFrames;
            this.fadeFrames = fadeFrames;
            requested = current = previous = initialTrack;
            fadePosition = fadeFrames;
        }

        /// <summary>Publish the current battlefield demand. The audio thread owns progression.</summary>
        public void Request(AdaptiveMusicTrack track)
        {
            if ((uint)track >= 8) throw new ArgumentOutOfRangeException(nameof(track));
            if (track == AdaptiveMusicTrack.TotalWar) Interlocked.Exchange(ref peakRequestFrame, ElapsedFrames);
            Volatile.Write(ref requested, (int)track);
        }

        internal static float Crossfade(int frame, int length) =>
            (float)(0.5 - 0.5 * Math.Cos(Math.PI * frame / (length - 1)));

        internal void BeginAfterOpening(int remaining, bool interrupted)
        {
            phaseOffset = (frames - remaining % frames) % frames;
            current = (int)(interrupted ? AdaptiveMusicTrack.Combat : AdaptiveMusicTrack.Mobilization);
            previous = (int)AdaptiveMusicTrack.Mobilization;
            fadePosition = remaining == 0 && interrupted ? 0 : fadeFrames;
            nextGate = barFrames;
        }

        internal void JoinOpeningTail(float[] output, int firstFrame, int position, int count)
        {
            int source = (frames - fadeFrames + position) * 2;
            for (int i = 0; i < count; i++)
            {
                float weight = Crossfade(position + i, fadeFrames);
                int target = (firstFrame + i) * 2;
                output[target] = output[target] * (1 - weight) + tracks[0][source + i * 2] * weight;
                output[target + 1] = output[target + 1] * (1 - weight) + tracks[0][source + i * 2 + 1] * weight;
            }
        }

        float Ramp(long position, long length)
        {
            if (position <= 0) return 0;
            if (position >= length) return 1;
            double x = position * 48.0 / length;
            int i = (int)x;
            return (curve[i] + (curve[i + 1] - curve[i]) * (float)(x - i)) / .94f;
        }

        float Outgoing(long clock)
        {
            if (clock >= exitEnd) return exitTo;
            if (clock <= exitStart) return exitFrom;
            float t = leaving ? Ramp(clock - exitStart, exitEnd - exitStart)
                : (float)(clock - exitStart) / (exitEnd - exitStart);
            return exitFrom + (exitTo - exitFrom) * t;
        }

        void PlanExit(long clock, int remaining, bool leave)
        {
            if (leave == leaving) return;
            float held = Outgoing(clock);
            leaving = leave;
            exitFrom = held;
            if (leave && remaining > AdaptiveMusicBank.SampleRate * 155 / 1000)
            {
                exitStart = clock + Math.Max(AdaptiveMusicBank.SampleRate * 72 / 1000, remaining - barFrames);
                exitEnd = clock + remaining + fadeFrames;
                exitTo = .94f;
            }
            else
            {
                exitStart = clock;
                exitEnd = clock + AdaptiveMusicBank.SampleRate * 65 / 1000;
                exitTo = 0;
            }
        }

        float Sample(int track, int index, float bed)
        {
            float full = tracks[track][index];
            return bed == 0 ? full : full + bed * (tracks[track + 2][index] - full);
        }

        /// <summary>One audio consumer calls this with interleaved stereo frames.</summary>
        public void Render(float[] output)
        {
            if (output == null || output.Length % 2 != 0)
                throw new ArgumentException("Output must contain whole stereo frames.", nameof(output));
            Render(output, 0, output.Length / 2);
        }

        internal void Render(float[] output, int firstFrame, int frameCount)
        {
            long clock = elapsed;
            int written = firstFrame * 2, end = written + frameCount * 2;
            while (written < end)
            {
                var demand = (AdaptiveMusicTrack)Volatile.Read(ref requested);
                if (clock == nextGate)
                {
                    // Consider a brief crest from this Battle phrase only if the heavy
                    // engagement still warrants Battle when the four-bar phrase ends.
                    if (current == (int)AdaptiveMusicTrack.Battle && demand == AdaptiveMusicTrack.Battle &&
                        Interlocked.Read(ref peakRequestFrame) > clock - LongPhraseBars * (long)barFrames &&
                        clock >= LongPhraseBars * (long)barFrames)
                        demand = AdaptiveMusicTrack.TotalWar;
                    bool longPhraseEntrance = ((clock + phaseOffset) / barFrames & 1) == 0;
                    int next = (int)policy.Next((AdaptiveMusicTrack)current, demand, longPhraseEntrance);
                    if (next != current)
                    {
                        previous = current;
                        // Desert V2 hands off directly, with more room for the fort soloist.
                        if (!hasBeds && frames == AdaptiveMusicBank.ExtendedLoopFrames && barFrames == AdaptiveMusicBank.BarFrames)
                            fadeFrames = AdaptiveMusicBank.SampleRate * (previous >= 6 || next >= 6 ? 310 : 140) / 1000;
                        Volatile.Write(ref current, next);
                        fadePosition = 0;
                        entry = hasBeds && next >= 6 ? clock : -1;
                    }
                    nextGate = clock + (current >= (int)AdaptiveMusicTrack.Battle ? LongPhraseBars : 1L) * barFrames;
                }
                int remaining = (int)(nextGate - clock);
                if (hasBeds && current >= 6 && fadePosition >= fadeFrames)
                    PlanExit(clock, remaining, (int)demand != current);
                int phase = (int)((clock + phaseOffset) % frames);
                int count = Math.Min((end - written) / 2,
                    Math.Min(frames - phase, remaining));
                bool entering = entry >= 0 && clock < entry + barFrames;
                bool exiting = hasBeds && current >= 6 && (exitTo > 0 || clock < exitEnd);
                if (fadePosition >= fadeFrames && !entering && !exiting)
                {
                    // Nearly all playback is a contiguous copy of one track.
                    // Only the short transition needs per-sample mixing.
                    Array.Copy(tracks[current], phase * 2, output, written, count * 2);
                }
                else
                {
                    bool fading = fadePosition < fadeFrames;
                    if (fading) count = Math.Min(count, fadeFrames - fadePosition);
                    for (int frame = 0; frame < count; frame++)
                    {
                        int at = (phase + frame) * 2, target = written + frame * 2;
                        long now = clock + frame;
                        float bed = entering ? .94f * (1 - Ramp(now - entry, barFrames)) : 0;
                        if (!fading && exiting) bed = Math.Max(bed, Outgoing(now));
                        float left = Sample(current, at, bed), right = Sample(current, at + 1, bed);
                        if (fading)
                        {
                            float weight = Crossfade(fadePosition++, fadeFrames);
                            float tail = hasBeds && previous >= 6 ? Outgoing(now) : 0;
                            left = Sample(previous, at, tail) * (1 - weight) + left * weight;
                            right = Sample(previous, at + 1, tail) * (1 - weight) + right * weight;
                        }
                        output[target] = left;
                        output[target + 1] = right;
                    }
                    if (fading && fadePosition == fadeFrames)
                    {
                        leaving = false;
                        exitFrom = exitTo = 0;
                        exitStart = exitEnd = 0;
                    }
                }
                written += count * 2;
                clock += count;
            }
            Interlocked.Exchange(ref elapsed, clock);
        }
    }

    /// <summary>Plays the one-shot opening while the full bank loads, then hands off on the musical grid.</summary>
    internal sealed class AdaptiveMusicPlayback
    {
        readonly int barFrames, fadeFrames, openingFrames;
        AdaptiveMusicMixer mixer;
        float[] opening;
        int requested, position, overlap;
        bool scoreStarted, interrupted;

        internal AdaptiveMusicPlayback(float[] opening, AdaptiveMusicMixer mixer, int barFrames, int fadeFrames)
        {
            this.opening = opening;
            this.mixer = mixer;
            this.barFrames = barFrames;
            this.fadeFrames = fadeFrames;
            openingFrames = opening == null ? 0 : opening.Length / 2;
        }

        internal void SetMixer(AdaptiveMusicMixer score) => Volatile.Write(ref mixer, score);
        internal void Request(AdaptiveMusicTrack track) => Volatile.Write(ref requested, (int)track);

        internal void Render(float[] output)
        {
            int frameCount = output.Length / 2, first = 0;
            var score = Volatile.Read(ref mixer);
            var demand = (AdaptiveMusicTrack)Volatile.Read(ref requested);
            if (!scoreStarted && position < openingFrames)
            {
                interrupted |= demand >= AdaptiveMusicTrack.Combat;
                while (first < frameCount && position < openingFrames)
                {
                    if (score != null && interrupted && position % barFrames == 0) break;
                    int count = Math.Min(frameCount - first, Math.Min(openingFrames - position, barFrames - position % barFrames));
                    Array.Copy(opening, position * 2, output, first * 2, count * 2);
                    int tail = Math.Max(0, openingFrames - fadeFrames - position);
                    if (score != null && tail < count)
                        score.JoinOpeningTail(output, first + tail, position + tail - (openingFrames - fadeFrames), count - tail);
                    position += count;
                    first += count;
                }
            }
            if (first == frameCount) return;
            if (score == null)
            {
                Array.Clear(output, first * 2, (frameCount - first) * 2);
                return;
            }

            if (!scoreStarted)
            {
                if (openingFrames > 0) score.BeginAfterOpening(openingFrames - position, interrupted);
                overlap = Math.Min(fadeFrames, openingFrames - position);
                if (overlap == 0) opening = null;
                scoreStarted = true;
            }
            score.Request(demand);
            score.Render(output, first, frameCount - first);
            int countOverlap = Math.Min(overlap, frameCount - first);
            for (int i = 0; i < countOverlap; i++)
            {
                int from = (position + i) * 2, to = (first + i) * 2;
                float weight = AdaptiveMusicMixer.Crossfade(fadeFrames - overlap + i, fadeFrames);
                output[to] = opening[from] * (1 - weight) + output[to] * weight;
                output[to + 1] = opening[from + 1] * (1 - weight) + output[to + 1] * weight;
            }
            position += countOverlap;
            overlap -= countOverlap;
            if (overlap == 0) opening = null;
        }
    }
}
