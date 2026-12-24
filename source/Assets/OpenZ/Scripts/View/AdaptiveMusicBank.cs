using System;
using System.IO;
using System.Text;
using System.Threading;

namespace OpenZ
{
    /// <summary>Strict loader for phase-aligned 48 kHz stereo PCM24 banks.</summary>
    public static class AdaptiveMusicBank
    {
        public const int SampleRate = 48000, LoopFrames = 5760000, GateFrames = 180000, FadeFrames = 2160;
        public const int BarFrames = GateFrames / 2;
        public const int OpeningFrames = 30 * SampleRate;
        public const int ExtendedLoopFrames = 180 * SampleRate;
        static readonly string[] Names = { "Mobilization", "Tension", "Skirmish", "Combat", "Battle", "Total-War", "Fort-Attack", "Fort-Defense" };

        public static float[][] Load(string directory, CancellationToken cancellation)
        {
            // Older banks have only the eight full mixes. Never use a partial pair.
            string attack = Path.Combine(directory, "Fort-Attack-Bed.wav");
            string defense = Path.Combine(directory, "Fort-Defense-Bed.wav");
            bool bridge = string.Equals(new DirectoryInfo(directory).Name, "Desert", StringComparison.OrdinalIgnoreCase)
                && !File.Exists(Path.Combine(directory, "00-Intro.wav")) && File.Exists(attack) && File.Exists(defense);
            var tracks = new float[bridge ? 10 : 8][];
            for (int i = 0; i < tracks.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                string path = i == 8 ? attack : i == 9 ? defense :
                    Path.Combine(directory, (i + 1).ToString("00") + "-" + Names[i] + ".wav");
                tracks[i] = ReadTrack(path, cancellation);
                if (tracks[i].Length != tracks[0].Length)
                    throw new InvalidDataException("Adaptive track lengths differ in " + directory);
            }
            return tracks;
        }

        public static float[] ReadTrack(string path, CancellationToken cancellation) => ReadPcm24(path, cancellation, opening: false);

        public static float[] ReadOpening(string path, CancellationToken cancellation) => ReadPcm24(path, cancellation, opening: true);

        static float[] ReadPcm24(string path, CancellationToken cancellation, bool opening)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream, Encoding.ASCII))
            {
                if (stream.Length < 44 || reader.ReadUInt32() != 0x46464952)
                    throw new InvalidDataException("Expected a RIFF WAV: " + path);
                long end = 8L + reader.ReadUInt32();
                if (end != stream.Length || reader.ReadUInt32() != 0x45564157)
                    throw new InvalidDataException("Invalid WAV container: " + path);
                bool format = false;
                long audio = -1;
                int frames = 0;
                while (stream.Position + 8 <= end)
                {
                    uint kind = reader.ReadUInt32(), size = reader.ReadUInt32();
                    long next = stream.Position + size + (size & 1);
                    if (next > end) throw new InvalidDataException("Truncated WAV chunk: " + path);
                    if (kind == 0x20746d66)
                    {
                        if (format || size < 16) throw new InvalidDataException("Invalid WAV format chunk: " + path);
                        int tag = reader.ReadUInt16();
                        if ((tag != 1 && tag != 0xfffe) || reader.ReadUInt16() != 2 ||
                            reader.ReadUInt32() != SampleRate || reader.ReadUInt32() != SampleRate * 6 ||
                            reader.ReadUInt16() != 6 || reader.ReadUInt16() != 24)
                            throw new InvalidDataException("Adaptive music requires stereo PCM24 at 48 kHz: " + path);
                        if (tag == 0xfffe)
                        {
                            // WAVE_FORMAT_EXTENSIBLE must describe the same packed PCM layout.
                            if (size != 40 || reader.ReadUInt16() != 22 || reader.ReadUInt16() != 24)
                                throw new InvalidDataException("Invalid extensible PCM24 header: " + path);
                            uint channels = reader.ReadUInt32();
                            if ((channels != 0 && channels != 3) ||
                                new Guid(reader.ReadBytes(16)) != new Guid("00000001-0000-0010-8000-00aa00389b71"))
                                throw new InvalidDataException("Expected stereo integer PCM: " + path);
                        }
                        format = true;
                    }
                    else if (kind == 0x61746164)
                    {
                        bool validLength = opening ? size == OpeningFrames * 6 :
                            size == LoopFrames * 6 || size == ExtendedLoopFrames * 6;
                        if (audio >= 0 || !validLength)
                            throw new InvalidDataException("Unexpected adaptive music duration: " + path);
                        frames = (int)(size / 6);
                        audio = stream.Position;
                    }
                    stream.Position = next;
                }
                if (!format || audio < 0 || stream.Position != end)
                    throw new InvalidDataException("Missing or malformed WAV chunks: " + path);
                cancellation.ThrowIfCancellationRequested();
                var samples = new float[frames * 2];
                var bytes = new byte[6144];
                stream.Position = audio;
                for (int sample = 0; sample < samples.Length;)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int count = Math.Min(bytes.Length, (samples.Length - sample) * 3);
                    int read = 0;
                    while (read < count)
                    {
                        int n = stream.Read(bytes, read, count - read);
                        if (n == 0) throw new EndOfStreamException(path);
                        read += n;
                    }
                    for (int i = 0; i < count; i += 3)
                    {
                        int value = bytes[i] | bytes[i + 1] << 8 | bytes[i + 2] << 16;
                        samples[sample++] = ((value ^ 0x800000) - 0x800000) / 8388608f;
                    }
                }
                return samples;
            }
        }
    }
}
