using System;
using System.IO;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace ShipbreakerCoop
{
    /// <summary>
    /// Keeps the mod up to date: once per game start it runs SelfUpdateCore against this fork's releases on GitHub.
    /// This is the thin shell: the setting, the thread, and the result handed to the main thread. It uses nothing of
    /// the game and nothing of the rest of the mod beyond the version, so it still works in a build whose other
    /// parts fail to start; that is how a fix reaches a broken build.
    ///
    /// Rail contract
    ///   Off       With the setting off, nothing is contacted and none of the updater's own files is written
    ///             (the setting itself is in the mod's config file). Switched off while a check is running, the
    ///             check stops before it downloads, or at the latest before it swaps the file.
    ///   Thread    The check runs on a background thread and never delays the game, with one exception: when the
    ///             start before this one never got going (it crashed, or was killed in its first minute), the
    ///             check runs first, before the rest of the mod loads, and may hold the game's start up for up
    ///             to kRecoveryMs in all. If GitHub does not answer in that time, the check goes on in the
    ///             background as usual.
    ///   Result    Immutable results; the main thread shows each one once. An installed update takes effect at
    ///             the next game start.
    /// </summary>
    internal static class SelfUpdate
    {
        /// <summary>The GitHub repository whose latest release is installed. Whoever can publish releases there decides what runs.</summary>
        public const string Repo = "jmsether/ShipbreakerCoop";

        private const int kBackgroundMs = 300000;       // for the whole check in the background
        private const int kBackgroundRequestMs = 120000; // for one request of it, the 1 MB download included
        private const int kRecoveryMs = 8000;            // for the whole check when the game's start is waiting for it

        private static ConfigEntry<bool> sEnabled;
        private static string sStagingDir;
        private static volatile SelfUpdateCore.Result sResult;
        private static volatile bool sChecking;
        private static SelfUpdateCore.Result sShown;
        private static bool sMarkedFine;

        public static bool Enabled
        {
            get => sEnabled != null && sEnabled.Value;
            set
            {
                if (sEnabled != null)
                {
                    sEnabled.Value = value;
                }
            }
        }

        /// <summary>The version that was installed during this run and is waiting for a restart, or "".</summary>
        public static string RestartVersion
        {
            get
            {
                SelfUpdateCore.Result r = sResult;
                return r != null && r.Outcome == SelfUpdateCore.Outcome.Installed ? r.Version : string.Empty;
            }
        }

        public static string Status
        {
            get
            {
                SelfUpdateCore.Result r = sResult;
                return r != null ? r.Message : sChecking ? "Checking for a newer version..." : Enabled ? "Checked when the game starts." : "Off: the mod is only updated by installing it again.";
            }
        }

        /// <summary>Called first thing when the plugin loads, before anything else of the mod.</summary>
        public static void Start(ConfigFile config, string dllPath, ManualLogSource log)
        {
            try
            {
                sEnabled = config.Bind("Updates", "AutoUpdate", true,
                    "When the game starts, ask GitHub whether this mod has a newer version and install it (it takes effect at the next start). " +
                    "If the version you have was withdrawn, the one before it is installed. " +
                    "GitHub sees your IP address and which version of the mod is asking. Turn off to update only by running the installer.");
                if (!sEnabled.Value)
                {
                    log.LogInfo("Updates: off.");
                    return;
                }
                sStagingDir = Path.Combine(Paths.BepInExRootPath, "cache");
                bool lastStartEndedBadly = SelfUpdateCore.LastStartEndedBadly(sStagingDir);
                SelfUpdateCore.MarkStarting(sStagingDir);
                var settings = new SelfUpdateCore.Settings
                {
                    Repo = Repo,
                    InstalledVersion = CoopPlugin.Version,
                    DllPath = dllPath,
                    StagingDir = sStagingDir,
                    StillWanted = () => sEnabled.Value
                };
                string agent = "ShipbreakerCoop/" + CoopPlugin.Version;
                Action<string> say = text => log.LogInfo("Updates: " + text);
                if (lastStartEndedBadly)
                {
                    log.LogWarning("Updates: the last start did not get going, so a newer version is looked for before the rest of the mod loads.");
                    SelfUpdateCore.Result first = SelfUpdateCore.Run(settings, new HttpsGet(agent, kRecoveryMs, kRecoveryMs, false), say);
                    sResult = first;
                    if (first.Outcome != SelfUpdateCore.Outcome.NoAnswer)
                    {
                        return;
                    }
                    // GitHub did not answer in the time the game's start can wait: go on in the background, as on any start.
                }
                sChecking = true;
                var thread = new Thread(() =>
                {
                    try
                    {
                        sResult = SelfUpdateCore.Run(settings, new HttpsGet(agent, kBackgroundMs, kBackgroundRequestMs, true), say);
                    }
                    catch (Exception ex)
                    {
                        // Run does not throw; an exception that still gets here must not take the game down with the thread.
                        sResult = new SelfUpdateCore.Result(SelfUpdateCore.Outcome.Failed, null, "The update check stopped: " + ex.Message);
                    }
                    finally
                    {
                        sChecking = false;
                    }
                });
                thread.IsBackground = true;
                thread.Name = "ShipbreakerCoop.Update";
                thread.Start();
            }
            catch (Exception ex)
            {
                log.LogError("Updates: could not start the update check: " + ex);
            }
        }

        /// <summary>Main thread: a result's sentence, once per result, if it is worth an on-screen notice.</summary>
        public static bool TryTakeNotice(out string text)
        {
            SelfUpdateCore.Result r = sResult;
            text = null;
            if (r == null || ReferenceEquals(r, sShown))
            {
                return false;
            }
            sShown = r;
            text = r.Message;
            return r.Notice;
        }

        /// <summary>Main thread: this start got going (it ran for a minute, or the game was closed normally).</summary>
        public static void MarkRunningFine()
        {
            if (sMarkedFine || sStagingDir == null)
            {
                return;
            }
            sMarkedFine = true;
            SelfUpdateCore.MarkRunningFine(sStagingDir);
        }
    }
}
