using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The sync decisions that need no game engine, kept together so they are tested without the game
    /// (tests/CoreTests). Each is a rail: whatever comes in (NaN, missing data, lists that don't add up)
    /// leaves as one definite, safe answer.
    ///
    /// Rail contract
    ///   ForContact     A force share outside [0,1), or NaN, is "too heavy". A host speed that is NaN, infinite or
    ///                  at/above HostMovingSpeed while the host reports movement is "the host is moving it".
    ///   SameIds        True only for two non-empty lists with exactly the same ids, each once, none of them 0.
    ///                  It guards a destructive action, so anything unclear is "no".
    ///   SalvageTotals  Total must be finite and above 0, otherwise None. Parts are clamped into 0..Total and
    ///                  their sum to Total. On the wire: 3 floats; fewer than 12 bytes left reads as None.
    ///   LogText        Null is "". Control characters collapse to one space, non-ASCII becomes '?', length is capped.
    /// </summary>
    internal static class SyncRails
    {
        public enum ContactClaim
        {
            Claim,
            BodyTooHeavy,
            HostIsMovingIt
        }

        /// <summary>At or above this speed (m/s) on the host, a piece the player's body touches stays the host's.</summary>
        public const float HostMovingSpeed = 1f;

        /// <summary>
        /// May the local player take control of a piece their own body just touched? Only a piece they can
        /// actually move (the game's own mass rule gives the player's share of the push: below 1 the piece moves),
        /// and only when the host is not already moving it; debris flying at the player stays the host's.
        /// </summary>
        public static ContactClaim ForContact(float playerForceShare, bool hostReportsMoving, float hostSpeed)
        {
            if (!(playerForceShare >= 0f && playerForceShare < 1f))
            {
                return ContactClaim.BodyTooHeavy;
            }
            if (hostReportsMoving && !(hostSpeed < HostMovingSpeed))
            {
                return ContactClaim.HostIsMovingIt;
            }
            return ContactClaim.Claim;
        }

        /// <summary>Are these exactly the pieces the host named: same ids, each once, nothing extra, nothing missing?</summary>
        public static bool SameIds(IList<uint> named, IList<uint> here)
        {
            if (named == null || here == null || named.Count == 0 || named.Count != here.Count)
            {
                return false;
            }
            var open = new HashSet<uint>();
            for (int i = 0; i < named.Count; i++)
            {
                if (named[i] == 0)
                {
                    return false;
                }
                open.Add(named[i]);
            }
            // Each id here must cross a different named id off. The counts are equal, so a repeat on either side
            // leaves one of these without a partner.
            for (int i = 0; i < here.Count; i++)
            {
                if (!open.Remove(here[i]))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Text that came from another PC and is about to go into our log: plain printable ASCII only, control
        /// characters (line breaks above all, which would fake a log line of ours) collapsed to one space, and no
        /// longer than <paramref name="maxChars"/> (then marked with "...").
        /// </summary>
        public static string LogText(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0)
            {
                return string.Empty;
            }
            var sb = new StringBuilder(Math.Min(text.Length, maxChars) + 3);
            foreach (char c in text)
            {
                if (sb.Length >= maxChars)
                {
                    sb.Append("...");
                    break;
                }
                if (c < ' ' || c == 127)
                {
                    if (sb.Length == 0 || sb[sb.Length - 1] != ' ')
                    {
                        sb.Append(' ');
                    }
                }
                else
                {
                    sb.Append(c > '~' ? '?' : c);
                }
            }
            return sb.ToString();
        }

        /// <summary>The host's salvage progress for the current ship, in credits. <see cref="None"/> = the host has not said.</summary>
        public struct SalvageTotals
        {
            public float Total;
            public float Salvaged;
            public float Destroyed;
            public bool Known;

            public static readonly SalvageTotals None = default(SalvageTotals);

            public static SalvageTotals Clamp(float total, float salvaged, float destroyed)
            {
                if (!(total > 0f) || float.IsInfinity(total))
                {
                    return None;
                }
                float s = Into(salvaged, total);
                return new SalvageTotals { Total = total, Salvaged = s, Destroyed = Into(destroyed, total - s), Known = true };
            }

            private static float Into(float value, float max)
            {
                if (!(value > 0f))
                {
                    return 0f;
                }
                return value > max ? max : value;
            }

            public void Write(BinaryWriter w)
            {
                w.Write(Known ? Total : -1f);
                w.Write(Known ? Salvaged : -1f);
                w.Write(Known ? Destroyed : -1f);
            }

            /// <summary>Reads the totals if they are there. A message from an older build has none: that is None, never an error.</summary>
            public static SalvageTotals TryRead(BinaryReader r)
            {
                try
                {
                    Stream s = r.BaseStream;
                    if (s.Length - s.Position < 12)
                    {
                        return None;
                    }
                    float total = r.ReadSingle();
                    float salvaged = r.ReadSingle();
                    float destroyed = r.ReadSingle();
                    return Clamp(total, salvaged, destroyed);
                }
                catch (Exception)
                {
                    return None;
                }
            }

            public bool SameAs(SalvageTotals other)
            {
                return Known == other.Known && (!Known || (Total == other.Total && Salvaged == other.Salvaged && Destroyed == other.Destroyed));
            }
        }
    }
}
