using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShipbreakerCoop
{
    /// <summary>
    /// Measures how long the other side took to answer: "I asked about id X at time T" and later "the first
    /// answer about X was of kind K". Reported per kind as count, average and worst delay, e.g.
    /// "Destroy 2 (avg 2.50 s, max 3.00 s), Split 12 (avg 0.09 s, max 0.21 s), none 1".
    /// Engine-free: the caller passes the clock in.
    ///
    /// Rail contract
    ///   Asked     Asking again before the answer keeps the first time. Beyond <c>capacity</c> open questions,
    ///             new ones are only counted ("untracked"), so memory is bounded.
    ///   Answered  Only the first answer counts and only for an open question. A negative or NaN delay is 0;
    ///             a delay above a day is a day. A missing kind name is "?".
    ///   Flush     Open questions at least <c>expireAfter</c> seconds old are reported once as "none" and
    ///             forgotten. Returns "" when there is nothing to say. Invariant number format.
    /// </summary>
    internal sealed class ReplyTimer
    {
        private struct Stat
        {
            public int Count;
            public double Sum;
            public double Max;
        }

        private const double kMaxDelay = 86400.0;

        private readonly int mCapacity;
        private readonly double mExpireAfter;
        private readonly Dictionary<uint, double> mOpen;
        private readonly SortedDictionary<string, Stat> mStats = new SortedDictionary<string, Stat>(StringComparer.Ordinal);
        private readonly List<uint> mExpired = new List<uint>();
        private int mNone;
        private int mUntracked;

        public ReplyTimer(int capacity = 256, double expireAfter = 10.0)
        {
            mCapacity = Math.Max(1, capacity);
            mExpireAfter = expireAfter > 0.0 ? expireAfter : 10.0;
            mOpen = new Dictionary<uint, double>(Math.Min(mCapacity, 256));
        }

        public void Asked(uint id, double now)
        {
            if (mOpen.ContainsKey(id))
            {
                return;
            }
            if (mOpen.Count >= mCapacity)
            {
                mUntracked++;
                return;
            }
            mOpen[id] = now;
        }

        public void Answered(uint id, string kind, double now)
        {
            if (!mOpen.TryGetValue(id, out double asked))
            {
                return;
            }
            mOpen.Remove(id);
            double delay = now - asked;
            if (!(delay > 0.0))
            {
                delay = 0.0;
            }
            else if (delay > kMaxDelay)
            {
                delay = kMaxDelay;
            }
            string key = string.IsNullOrEmpty(kind) ? "?" : kind;
            mStats.TryGetValue(key, out Stat s);
            s.Count++;
            s.Sum += delay;
            s.Max = Math.Max(s.Max, delay);
            mStats[key] = s;
        }

        public string Flush(double now)
        {
            mExpired.Clear();
            foreach (KeyValuePair<uint, double> kv in mOpen)
            {
                if (now - kv.Value >= mExpireAfter)
                {
                    mExpired.Add(kv.Key);
                }
            }
            foreach (uint id in mExpired)
            {
                mOpen.Remove(id);
            }
            mNone += mExpired.Count;

            var sb = new StringBuilder();
            foreach (KeyValuePair<string, Stat> kv in mStats)
            {
                Append(sb, kv.Key).Append(' ').Append(kv.Value.Count)
                    .Append(" (avg ").Append((kv.Value.Sum / kv.Value.Count).ToString("0.00", CultureInfo.InvariantCulture))
                    .Append(" s, max ").Append(kv.Value.Max.ToString("0.00", CultureInfo.InvariantCulture)).Append(" s)");
            }
            if (mNone > 0)
            {
                Append(sb, "none ").Append(mNone);
            }
            if (mUntracked > 0)
            {
                Append(sb, "untracked ").Append(mUntracked);
            }
            mStats.Clear();
            mNone = 0;
            mUntracked = 0;
            return sb.ToString();
        }

        public void Reset()
        {
            mOpen.Clear();
            mStats.Clear();
            mNone = 0;
            mUntracked = 0;
        }

        private static StringBuilder Append(StringBuilder sb, string text)
        {
            return (sb.Length > 0 ? sb.Append(", ") : sb).Append(text);
        }
    }
}
