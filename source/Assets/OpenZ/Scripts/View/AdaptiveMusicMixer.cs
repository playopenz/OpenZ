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
        readonly float[][] tracks;
        readonly int frames, gateFrames, fadeFrames;
        int requested, current, previous, fadePosition;
        long elapsed, nextGate;
        readonly int firstLongTrack;
        // Optional Desert rhythm prints occupy slots 8 and 9, never network levels.
        readonly bool hasBeds;
        readonly float[] curve = new float[49];
        long entry = -1, exitStart, exitEnd;
        float exitFrom, exitTo;
        bool leaving;

        public long ElapsedFrames => Interlocked.Read(ref elapsed);
        public int CurrentTrack => Volatile.Read(ref current);

        public AdaptiveMusicMixer(float[][] stereoTracks, int gateFrames, int fadeFrames, int initialTrack = 0,
            string biome = null)
        {
            if (stereoTracks == null || (stereoTracks.Length != 8 && stereoTracks.Length != 10))
                throw new ArgumentException("Expected eight mixes and optionally two Fort beds.", nameof(stereoTracks));
            if (stereoTracks[0] == null || stereoTracks[0].Length == 0 || stereoTracks[0].Length % 2 != 0)
                throw new ArgumentException("Invalid stereo buffer.", nameof(stereoTracks));
            frames = stereoTracks[0].Length / 2;
            if (gateFrames <= 0 || frames % gateFrames != 0 || fadeFrames < 2 || fadeFrames >= gateFrames)
                throw new ArgumentOutOfRangeException(nameof(gateFrames));
            for (int i = 0; i < stereoTracks.Length; i++)
                if (stereoTracks[i] == null || stereoTracks[i].Length != frames * 2)
                    throw new ArgumentException("Tracks must share one loop length.", nameof(stereoTracks));
            if ((uint)initialTrack >= 8) throw new ArgumentOutOfRangeException(nameof(initialTrack));
            tracks = (float[][])stereoTracks.Clone();
            hasBeds = tracks.Length == 10;
            // WINZ CC119 spacing doubles at section 14 in AD1/AA1 and 18 elsewhere.
            // A standalone mixer with no score keeps its caller's fixed interval.
            firstLongTrack = biome == null ? 8 :
                string.Equals(biome, "desert", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(biome, "arctic", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(biome, "snow", StringComparison.OrdinalIgnoreCase) ? 4 : 6;
            for (int i = 0; i <= 48; i++) curve[i] = (float)(.47 * (1 - Math.Cos(Math.PI * i / 48)));
            this.gateFrames = gateFrames;
            this.fadeFrames = fadeFrames;
            requested = current = previous = initialTrack;
            fadePosition = fadeFrames;
        }

        /// <summary>Latest request wins at the next boundary of the playing section.</summary>
        public void Request(AdaptiveMusicTrack track)
        {
            if ((uint)track >= 8) throw new ArgumentOutOfRangeException(nameof(track));
            Volatile.Write(ref requested, (int)track);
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
                exitStart = clock + Math.Max(AdaptiveMusicBank.SampleRate * 72 / 1000, remaining - gateFrames / 2);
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
            long clock = elapsed;
            int written = 0;
            while (written < output.Length)
            {
                int next = Volatile.Read(ref requested);
                if (clock == nextGate)
                {
                    if (next != current)
                    {
                        previous = current;
                        Volatile.Write(ref current, next);
                        fadePosition = 0;
                        entry = hasBeds && next >= 6 ? clock : -1;
                    }
                    // Count from entry even when a four-bar phrase starts on an odd pair of bars.
                    nextGate = clock + (current >= firstLongTrack ? 2L : 1L) * gateFrames;
                }
                int remaining = (int)(nextGate - clock);
                if (hasBeds && current >= 6 && fadePosition >= fadeFrames)
                    PlanExit(clock, remaining, next != current);
                int phase = (int)(clock % frames);
                int count = Math.Min((output.Length - written) / 2,
                    Math.Min(frames - phase, remaining));
                bool entering = entry >= 0 && clock < entry + gateFrames / 2;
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
                        float bed = entering ? .94f * (1 - Ramp(now - entry, gateFrames / 2)) : 0;
                        if (!fading && exiting) bed = Math.Max(bed, Outgoing(now));
                        float left = Sample(current, at, bed), right = Sample(current, at + 1, bed);
                        if (fading)
                        {
                            float weight = (float)(0.5 - 0.5 * Math.Cos(Math.PI * fadePosition++ / (fadeFrames - 1)));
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
}
