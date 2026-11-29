using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The self-update, start to finish, against a port for the network and plain files: ask GitHub for the latest
    /// release, decide, download, check, and swap the mod's DLL. Engine-free; the shell (SelfUpdate) runs it once
    /// per game start on a worker thread.
    ///
    /// Rail contract
    ///   Decide    Same version: nothing. Older than the latest release: install it. Newer: the latest release
    ///             is installed (a roll-back) only when both hold: the updater itself installed this build (its
    ///             note says so and still matches the file), and GitHub says that release is now a prerelease
    ///             or gone, which is how a release is withdrawn. A build copied in by hand, a release that
    ///             cannot be looked up, or any doubt leaves the build alone. No release older than
    ///             OldestInstallable (the first version that can update itself) is ever installed: from there
    ///             no later fix would arrive.
    ///   Check     The download must have the size and SHA-256 GitHub lists, be a zip with exactly one mod file at
    ///             the mod's path, of a plausible size, starting like a Windows program file. Anything else is
    ///             refused whole.
    ///   Swap      The new file is written to the staging folder (outside the plugins folder the mod loader
    ///             scans), read back and compared, then put in place in one step that also keeps the replaced
    ///             file; the step is tried a few times, because a virus scanner may hold a new file for a moment.
    ///             If it fails, the old file is still the mod. Afterwards the file in place is read again; if it
    ///             is not the new one, the kept file is put back in one step. Only a file with the mod's own name
    ///             is ever replaced.
    ///   Off       StillWanted is asked before the download and again before the swap; when it says no (the
    ///             player switched updates off meanwhile) or cannot be asked, the run stops there.
    ///   Notice    The player is told when something was installed, when a downloaded release failed its
    ///             checks, and when the mod file could not be replaced. No connection, GitHub saying no, or an
    ///             answer that is not GitHub's (a Wi-Fi sign-in page) only shows in the status line.
    ///   Guard     MarkStarting / MarkRunningFine / LastStartEndedBadly let a start find out that the one
    ///             before it never got going, so the shell can look for a fix before loading the rest of the mod.
    ///   Total     Nothing here throws. Every outcome is a Result with a reason; nothing is installed unless
    ///             every check passed.
    /// </summary>
    internal static class SelfUpdateCore
    {
        public const string PluginFileName = "ShipbreakerCoop.dll";
        public const string PluginEntry = "BepInEx/plugins/ShipbreakerCoop/ShipbreakerCoop.dll";
        public const string StagedName = "ShipbreakerCoop.dll.new";
        public const string PreviousName = "ShipbreakerCoop.dll.previous";
        public const string InstalledNoteName = "ShipbreakerCoop.dll.installed";  // "version\nSHA-256 of the mod file\n", written after each install
        public const string StartedName = "ShipbreakerCoop.started";
        public const string FirstSelfUpdatingVersion = "0.5.8";
        private const int kSwapAttempts = 5;        // antivirus often holds a freshly written program file for a moment
        private const int kSwapRetryMs = 200;
        private const int kMaxAnswerBytes = MiniJson.MaxLength;
        private const int kMinDllBytes = 16 * 1024;
        private const int kMaxDllBytes = 32 * 1024 * 1024;

        internal sealed class Settings
        {
            public string Repo;              // "owner/name" on GitHub
            public string InstalledVersion;  // the running build's own version
            public string DllPath;           // the file the mod was loaded from
            public string StagingDir;        // where the new file is written first and the replaced one is kept
            public string OldestInstallable = FirstSelfUpdatingVersion;
            public Func<bool> StillWanted;   // asked before the download and before the swap; null means yes
        }

        internal enum Outcome
        {
            UpToDate,        // nothing to do
            Installed,       // the mod file was replaced; it takes effect at the next game start
            KeptNewerBuild,  // this build is ahead of the latest release and was not withdrawn
            NoAnswer,        // GitHub could not be reached or said no; normal when offline
            SwitchedOff,     // updates were switched off while the check was running
            Refused,         // something did not pass its check; nothing was changed
            Failed           // the mod file could not be read or replaced; nothing was changed
        }

        internal sealed class Result
        {
            public readonly Outcome Outcome;
            public readonly string Version;  // the release this is about, when there is one
            public readonly string Message;  // one sentence for the player and the log
            public readonly bool Notice;     // worth an on-screen notice, not only the status line

            public Result(Outcome outcome, string version, string message, bool notice = false)
            {
                Outcome = outcome;
                Version = version ?? string.Empty;
                Message = message ?? string.Empty;
                Notice = notice;
            }
        }

        public static Result Run(Settings settings, IHttpsGet http, Action<string> log)
        {
            Action<string> say = text =>
            {
                try
                {
                    log?.Invoke(text);
                }
                catch (Exception)
                {
                    // a log that cannot be written must not change what the update does
                }
            };
            Result result;
            try
            {
                result = RunChecked(settings, http, say);
            }
            catch (Exception ex)
            {
                result = new Result(Outcome.Failed, null, "The update check stopped: " + ex.GetType().Name + ": " + ex.Message);
            }
            say(result.Outcome + ": " + result.Message);
            return result;
        }

        private static bool StillWanted(Settings s)
        {
            try
            {
                return s.StillWanted == null || s.StillWanted();
            }
            catch (Exception)
            {
                return false; // cannot tell: do not install
            }
        }

        private static Result SwitchedOff(UpdateRules.Release release)
        {
            return new Result(Outcome.SwitchedOff, release.Version, "Updates were switched off, so version " + release.Version + " was not installed.");
        }

        private static Result RunChecked(Settings s, IHttpsGet http, Action<string> log)
        {
            if (s == null || http == null || !UpdateRules.IsRepository(s.Repo) || string.IsNullOrEmpty(s.StagingDir))
            {
                return new Result(Outcome.Failed, null, "The updater was not set up.");
            }
            string installed = PeerVersion.Clean(s.InstalledVersion);
            if (installed == PeerVersion.Unknown)
            {
                return new Result(Outcome.Failed, null, "This build does not know its own version, so it cannot be compared with a release.");
            }
            if (string.IsNullOrEmpty(s.DllPath) || !string.Equals(Path.GetFileName(s.DllPath), PluginFileName, StringComparison.OrdinalIgnoreCase) || !File.Exists(s.DllPath))
            {
                return new Result(Outcome.Failed, null, "The mod was not loaded from a file named " + PluginFileName + ", so nothing will be replaced.");
            }

            // --- ask
            string answer;
            try
            {
                answer = Utf8(http.Get(UpdateRules.LatestUrl(s.Repo), kMaxAnswerBytes));
            }
            catch (HttpsGetException ex)
            {
                return new Result(Outcome.NoAnswer, null, "Could not ask GitHub for the latest version (" + Describe(ex) + ").");
            }
            if (!UpdateRules.TryReadRelease(answer, s.Repo, out UpdateRules.Release latest, out string why))
            {
                return new Result(Outcome.Refused, null, "GitHub's answer about the latest version was not used: " + why + ".");
            }
            if (latest.Prerelease)
            {
                return new Result(Outcome.Refused, latest.Version, "GitHub's latest version " + latest.Version + " is marked as a prerelease, so it was not installed.");
            }

            // --- decide
            int order = UpdateRules.CompareVersions(installed, latest.Version);
            if (order == 0)
            {
                return new Result(Outcome.UpToDate, latest.Version, "This is the latest version (" + installed + ").");
            }
            string oldest = PeerVersion.Clean(s.OldestInstallable);
            if (oldest == PeerVersion.Unknown || UpdateRules.CompareVersions(latest.Version, oldest) < 0)
            {
                return new Result(Outcome.KeptNewerBuild, latest.Version, "GitHub's latest version " + latest.Version + " is from before the mod could update itself, so it was not installed.");
            }
            if (order > 0)
            {
                // Ahead of the latest release. The build is moved back only if the updater installed it and GitHub now
                // says its release is a prerelease or gone. Hand-copied builds are never asked about, and any doubt keeps it.
                if (!InstalledByUpdater(s, installed))
                {
                    return new Result(Outcome.KeptNewerBuild, latest.Version, "This build (" + installed + ") is newer than the latest release (" + latest.Version + ") and was left as it is.");
                }
                bool withdrawn;
                try
                {
                    withdrawn = UpdateRules.SaysWithdrawn(Utf8(http.Get(UpdateRules.ReleaseUrl(s.Repo, installed), kMaxAnswerBytes)), installed);
                }
                catch (HttpsGetException ex)
                {
                    withdrawn = ex.Status == 404; // no such release any more: it was deleted
                    if (!withdrawn)
                    {
                        log("Version " + installed + " is ahead of the latest release " + latest.Version + "; its own release could not be looked up (" + Describe(ex) + ").");
                    }
                }
                if (!withdrawn)
                {
                    return new Result(Outcome.KeptNewerBuild, latest.Version, "This build (" + installed + ") is newer than GitHub's latest release (" + latest.Version + ") and was left as it is.");
                }
                log("Version " + installed + " was withdrawn on GitHub; going back to the latest release " + latest.Version + ".");
            }

            // --- download and check
            if (!StillWanted(s))
            {
                return SwitchedOff(latest);
            }
            byte[] zip;
            try
            {
                zip = http.Get(latest.ZipUrl, latest.ZipSize + 1);
            }
            catch (HttpsGetException ex) when (ex.TooLarge)
            {
                return Refuse(latest, "the download is not the size GitHub lists");
            }
            catch (HttpsGetException ex)
            {
                return new Result(Outcome.NoAnswer, latest.Version, "Could not download version " + latest.Version + " (" + Describe(ex) + ").");
            }
            if (zip == null || zip.Length != latest.ZipSize)
            {
                return Refuse(latest, "the download is not the size GitHub lists");
            }
            if (Sha256(zip) != latest.ZipSha256)
            {
                return Refuse(latest, "the download does not match GitHub's checksum");
            }
            byte[] dll;
            try
            {
                dll = ModFileIn(zip, out string problem);
                if (dll == null)
                {
                    return Refuse(latest, problem);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is NotSupportedException)
            {
                // The zip is read from memory, so this is about its contents, never about the disk.
                return Refuse(latest, "the download is not a zip archive the mod file can be read from");
            }

            // --- swap
            if (!StillWanted(s))
            {
                return SwitchedOff(latest);
            }
            byte[] current;
            try
            {
                current = File.ReadAllBytes(s.DllPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return FileProblem(latest, ex);
            }
            if (Same(current, dll))
            {
                return new Result(Outcome.UpToDate, latest.Version, "The mod file of version " + latest.Version + " is already installed.");
            }
            string staged = Path.Combine(s.StagingDir, StagedName), previous = Path.Combine(s.StagingDir, PreviousName);
            try
            {
                Directory.CreateDirectory(s.StagingDir);
                using (var file = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    file.Write(dll, 0, dll.Length);
                    file.Flush(true);
                }
                // Checkpoint before the one irreversible step: what is on disk must be what was checked.
                if (!Same(File.ReadAllBytes(staged), dll))
                {
                    throw new IOException("the new file did not read back as written");
                }
                TryDelete(previous);
                // One step: the mod file is the old one or the new one, never missing.
                Retry(() => File.Replace(staged, s.DllPath, previous));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                // The swap did not happen. (Windows names one rare failure in which the old file is left under the
                // kept-file name with nothing in its place; putting it back is all there is to undo.)
                PutBackIfMissing(s.DllPath, previous, log);
                TryDelete(staged);
                return FileProblem(latest, ex);
            }
            // Checkpoint after the swap: the file in place should be the one that was checked. A scanner may hold it for a
            // moment, so reading is tried a few times; a file that cannot be read at all right now is still the checked one.
            byte[] inPlace = null;
            try
            {
                Retry(() => inPlace = File.ReadAllBytes(s.DllPath));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                log("The new mod file could not be read back after the swap (" + ex.Message + ").");
            }
            if (inPlace != null && !Same(inPlace, dll))
            {
                try
                {
                    Retry(() => File.Replace(previous, s.DllPath, null)); // back to the kept file, again in one step
                    log("The mod file was not the new one after the swap, so the previous one was put back.");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
                {
                    log("The mod file was not the new one after the swap, and the previous one could not be put back (" + ex.Message + ").");
                }
                return FileProblem(latest, new IOException("the mod file was not the new one after the swap"));
            }
            try
            {
                File.WriteAllText(Path.Combine(s.StagingDir, InstalledNoteName), latest.Version + "\n" + Sha256(dll) + "\n");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                log("The note of what was installed could not be written (" + ex.Message + "); this build will not be moved back automatically if its release is withdrawn.");
            }
            return new Result(Outcome.Installed, latest.Version, "Shipbreaker Co-op " + latest.Version + " was installed. Restart the game to use it.", true);
        }

        /// <summary>
        /// True only if the updater's own note says it installed exactly this version and the mod file is still that
        /// file. A build copied in by hand, or by the installer, has no such note: the updater only undoes what it did.
        /// </summary>
        private static bool InstalledByUpdater(Settings s, string installed)
        {
            try
            {
                string path = Path.Combine(s.StagingDir, InstalledNoteName);
                if (!File.Exists(path) || new FileInfo(path).Length > 256)
                {
                    return false;
                }
                string[] lines = File.ReadAllText(path).Replace("\r", string.Empty).Split('\n');
                return lines.Length == 3 && lines[2].Length == 0 && lines[0] == installed && lines[1] == Sha256(File.ReadAllBytes(s.DllPath));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static Result FileProblem(UpdateRules.Release release, Exception ex)
        {
            return new Result(Outcome.Failed, release.Version, "Version " + release.Version + " could not be put in place, so the mod was left as it is (" + ex.Message
                + "). If this keeps happening, run the installer again.", true);
        }

        // ------------------------------------------------------------------ start guard

        /// <summary>True when the start before this one was marked as starting and never as running fine: it crashed or was killed early.</summary>
        public static bool LastStartEndedBadly(string stagingDir)
        {
            try
            {
                return !string.IsNullOrEmpty(stagingDir) && File.Exists(Path.Combine(stagingDir, StartedName));
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void MarkStarting(string stagingDir)
        {
            try
            {
                Directory.CreateDirectory(stagingDir);
                File.WriteAllBytes(Path.Combine(stagingDir, StartedName), new byte[0]);
            }
            catch (Exception)
            {
                // without the mark the next start is simply an ordinary one
            }
        }

        public static void MarkRunningFine(string stagingDir)
        {
            try
            {
                File.Delete(Path.Combine(stagingDir, StartedName));
            }
            catch (Exception)
            {
                // a mark that cannot be removed costs the next start one early update check, nothing more
            }
        }

        /// <summary>The one mod file inside the release zip, or null and why not.</summary>
        private static byte[] ModFileIn(byte[] zip, out string problem)
        {
            using (var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read))
            {
                ZipArchiveEntry found = null;
                int count = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (string.Equals(entry.FullName, PluginEntry, StringComparison.Ordinal))
                    {
                        found = entry;
                        count++;
                    }
                }
                if (count != 1)
                {
                    problem = "the download does not contain exactly one mod file";
                    return null;
                }
                if (found.Length < kMinDllBytes || found.Length > kMaxDllBytes)
                {
                    problem = "the mod file in the download has an implausible size";
                    return null;
                }
                var bytes = new byte[(int)found.Length];
                using (Stream s = found.Open())
                {
                    int got = 0;
                    while (got < bytes.Length)
                    {
                        int n = s.Read(bytes, got, bytes.Length - got);
                        if (n <= 0)
                        {
                            break;
                        }
                        got += n;
                    }
                    if (got != bytes.Length || s.ReadByte() != -1)
                    {
                        problem = "the mod file in the download is not the size the zip says";
                        return null;
                    }
                }
                if (bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                {
                    problem = "the mod file in the download is not a program file";
                    return null;
                }
                problem = null;
                return bytes;
            }
        }

        /// <summary>Runs a file step that a virus scanner may block for a moment: a few tries, then the last failure is thrown.</summary>
        private static void Retry(Action step)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    step();
                    return;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < kSwapAttempts)
                {
                    System.Threading.Thread.Sleep(kSwapRetryMs);
                }
            }
        }

        /// <summary>After a swap that failed: if the mod file is gone and the kept file is there, move it back. Nothing else is touched.</summary>
        private static void PutBackIfMissing(string dllPath, string previous, Action<string> log)
        {
            try
            {
                if (!File.Exists(dllPath) && File.Exists(previous))
                {
                    File.Move(previous, dllPath);
                    log("The mod file was put back as it was.");
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                log("The mod file could not be put back after a failed update: " + ex.Message);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // a leftover in the staging folder is overwritten by the next attempt
            }
        }

        private static Result Refuse(UpdateRules.Release release, string why)
        {
            return new Result(Outcome.Refused, release.Version, "Version " + release.Version + " was downloaded but not installed: " + why + ".", true);
        }

        private static string Describe(HttpsGetException ex)
        {
            return ex.Status > 0 ? "error " + ex.Status + ": " + ex.Message : ex.Message;
        }

        private static string Utf8(byte[] bytes)
        {
            return bytes == null ? null : Encoding.UTF8.GetString(bytes);
        }

        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                var sb = new StringBuilder(64);
                foreach (byte b in sha.ComputeHash(bytes))
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }
            return true;
        }
    }
}
