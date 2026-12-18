using System;
using System.Collections.Generic;

namespace OpenZ
{
    /// <summary>
    /// Presentation-only recent combat records. Group keys belong to the adapter and must survive
    /// leader replacement. WINZ.EXE 0x4800e7 counts before decrementing; member removal at
    /// 0x47f86e suppresses a surviving group until its timer expires. Death is not a timer reset.
    /// </summary>
    public sealed class AdaptiveMusicActivity
    {
        public const int ActivityTicks = 75;
        public const double ReferenceTickSeconds = 0.056;

        struct Record
        {
            public int Bucket, Previous, Next;
            public bool Suppressed;
        }

        readonly Dictionary<int, Record> records = new Dictionary<int, Record>();
        readonly int[] expiry = new int[ActivityTicks + 1];
        int currentBucket, activeCount;
        public int Count { get; private set; }
        public int RetainedGroups => records.Count;

        public AdaptiveMusicActivity()
        {
            for (int i = 0; i < expiry.Length; i++) expiry[i] = -1;
        }

        void Unlink(Record record)
        {
            if (record.Previous < 0) expiry[record.Bucket] = record.Next;
            else
            {
                var previous = records[record.Previous]; previous.Next = record.Next;
                records[record.Previous] = previous;
            }
            if (record.Next >= 0)
            {
                var next = records[record.Next]; next.Previous = record.Previous;
                records[record.Next] = next;
            }
        }

        void Schedule(int group, Record record, int ticks)
        {
            record.Bucket = (currentBucket + ticks) % expiry.Length;
            record.Previous = -1; record.Next = expiry[record.Bucket];
            if (record.Next >= 0)
            {
                var next = records[record.Next]; next.Previous = group;
                records[record.Next] = next;
            }
            expiry[record.Bucket] = group;
            records[group] = record;
        }

        /// <summary>Call for a qualifying activity, including victim damage before removal.</summary>
        public void Refresh(int group)
        {
            if (group < 0) return;
            bool exists = records.TryGetValue(group, out var record);
            if (exists)
            {
                if (record.Bucket == (currentBucket + ActivityTicks) % expiry.Length) return;
                Unlink(record);
            }
            else activeCount++;
            Schedule(group, record, ActivityTicks);
        }

        public void MemberRemoved(int group, bool follower, int remainingMembers)
        {
            if (group < 0 || !follower || remainingMembers <= 0) return;
            if (records.TryGetValue(group, out var record))
            {
                if (!record.Suppressed) activeCount--;
                record.Suppressed = true;
                records[group] = record;
            }
            else Schedule(group, new Record { Suppressed = true }, 1);
        }

        /// <summary>
        /// Run once at the beginning of a reference cycle, before applying that cycle's events.
        /// Empty/expired records can be discarded: the adapter, not this table, owns group identity.
        /// </summary>
        public int BeginReferenceTick()
        {
            // A timing wheel visits only expiring groups. Refresh moves a group
            // between intrusive bucket lists; neither path allocates a timer node.
            Count = activeCount;
            currentBucket = (currentBucket + 1) % expiry.Length;
            while (expiry[currentBucket] >= 0)
            {
                int key = expiry[currentBucket];
                var record = records[key];
                if (!record.Suppressed) activeCount--;
                Unlink(record);
                records.Remove(key);
            }
            return Count;
        }

        public void Reset()
        {
            records.Clear();
            for (int i = 0; i < expiry.Length; i++) expiry[i] = -1;
            Count = activeCount = currentBucket = 0;
        }
    }

    /// <summary>
    /// Sample-exact common phase for the authored tracks. Changing intensity never resets phase.
    /// The host advances this clock only while playback runs, independently of simulation speed.
    /// </summary>
    public sealed class AdaptiveMusicGrid
    {
        public int SampleRate { get; }
        public long LoopSamples { get; }
        public long GateSamples { get; }
        public long ElapsedSamples { get; private set; }
        public long PositionSamples => ElapsedSamples % LoopSamples;

        public AdaptiveMusicGrid(int sampleRate, long loopSamples, long gateSamples)
        {
            if (sampleRate <= 0 || loopSamples <= 0 || gateSamples <= 0 || loopSamples % gateSamples != 0)
                throw new ArgumentOutOfRangeException(nameof(gateSamples), "The loop must contain whole musical gates.");
            SampleRate = sampleRate;
            LoopSamples = loopSamples;
            GateSamples = gateSamples;
        }

        public void Advance(long samples)
        {
            if (samples < 0) throw new ArgumentOutOfRangeException(nameof(samples));
            ElapsedSamples = checked(ElapsedSamples + samples);
        }

        /// <summary>First boundary at or after the scheduling lead, in the unwrapped timeline.</summary>
        public long NextGate(long leadSamples)
        {
            if (leadSamples < 0) throw new ArgumentOutOfRangeException(nameof(leadSamples));
            long earliest = checked(ElapsedSamples + leadSamples);
            long remainder = earliest % GateSamples;
            return remainder == 0 ? earliest : checked(earliest + GateSamples - remainder);
        }

        public void Reset() => ElapsedSamples = 0;
    }
}
