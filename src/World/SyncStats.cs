using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ShipbreakerCoop
{
    /// <summary>
    /// Cheap counters for sync health. Every 30 seconds in a session two summary lines are written to the log
    /// (even without detailed logging): "Sync stats" shows what kind of desync happened, and "Net stats" shows
    /// how much traffic each message type caused (see <see cref="NetStats"/>), the frame rate, and the state of
    /// each peer's connection.
    /// </summary>
    internal static class SyncStats
    {
        private static readonly Dictionary<string, int> sCounts = new Dictionary<string, int>();
        private static float sNextReport;
        private static float sWindowStart;
        private static int sFrames;
        private static bool sInSession;
        private static bool sTrafficReportFailed;
        private static bool sFeedbackReportFailed;

        public static void Add(string key, int n = 1)
        {
            sCounts.TryGetValue(key, out int cur);
            sCounts[key] = cur + n;
        }

        public static void Tick(bool inSession)
        {
            float now = Time.unscaledTime;
            if (!inSession)
            {
                sCounts.Clear();
                sInSession = false;
                return;
            }
            if (!sInSession)
            {
                // A session just started: measure from here, not from whatever was sent while connecting.
                sInSession = true;
                sWindowStart = now;
                sNextReport = now + 30f;
                sFrames = 0;
                NetStats.Reset();
            }
            sFrames++;
            if (now < sNextReport)
            {
                return;
            }
            sNextReport = now + 30f;
            var sb = new StringBuilder();
            if (sCounts.Count > 0)
            {
                var keys = new List<string>(sCounts.Keys);
                keys.Sort();
                sb.Append("Sync stats (30s): ");
                foreach (string k in keys)
                {
                    sb.Append(k).Append('=').Append(sCounts[k]).Append("  ");
                }
                CoopPlugin.Log.LogInfo(sb.ToString());
                sCounts.Clear();
            }
            ReportFeedback(sb);
            ReportTraffic(now - sWindowStart);
            sWindowStart = now;
            sFrames = 0;
        }

        /// <summary>
        /// On a friend's PC: the "Feedback" line (how long the host took to show our own cuts and melts), and a copy
        /// of this period's summary to the host so its log holds both sides. Never disturbs the session.
        /// </summary>
        private static void ReportFeedback(StringBuilder summary)
        {
            try
            {
                CoopManager mgr = CoopManager.Instance;
                if (mgr == null || !mgr.IsClient)
                {
                    return;
                }
                string feedback = mgr.Events.DescribeFeedback();
                if (feedback.Length > 0)
                {
                    CoopPlugin.Log.LogInfo("Feedback (30s): " + feedback);
                    // First in the copy for the host: the copy is cut at about 1000 characters, and this is the part
                    // only this PC can measure.
                    summary.Insert(0, "Feedback: " + feedback + (summary.Length > 0 ? " | " : string.Empty));
                }
                mgr.SendStatsToHost(summary.ToString());
            }
            catch (Exception ex)
            {
                if (!sFeedbackReportFailed)
                {
                    sFeedbackReportFailed = true;
                    CoopPlugin.Log.LogWarning("Feedback stats could not be written (this is reported once): " + ex.Message);
                }
            }
        }

        /// <summary>The "Net stats" line. A failure here is reported once and never disturbs the session.</summary>
        private static void ReportTraffic(float seconds)
        {
            try
            {
                float window = Mathf.Max(seconds, 0.001f);
                CoopManager mgr = CoopManager.Instance;
                CoopPlugin.Log.LogInfo("Net stats (" + window.ToString("0", CultureInfo.InvariantCulture) + "s, "
                    + (sFrames / window).ToString("0", CultureInfo.InvariantCulture) + " fps): "
                    + NetStats.Flush(window, type => ((Msg)type).ToString())
                    + (mgr != null ? mgr.DescribePeers() : string.Empty));
            }
            catch (Exception ex)
            {
                if (!sTrafficReportFailed)
                {
                    sTrafficReportFailed = true;
                    CoopPlugin.Log.LogWarning("Net stats could not be written (this is reported once): " + ex.Message);
                }
            }
        }
    }
}
