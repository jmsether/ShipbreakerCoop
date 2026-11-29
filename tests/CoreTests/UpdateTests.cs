using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ShipbreakerCoop.Tests
{
    /// <summary>The self-updater's engine-free parts: the JSON reader, the release rules and the whole update flow against a fake GitHub.</summary>
    internal static partial class Program
    {
        private const string kRepo = "example/ShipbreakerCoop";
        private const string kEntry = "BepInEx/plugins/ShipbreakerCoop/ShipbreakerCoop.dll";

        private static void UpdateTests()
        {
            MiniJsonTests();
            ReleaseRuleTests();
            UpdateFlowTests();
        }

        // ------------------------------------------------------------------ JSON

        private static object Json(string text)
        {
            return MiniJson.TryParse(text, out object value) ? value : "<invalid>";
        }

        private static bool Invalid(string text)
        {
            return !MiniJson.TryParse(text, out object value) && value == null;
        }

        private static void MiniJsonTests()
        {
            Check(Json("null") == null, "null reads as null");
            Check(true.Equals(Json("true")) && false.Equals(Json(" false ")), "true and false read as booleans, spaces around are fine");
            Check(12.5.Equals(Json("12.5")) && (-3.0).Equals(Json("-3")) && 1200.0.Equals(Json("1.2e3")) && 0.0.Equals(Json("0")), "numbers read as numbers");
            Same("a\"b\\c/d\n\t\u00e9\u20ac", Json("\"a\\\"b\\\\c\\/d\\n\\t\\u00e9\\u20AC\"") as string, "string escapes are decoded");
            Same("", Json("\"\"") as string, "an empty string is a string");
            var list = Json("[1, \"two\", [3], {}, null]") as List<object>;
            Check(list != null && list.Count == 5 && 1.0.Equals(list[0]) && "two".Equals(list[1]) && list[2] is List<object> && list[3] is Dictionary<string, object> && list[4] == null,
                "an array keeps its values in order");
            var obj = Json("{ \"a\": 1, \"b\": { \"c\": [true] }, \"d\": \"x\" }") as Dictionary<string, object>;
            Check(obj != null && obj.Count == 3 && 1.0.Equals(obj["a"]) && "x".Equals(obj["d"]) && true.Equals(((List<object>)((Dictionary<string, object>)obj["b"])["c"])[0]),
                "an object keeps its fields");
            Check(Json("[]") is List<object> && Json("{}") is Dictionary<string, object>, "empty arrays and objects are fine");

            // Anything that is not exactly JSON is refused whole: no partial result, no exception.
            foreach (string bad in new[]
            {
                null, "", " ", "nul", "True", "'a'", "\"a", "\"a\nb\"", "\"\\x\"", "\"\\u12\"", "\"\\u12G4\"", "01", "1.", ".5", "-", "+1", "1e", "NaN", "Infinity",
                "[", "]", "[1,]", "[1 2]", "[,1]", "{", "}", "{\"a\"}", "{\"a\":}", "{\"a\":1,}", "{a:1}", "{\"a\":1 \"b\":2}", "{\"a\":1,\"a\":2}",
                "1 2", "{} x", "[] []", "\uFEFF{}", "/* c */ 1", "\"a\" // c", "\"tab\tinside\"",
            })
            {
                Check(Invalid(bad), "not JSON, refused whole: " + (bad == null ? "(nothing)" : bad.Replace("\n", "\\n").Replace("\t", "\\t")));
            }
            Check(Json(new string('[', 32) + new string(']', 32)) is List<object>, "32 levels of nesting are read");
            Check(Invalid(new string('[', 33) + new string(']', 33)), "33 levels of nesting are refused");
            Check(Invalid(new string('[', 200000)), "a wall of open brackets is refused, not followed down");
            Check(Json("\"" + new string('x', MiniJson.MaxLength - 2) + "\"") is string, "a text of exactly the size limit is read");
            Check(Invalid("\"" + new string('x', MiniJson.MaxLength - 1) + "\""), "a text over the size limit is refused");

            // Cut a real answer short at every length: never an exception, and never accepted before it is whole.
            string release = ReleaseJson("v1.2.3", Asset("Mod_v1.2.3.zip", "v1.2.3", new string('a', 64), 1000));
            Check(Json(release) is Dictionary<string, object>, "a whole release answer is read");
            int accepted = 0, threw = 0;
            for (int i = 0; i < release.TrimEnd().Length; i++)
            {
                try
                {
                    if (MiniJson.TryParse(release.Substring(0, i), out object _))
                    {
                        accepted++;
                    }
                }
                catch (Exception)
                {
                    threw++;
                }
            }
            Check(accepted == 0 && threw == 0, "a release answer cut short anywhere is refused without an exception (" + accepted + " accepted, " + threw + " exceptions)");

            // Noise: thousands of random texts made of JSON's own characters must never throw.
            var random = new Random(12345);
            const string alphabet = "{}[]\",:\\ntrue0123456789.-+eEu \t\n\"\"\"{{[[null";
            threw = 0;
            for (int n = 0; n < 20000; n++)
            {
                var sb = new StringBuilder();
                int length = random.Next(0, 40);
                for (int i = 0; i < length; i++)
                {
                    sb.Append(alphabet[random.Next(alphabet.Length)]);
                }
                try
                {
                    MiniJson.TryParse(sb.ToString(), out object _);
                }
                catch (Exception)
                {
                    threw++;
                }
            }
            Check(threw == 0, "random noise never makes the reader throw (" + threw + " exceptions)");
        }

        // ------------------------------------------------------------------ release rules

        private static string Asset(string name, string tag, string sha, long size, string repo = kRepo, string url = null)
        {
            return "{ \"url\": \"https://api.github.com/x\", \"name\": \"" + name + "\", \"state\": \"uploaded\", \"size\": " + size
                + ", \"digest\": " + (sha == null ? "null" : "\"sha256:" + sha + "\"")
                + ", \"browser_download_url\": \"" + (url ?? "https://github.com/" + repo + "/releases/download/" + tag + "/" + name) + "\" }";
        }

        private static string ReleaseJson(string tag, string assets, bool prerelease = false, bool draft = false)
        {
            return "{\n  \"url\": \"https://api.github.com/y\",\n  \"tag_name\": \"" + tag + "\",\n  \"name\": \"A release \\u2014 notes\",\n  \"draft\": " + (draft ? "true" : "false")
                + ",\n  \"prerelease\": " + (prerelease ? "true" : "false") + ",\n  \"assets\": [ " + assets + " ],\n  \"body\": \"text with \\\"quotes\\\" and a { brace\"\n}\n";
        }

        private static string Why(string json)
        {
            UpdateRules.TryReadRelease(json, kRepo, out UpdateRules.Release release, out string why);
            return release == null ? why : "ok";
        }

        private static void ReleaseRuleTests()
        {
            // Versions are compared number by number.
            Check(UpdateRules.CompareVersions("0.5.7", "0.5.7") == 0, "equal versions compare equal");
            Check(UpdateRules.CompareVersions("0.5.7", "0.5.8") < 0 && UpdateRules.CompareVersions("0.5.8", "0.5.7") > 0, "a higher last number is newer");
            Check(UpdateRules.CompareVersions("0.5.10", "0.5.9") > 0, "10 is newer than 9, not older as text would say");
            Check(UpdateRules.CompareVersions("0.5.4.1", "0.5.4") > 0 && UpdateRules.CompareVersions("0.5.4", "0.5.4.1") < 0, "an extra part makes a version newer");
            Check(UpdateRules.CompareVersions("0.5.4.0", "0.5.4") == 0 && UpdateRules.CompareVersions("1", "1.0.0") == 0, "trailing zero parts change nothing");
            Check(UpdateRules.CompareVersions("0.05.7", "0.5.7") == 0, "leading zeros change nothing");
            Check(UpdateRules.CompareVersions("1.0", "0.99.99") > 0, "the first number counts most");
            Check(UpdateRules.CompareVersions("99999999999999999999", "9999999999999999999") > 0, "numbers too long for an integer still compare by size");
            Check(UpdateRules.CompareVersions("1..2", "1.0.2") == 0, "an empty part counts as zero");

            // A release answer is read the way the installer reads it.
            string sha = new string('a', 64);
            string good = ReleaseJson("v1.2.3", Asset("Mod_v1.2.3.zip", "v1.2.3", sha, 1000));
            Check(UpdateRules.TryReadRelease(good, kRepo, out UpdateRules.Release r, out string _) && r.Version == "1.2.3" && r.Tag == "v1.2.3" && !r.Prerelease
                && r.ZipUrl == "https://github.com/example/ShipbreakerCoop/releases/download/v1.2.3/Mod_v1.2.3.zip" && r.ZipSha256 == sha && r.ZipSize == 1000,
                "a normal release answer gives the version, the download address, the checksum and the size");
            Check(UpdateRules.TryReadRelease(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", "ABCDEF" + new string('0', 58), 5)), kRepo, out r, out string _) && r.ZipSha256 == "abcdef" + new string('0', 58),
                "a checksum in capitals is accepted and kept in small letters");
            Check(UpdateRules.TryReadRelease(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5), prerelease: true), kRepo, out r, out string _) && r.Prerelease, "a prerelease is marked as one");
            Check(UpdateRules.TryReadRelease(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5), draft: true), kRepo, out r, out string _) && r.Prerelease, "a draft counts as a prerelease");
            string source = Asset("Mod-source.zip", "v1.2.3", sha, 5), pluginOnly = Asset("Mod_PluginOnly.zip", "v1.2.3", sha, 5), text = Asset("notes.txt", "v1.2.3", sha, 5);
            Check(UpdateRules.TryReadRelease(ReleaseJson("v1.2.3", source + ", " + text + ", " + pluginOnly + ", " + Asset("Mod.ZIP", "v1.2.3", sha, 7)), kRepo, out r, out string _) && r.ZipSize == 7,
                "the download is the first zip that is neither a source nor a plugin-only archive, as in the installer");

            Check(UpdateRules.TryReadRelease(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, repo: "Example/shipbreakercoop")), kRepo, out r, out string _),
                "GitHub spelling the repository's name with other capitals is accepted, as in the installer");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, url: "https://github.com/" + kRepo + "/releases/download/V1.2.3/Mod.zip"))), "the tag in the address must be exactly the release's");
            Check(UpdateRules.TryReadRelease(ReleaseJson("v1.2.3", Asset("First.zip", "v1.2.3", sha, 11) + ", " + Asset("Second.zip", "v1.2.3", sha, 22)), kRepo, out r, out string _) && r.ZipSize == 11,
                "of two mod zips the first one is the download, as in the installer");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, repo: "exampla/ShipbreakerCoop"))), "another owner whose name is just as long is refused");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, url: "https://github.org/" + kRepo + "/releases/download/v1.2.3/Mod.zip"))), "another site whose name is just as long is refused");
            Same("GitHub lists no SHA-256 checksum for the download", Why(good.Replace("sha256:", "sha512:")), "a checksum of another kind is refused, whatever its length");
            foreach (string repository in new[] { "owner/name", "Own-er_1/na.me-2" })
            {
                Check(UpdateRules.IsRepository(repository), "a repository name: " + repository);
            }
            foreach (string repository in new[] { null, "", "name", "/name", "owner/", "a/b/c", "a b/c", "a/b c", "../name", "owner/..", "./name", "owner/name?x", "owner/name#x", "owner/na+me", "own%2Fer/name", "owner\\name" })
            {
                Check(!UpdateRules.IsRepository(repository), "not a repository name: " + (repository ?? "(nothing)"));
            }
            Same("the answer is not JSON", Why("{ not json"), "an answer that is not JSON is refused");
            Same("the answer is not a release", Why("[1, 2]"), "an answer that is not an object is refused");
            Same("the release has no usable version tag", Why(ReleaseJson("latest", Asset("Mod.zip", "latest", sha, 5))), "a tag that is not a version is refused");
            Same("the release has no usable version tag", Why(ReleaseJson("v1.2.3-beta", Asset("Mod.zip", "v1.2.3-beta", sha, 5))), "a tag with letters is refused");
            Same("the release has no usable version tag", Why(good.Replace("\"tag_name\": \"v1.2.3\"", "\"tag_name\": 123")), "a tag that is not text is refused");
            Same("the release has no mod download", Why(ReleaseJson("v1.2.3", source + ", " + text)), "a release without a mod zip is refused");
            Same("the release has no mod download", Why(ReleaseJson("v1.2.3", "")), "a release without files is refused");
            Same("the release has no mod download", Why(good.Replace("\"assets\": [", "\"assets\": 5, \"other\": [")), "files that are not a list are refused");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, repo: "someone/else"))), "a download from another repository is refused");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, url: "http://github.com/" + kRepo + "/releases/download/v1.2.3/Mod.zip"))), "a download without https is refused");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, url: "https://github.com.evil.example/" + kRepo + "/releases/download/v1.2.3/Mod.zip"))), "a look-alike host is refused");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.2", sha, 5))), "a download filed under another tag is refused");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, url: "https://github.com/" + kRepo + "/releases/download/v1.2.3/Mod.zip?x=1"))), "a download address with extras is refused");
            Same("the download address is not this mod's release page", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 5, url: "https://github.com/" + kRepo + "/releases/download/v1.2.3/../Mod.zip"))), "a download address that climbs out of the release is refused");
            Same("GitHub lists no SHA-256 checksum for the download", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", null, 5))), "a download without a checksum is refused");
            Same("GitHub lists no SHA-256 checksum for the download", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", new string('a', 63), 5))), "a checksum that is too short is refused");
            Same("GitHub lists no SHA-256 checksum for the download", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", new string('g', 64), 5))), "a checksum that is not hexadecimal is refused");
            Same("the download's size is missing or out of range", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, 0))), "an empty download is refused");
            Same("the download's size is missing or out of range", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, UpdateRules.MaxZipBytes + 1L))), "a download over the size limit is refused");
            Same("the download's size is missing or out of range", Why(good.Replace("\"size\": 1000", "\"size\": \"big\"")), "a size that is not a number is refused");
            Same("the download's size is missing or out of range", Why(good.Replace("\"size\": 1000", "\"size\": 1000.5")), "a size that is not a whole number is refused");
            Same("ok", Why(ReleaseJson("v1.2.3", Asset("Mod.zip", "v1.2.3", sha, UpdateRules.MaxZipBytes))), "a download of exactly the size limit is accepted");
            Check(!UpdateRules.TryReadRelease(null, kRepo, out r, out string _) && r == null && !UpdateRules.TryReadRelease(good, null, out r, out string _) && !UpdateRules.TryReadRelease(good, "not a repo", out r, out string _),
                "no answer, or no proper repository name, is refused");
        }

        // ------------------------------------------------------------------ the whole flow against a fake GitHub

        /// <summary>Stands in for GitHub: answers by address, records what was asked, can fail the way a network does.</summary>
        private sealed class FakeHttps : IHttpsGet
        {
            public readonly Dictionary<string, byte[]> Pages = new Dictionary<string, byte[]>();
            public readonly Dictionary<string, HttpsGetException> Failures = new Dictionary<string, HttpsGetException>();
            public readonly List<string> Asked = new List<string>();

            public byte[] Get(string url, int maxBytes)
            {
                Asked.Add(url);
                if (Failures.TryGetValue(url, out HttpsGetException failure))
                {
                    throw failure;
                }
                if (!Pages.TryGetValue(url, out byte[] page))
                {
                    throw new HttpsGetException("not found", 404);
                }
                if (page.Length > maxBytes)
                {
                    throw new HttpsGetException("the answer is larger than " + maxBytes + " bytes", 0, true);
                }
                return page;
            }
        }

        private static byte[] FakeDll(string marker, int size = 40000)
        {
            var bytes = new byte[size];
            bytes[0] = (byte)'M';
            bytes[1] = (byte)'Z';
            Encoding.ASCII.GetBytes(marker).CopyTo(bytes, 2);
            return bytes;
        }

        private static byte[] Zip(params KeyValuePair<string, byte[]>[] entries)
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    foreach (KeyValuePair<string, byte[]> e in entries)
                    {
                        using (Stream s = zip.CreateEntry(e.Key).Open())
                        {
                            s.Write(e.Value, 0, e.Value.Length);
                        }
                    }
                }
                return ms.ToArray();
            }
        }

        private static KeyValuePair<string, byte[]> File_(string name, byte[] bytes)
        {
            return new KeyValuePair<string, byte[]>(name, bytes);
        }

        private static string Sha(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        /// <summary>One game folder on disk with the mod installed, and a fake GitHub that has a latest release.</summary>
        private sealed class World : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "sbc-update-test-" + Guid.NewGuid().ToString("N"));
            public readonly string Dll, Staging;
            public readonly FakeHttps Http = new FakeHttps();
            public readonly List<string> Log = new List<string>();
            public readonly byte[] Installed;
            public string LatestUrl => "https://api.github.com/repos/" + kRepo + "/releases/latest";

            public World(string installedMarker = "old build")
            {
                Dll = Path.Combine(Path.Combine(Root, "plugins"), "ShipbreakerCoop.dll");
                Staging = Path.Combine(Root, "cache");
                Directory.CreateDirectory(Path.GetDirectoryName(Dll));
                Installed = FakeDll(installedMarker);
                File.WriteAllBytes(Dll, Installed);
            }

            /// <summary>Publishes a release as "latest": its zip holds the given mod file plus the loader files a real zip has.</summary>
            public byte[] Publish(string version, byte[] dll, string digestOverride = null, byte[] zipOverride = null, bool prerelease = false)
            {
                byte[] zip = zipOverride ?? Zip(File_("winhttp.dll", new byte[100]), File_(kEntry, dll), File_("changelog.txt", new byte[10]));
                string name = "ShipbreakerCoop_v" + version + ".zip", tag = "v" + version;
                Http.Pages[LatestUrl] = Encoding.UTF8.GetBytes(ReleaseJson(tag, Asset(name, tag, digestOverride ?? Sha(zip), zip.Length), prerelease));
                Http.Pages["https://github.com/" + kRepo + "/releases/download/" + tag + "/" + name] = zip;
                return zip;
            }

            public void OwnRelease(string version, bool prerelease)
            {
                string tag = "v" + version;
                Http.Pages["https://api.github.com/repos/" + kRepo + "/releases/tags/" + tag] =
                    Encoding.UTF8.GetBytes(ReleaseJson(tag, Asset("ShipbreakerCoop_" + tag + ".zip", tag, new string('b', 64), 123), prerelease));
            }

            public SelfUpdateCore.Result Run(string installedVersion, string oldestInstallable = "1.0.0", Func<bool> stillWanted = null)
            {
                return SelfUpdateCore.Run(new SelfUpdateCore.Settings { Repo = kRepo, InstalledVersion = installedVersion, DllPath = Dll, StagingDir = Staging, OldestInstallable = oldestInstallable, StillWanted = stillWanted }, Http, Log.Add);
            }

            public bool Untouched => File.ReadAllBytes(Dll).SequenceEqual(Installed) && (!Directory.Exists(Staging) || Directory.GetFiles(Staging).Length == 0);

            public string[] StagingFiles => Directory.Exists(Staging) ? Directory.GetFiles(Staging).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray() : new string[0];

            /// <summary>The state after the updater itself installed `version` here earlier: its file in place and the note that says so.</summary>
            public void InstalledByUpdater(string version, byte[] dll)
            {
                Publish(version, dll);
                SelfUpdateCore.Result r = Run("0.0.1");
                if (r.Outcome != SelfUpdateCore.Outcome.Installed)
                {
                    throw new InvalidOperationException("test setup: " + r.Outcome + " " + r.Message);
                }
                Http.Asked.Clear();
            }

            public void Dispose()
            {
                try
                {
                    Directory.Delete(Root, true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // a temp folder that cannot be removed right now is not a test failure
                }
            }
        }

        private static void UpdateFlowTests()
        {
            byte[] newer = FakeDll("new build");

            // Same version: nothing to do, and nothing but the one question is asked.
            using (var w = new World())
            {
                w.Publish("1.0.0", newer);
                SelfUpdateCore.Result r = w.Run("1.0.0");
                Check(r.Outcome == SelfUpdateCore.Outcome.UpToDate && w.Untouched && w.Http.Asked.Count == 1, "the latest version is already installed: nothing is downloaded or changed (" + r.Outcome + ")");
            }

            // Older than the latest release: download, check, swap in one step, keep the old file as a backup.
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r = w.Run("1.0.0");
                Check(r.Outcome == SelfUpdateCore.Outcome.Installed && r.Version == "1.0.1", "an older build installs the latest release (" + r.Outcome + ": " + r.Message + ")");
                Check(File.ReadAllBytes(w.Dll).SequenceEqual(newer), "the mod file now is the one from the release");
                Check(w.StagingFiles.SequenceEqual(new[] { SelfUpdateCore.InstalledNoteName, SelfUpdateCore.PreviousName }) && File.ReadAllBytes(Path.Combine(w.Staging, SelfUpdateCore.PreviousName)).SequenceEqual(w.Installed),
                    "the staging folder keeps the replaced mod file and a note of what was installed, nothing else (" + string.Join(", ", w.StagingFiles) + ")");
                Check(Directory.GetFiles(Path.GetDirectoryName(w.Dll)).Length == 1, "nothing extra is left next to the mod, where the mod loader would look at it");
                Check(r.Notice && r.Message.Contains("1.0.1") && r.Message.ToLowerInvariant().Contains("restart"), "the player is told the version and to restart: " + r.Message);
                Same("1.0.1\n" + Sha(newer) + "\n", File.ReadAllText(Path.Combine(w.Staging, SelfUpdateCore.InstalledNoteName)).Replace("\r", ""), "the note records the version and the mod file's checksum");

                // The same game started again before... no: the next start runs the new build; asking again changes nothing.
                SelfUpdateCore.Result again = w.Run("1.0.1");
                Check(again.Outcome == SelfUpdateCore.Outcome.UpToDate && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "the next start finds itself up to date");
            }

            // A second update replaces the kept backup instead of piling files up.
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                w.Run("1.0.0");
                byte[] newest = FakeDll("newest build");
                w.Publish("1.0.2", newest);
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.Installed && File.ReadAllBytes(w.Dll).SequenceEqual(newest) && w.StagingFiles.Length == 2
                    && File.ReadAllBytes(Path.Combine(w.Staging, SelfUpdateCore.PreviousName)).SequenceEqual(newer), "a later update keeps only the build it replaced");
            }

            // A leftover from an attempt that was cut off does not get in the way.
            using (var w = new World())
            {
                Directory.CreateDirectory(w.Staging);
                File.WriteAllBytes(Path.Combine(w.Staging, SelfUpdateCore.StagedName), new byte[] { 1, 2, 3 });
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r = w.Run("1.0.0");
                Check(r.Outcome == SelfUpdateCore.Outcome.Installed && File.ReadAllBytes(w.Dll).SequenceEqual(newer) && !File.Exists(Path.Combine(w.Staging, SelfUpdateCore.StagedName)),
                    "a half-written file from an earlier attempt is replaced, not installed");
            }

            // The release's mod file is the one already here (a release whose build reports another version): no rewrite, no loop of installs.
            using (var w = new World())
            {
                w.Publish("1.0.1", w.Installed);
                SelfUpdateCore.Result r = w.Run("1.0.0");
                Check(r.Outcome == SelfUpdateCore.Outcome.UpToDate && w.Untouched, "a release whose mod file is byte for byte the installed one changes nothing (" + r.Outcome + ")");
            }

            // Newer than the latest release. A build is only ever moved back when the updater itself installed it
            // (its note says so and still matches the file) and GitHub says that release is gone or withdrawn.
            byte[] older = FakeDll("the release before");
            using (var w = new World())
            {
                w.Publish("1.0.0", older);
                SelfUpdateCore.Result r = w.Run("1.0.1"); // hand-copied: no note, and no release exists for 1.0.1
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && !r.Notice && w.Untouched, "a build that was never published is left alone (" + r.Outcome + ")");
                Check(w.Http.Asked.Count == 1, "and nothing is asked about its release, since the updater did not install it");
            }
            using (var w = new World())
            {
                w.Publish("1.0.0", older);
                w.OwnRelease("1.0.1", prerelease: true); // a prerelease being tried out by hand
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && w.Untouched, "a prerelease copied in by hand is not mistaken for a withdrawn release (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                w.Publish("1.0.0", older);
                w.OwnRelease("1.0.1", prerelease: true); // withdrawn: flagged as a prerelease after it went out
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.Installed && r.Version == "1.0.0" && File.ReadAllBytes(w.Dll).SequenceEqual(older), "a release the updater installed and GitHub then withdrew is rolled back (" + r.Outcome + ": " + r.Message + ")");
                Check(w.Http.Asked.Count == 3 && w.Http.Asked[1].EndsWith("/releases/tags/v1.0.1"), "it asked about its own release before going back");
                Same("1.0.0\n" + Sha(older) + "\n", File.ReadAllText(Path.Combine(w.Staging, SelfUpdateCore.InstalledNoteName)).Replace("\r", ""), "the note now records the version it went back to");
            }
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                w.Publish("1.0.0", older); // and no release answers for v1.0.1 any more: it was deleted
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.Installed && File.ReadAllBytes(w.Dll).SequenceEqual(older), "a release the updater installed and that was then deleted is rolled back too (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                w.Publish("1.0.0", older);
                w.OwnRelease("1.0.1", prerelease: false); // published and not withdrawn: "latest" is merely out of date
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "a stale answer about the latest release never moves a published build back (" + r.Outcome + ")");
            }
            foreach (int status in new[] { 0, 403, 429, 500 })
            {
                using (var w = new World())
                {
                    w.InstalledByUpdater("1.0.1", newer);
                    w.Publish("1.0.0", older);
                    w.Http.Failures["https://api.github.com/repos/" + kRepo + "/releases/tags/v1.0.1"] = new HttpsGetException("no answer", status);
                    SelfUpdateCore.Result r = w.Run("1.0.1");
                    Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "when its own release cannot be looked up (" + status + "), a newer build is left alone (" + r.Outcome + ")");
                }
            }
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                w.Publish("1.0.0", older);
                w.Http.Pages["https://api.github.com/repos/" + kRepo + "/releases/tags/v1.0.1"] = Encoding.UTF8.GetBytes("{ \"prerelease\": tr");
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "an unreadable answer about its own release is not taken as 'withdrawn' (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                w.Publish("1.0.0", older);
                w.OwnRelease("1.0.2", prerelease: true); // the answer is about another release than the one asked for
                w.Http.Pages["https://api.github.com/repos/" + kRepo + "/releases/tags/v1.0.1"] = w.Http.Pages["https://api.github.com/repos/" + kRepo + "/releases/tags/v1.0.2"];
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "an answer about a different release is not taken as 'withdrawn' (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                File.WriteAllBytes(w.Dll, FakeDll("a build copied over it by hand")); // the note no longer describes the file
                w.Publish("1.0.0", older);
                w.OwnRelease("1.0.1", prerelease: true);
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && w.Http.Asked.Count == 1, "a note that no longer matches the mod file gives no right to move the build back (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                w.Publish("1.0.0", older);
                w.OwnRelease("1.0.2", prerelease: true);
                SelfUpdateCore.Result r = w.Run("1.0.2"); // the note is about 1.0.1, the running build says 1.0.2
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && w.Http.Asked.Count == 1, "a note about another version gives no right to move the build back (" + r.Outcome + ")");
            }
            foreach (string note in new[] { "", "1.0.1", "1.0.1\nnot a checksum\n", "\n\n\n", new string('x', 5000), "1.0.1\n" + Sha(newer), "1.0.1\n" + Sha(newer) + "\nand more\n", "1.0.1\n" + Sha(newer) + "\n\n" })
            {
                using (var w = new World())
                {
                    w.InstalledByUpdater("1.0.1", newer);
                    File.WriteAllText(Path.Combine(w.Staging, SelfUpdateCore.InstalledNoteName), note);
                    w.Publish("1.0.0", older);
                    w.OwnRelease("1.0.1", prerelease: true);
                    SelfUpdateCore.Result r = w.Run("1.0.1");
                    Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "a damaged note gives no right to move the build back (" + r.Outcome + ")");
                }
            }

            // Never to a version from before the mod could update itself: from there no later fix would arrive.
            using (var w = new World())
            {
                w.InstalledByUpdater("1.0.1", newer);
                w.Publish("0.9.0", older);
                w.OwnRelease("1.0.1", prerelease: true);
                SelfUpdateCore.Result r = w.Run("1.0.1");
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && File.ReadAllBytes(w.Dll).SequenceEqual(newer) && w.Http.Asked.Count == 1,
                    "a withdrawn release is not rolled back to a version without the updater (" + r.Outcome + ": " + r.Message + ")");
            }
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r = w.Run("1.0.0", oldestInstallable: "1.0.2");
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && w.Untouched, "no release from before the updater existed is ever installed, in either direction (" + r.Outcome + ")");
            }

            // The network is not there, or says no.
            foreach (int status in new[] { 0, 403, 404, 429, 503 })
            {
                using (var w = new World())
                {
                    w.Http.Failures[w.LatestUrl] = new HttpsGetException("no answer", status);
                    SelfUpdateCore.Result r = w.Run("1.0.0");
                    Check(r.Outcome == SelfUpdateCore.Outcome.NoAnswer && !r.Notice && w.Untouched && w.Http.Asked.Count == 1, "no answer from GitHub (" + status + ") changes nothing and is not announced (" + r.Outcome + ")");
                }
            }
            using (var w = new World())
            {
                byte[] zip = w.Publish("1.0.1", newer);
                w.Http.Failures["https://github.com/" + kRepo + "/releases/download/v1.0.1/ShipbreakerCoop_v1.0.1.zip"] = new HttpsGetException("connection lost", 0);
                SelfUpdateCore.Result r = w.Run("1.0.0");
                Check(r.Outcome == SelfUpdateCore.Outcome.NoAnswer && !r.Notice && w.Untouched, "a download that fails changes nothing and is not announced (" + r.Outcome + ")");
            }

            // Anything that does not pass its check is refused whole.
            // An answer that is not GitHub's (a hotel Wi-Fi sign-in page) is refused quietly: it says nothing about the release.
            foreach (KeyValuePair<string, Action<World>> c in new[]
            {
                File2("an answer that is not a release", w => w.Http.Pages[w.LatestUrl] = Encoding.UTF8.GetBytes("<html>Sign in to the hotel Wi-Fi</html>")),
                File2("a latest release that is marked prerelease", w => w.Publish("1.0.1", newer, prerelease: true)),
            })
            {
                using (var w = new World())
                {
                    c.Value(w);
                    SelfUpdateCore.Result r = w.Run("1.0.0");
                    Check(r.Outcome == SelfUpdateCore.Outcome.Refused && !r.Notice && w.Untouched && w.Http.Asked.Count == 1, c.Key + " is refused quietly and nothing is downloaded (" + r.Outcome + ": " + r.Message + ")");
                }
            }
            // A download that fails its checks means the release itself is wrong: refused, and the player is told.
            var refused = new List<KeyValuePair<string, Action<World>>>
            {
                File2("a zip that does not match GitHub's checksum", w => w.Publish("1.0.1", newer, digestOverride: new string('c', 64))),
                File2("a zip one byte different from what was checksummed", w =>
                {
                    byte[] zip = w.Publish("1.0.1", newer);
                    byte[] tampered = (byte[])zip.Clone();
                    tampered[tampered.Length / 2] ^= 1;
                    w.Http.Pages["https://github.com/" + kRepo + "/releases/download/v1.0.1/ShipbreakerCoop_v1.0.1.zip"] = tampered;
                }),
                File2("a download smaller than GitHub lists", w =>
                {
                    byte[] zip = w.Publish("1.0.1", newer);
                    w.Http.Pages[w.LatestUrl] = Encoding.UTF8.GetBytes(ReleaseJson("v1.0.1", Asset("ShipbreakerCoop_v1.0.1.zip", "v1.0.1", Sha(zip), zip.Length + 1)));
                }),
                File2("a download larger than GitHub lists", w =>
                {
                    byte[] zip = w.Publish("1.0.1", newer);
                    w.Http.Pages[w.LatestUrl] = Encoding.UTF8.GetBytes(ReleaseJson("v1.0.1", Asset("ShipbreakerCoop_v1.0.1.zip", "v1.0.1", Sha(zip), zip.Length - 5)));
                }),
                File2("a zip with the mod file's name in other capitals", w => w.Publish("1.0.1", newer, zipOverride: Zip(File_(kEntry.ToLowerInvariant(), newer)))),
                File2("a mod file that is implausibly large", w => w.Publish("1.0.1", newer, zipOverride: Zip(File_(kEntry, FakeDll("huge", 33 * 1024 * 1024))))),
                File2("a download that is not a zip", w => w.Publish("1.0.1", newer, zipOverride: Encoding.ASCII.GetBytes("this is not a zip archive at all"))),
                File2("a zip without the mod file", w => w.Publish("1.0.1", newer, zipOverride: Zip(File_("winhttp.dll", new byte[100]), File_("readme.txt", new byte[10])))),
                File2("a zip with the mod file under another folder", w => w.Publish("1.0.1", newer, zipOverride: Zip(File_("plugins/ShipbreakerCoop/ShipbreakerCoop.dll", newer)))),
                File2("a zip with two files under the mod's name", w => w.Publish("1.0.1", newer, zipOverride: Zip(File_(kEntry, newer), File_(kEntry, FakeDll("other"))))),
                File2("a mod file that is not a program file", w => w.Publish("1.0.1", newer, zipOverride: Zip(File_(kEntry, Encoding.ASCII.GetBytes(new string('x', 40000)))))),
                File2("a mod file that is implausibly small", w => w.Publish("1.0.1", newer, zipOverride: Zip(File_(kEntry, FakeDll("tiny", 100))))),
            };
            foreach (KeyValuePair<string, Action<World>> c in refused)
            {
                using (var w = new World())
                {
                    c.Value(w);
                    SelfUpdateCore.Result r = w.Run("1.0.0");
                    Check(r.Outcome == SelfUpdateCore.Outcome.Refused && r.Notice && w.Untouched, c.Key + " is refused, announced, and nothing is changed (" + r.Outcome + ": " + r.Message + ")");
                }
            }

            // The file to replace must be the mod's own.
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                string other = Path.Combine(Path.GetDirectoryName(w.Dll), "SomethingElse.dll");
                File.WriteAllBytes(other, w.Installed);
                SelfUpdateCore.Result r = SelfUpdateCore.Run(new SelfUpdateCore.Settings { Repo = kRepo, InstalledVersion = "1.0.0", DllPath = other, StagingDir = w.Staging }, w.Http, w.Log.Add);
                Check(r.Outcome == SelfUpdateCore.Outcome.Failed && w.Http.Asked.Count == 0 && File.ReadAllBytes(other).SequenceEqual(w.Installed), "a file that is not named like the mod is never replaced, and nothing is asked (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                File.Delete(w.Dll);
                SelfUpdateCore.Result r = w.Run("1.0.0");
                Check(r.Outcome == SelfUpdateCore.Outcome.Failed && w.Http.Asked.Count == 0 && !File.Exists(w.Dll), "with no mod file where it should be, nothing is asked or written (" + r.Outcome + ")");
            }
            foreach (string version in new[] { null, "", "dev", "1.0-beta" })
            {
                using (var w = new World())
                {
                    w.Publish("1.0.1", newer);
                    SelfUpdateCore.Result r = w.Run(version);
                    Check(r.Outcome == SelfUpdateCore.Outcome.Failed && w.Untouched && w.Http.Asked.Count == 0, "a build that does not know its own version ('" + version + "') updates nothing (" + r.Outcome + ")");
                }
            }

            // The mod file is in use by something else (antivirus, another program): the swap fails, the old file stays.
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r;
                using (new FileStream(w.Dll, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    r = w.Run("1.0.0");
                }
                Check(r.Outcome == SelfUpdateCore.Outcome.Failed && r.Notice && File.ReadAllBytes(w.Dll).SequenceEqual(w.Installed) && w.StagingFiles.Length == 0, "when the mod file cannot even be read, nothing is written and the player is told (" + r.Outcome + ": " + r.Message + ")");
                Check(r.Message.ToLowerInvariant().Contains("installer"), "and is pointed to the installer: " + r.Message);
            }

            // The start guard: a start that never reached "running fine" is noticed by the next one.
            using (var w = new World())
            {
                Check(!SelfUpdateCore.LastStartEndedBadly(w.Staging), "a first start has no bad start before it");
                SelfUpdateCore.MarkStarting(w.Staging);
                Check(SelfUpdateCore.LastStartEndedBadly(w.Staging), "a start that was never marked as running fine counts as having ended badly");
                SelfUpdateCore.MarkRunningFine(w.Staging);
                Check(!SelfUpdateCore.LastStartEndedBadly(w.Staging), "once marked as running fine, the next start is an ordinary one");
                SelfUpdateCore.MarkRunningFine(w.Staging);
                Check(!SelfUpdateCore.LastStartEndedBadly(w.Staging), "marking it twice changes nothing");
                Check(!Throws(() => SelfUpdateCore.MarkStarting(null)) && !Throws(() => SelfUpdateCore.MarkRunningFine("")) && !SelfUpdateCore.LastStartEndedBadly(null)
                    && !Throws(() => SelfUpdateCore.MarkStarting(Path.Combine(w.Dll, "not-a-folder"))), "the guard never throws, even with no usable folder");
                Check(w.StagingFiles.Length == 0, "the guard leaves nothing behind after a good start");
            }

            // The mod file can be read but not replaced (another program holds it): the swap is tried a few times, then given up cleanly.
            if (Path.DirectorySeparatorChar != '/') // Windows only: elsewhere a file that is open can still be replaced
            {
                using (var w = new World())
                {
                    w.Publish("1.0.1", newer);
                    SelfUpdateCore.Result r;
                    using (new FileStream(w.Dll, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        r = w.Run("1.0.0");
                    }
                    Check(r.Outcome == SelfUpdateCore.Outcome.Failed && r.Notice && File.ReadAllBytes(w.Dll).SequenceEqual(w.Installed) && w.StagingFiles.Length == 0,
                        "a swap that cannot be made leaves the mod file as it was and no half-finished files (" + r.Outcome + ": " + r.Message + "; " + string.Join(", ", w.StagingFiles) + ")");
                }
            }

            // A file that is held only for a moment (a virus scanner looking at it): the swap is tried again and goes through.
            if (Path.DirectorySeparatorChar != '/')
            {
                using (var w = new World())
                {
                    w.Publish("1.0.1", newer);
                    var hold = new FileStream(w.Dll, FileMode.Open, FileAccess.Read, FileShare.Read);
                    SelfUpdateCore.Result r;
                    using (new System.Threading.Timer(state => hold.Dispose(), null, 300, System.Threading.Timeout.Infinite))
                    {
                        r = w.Run("1.0.0");
                    }
                    hold.Dispose();
                    Check(r.Outcome == SelfUpdateCore.Outcome.Installed && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "a mod file that is held for a moment is replaced on a later try (" + r.Outcome + ": " + r.Message + ")");
                }
            }

            // Switched off while the check is running: it stops before the download, or at the latest before the swap.
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r = w.Run("1.0.0", stillWanted: () => w.Http.Asked.Count < 1);
                Check(r.Outcome == SelfUpdateCore.Outcome.SwitchedOff && !r.Notice && w.Untouched && w.Http.Asked.Count == 1, "switched off after asking: nothing is downloaded (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r = w.Run("1.0.0", stillWanted: () => w.Http.Asked.Count < 2);
                Check(r.Outcome == SelfUpdateCore.Outcome.SwitchedOff && w.Untouched && w.Http.Asked.Count == 2, "switched off during the download: nothing is written or swapped (" + r.Outcome + ")");
            }
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r = w.Run("1.0.0", stillWanted: () => { throw new InvalidOperationException("setting unreadable"); });
                Check(r.Outcome != SelfUpdateCore.Outcome.Installed && w.Untouched, "if the setting cannot be read, nothing is installed (" + r.Outcome + ")");
            }

            // The floor as shipped: no settings override, so the first self-updating version is 0.5.8.
            using (var w = new World())
            {
                w.Publish("0.5.7", newer);
                SelfUpdateCore.Result r = SelfUpdateCore.Run(new SelfUpdateCore.Settings { Repo = kRepo, InstalledVersion = "0.5.6", DllPath = w.Dll, StagingDir = w.Staging }, w.Http, w.Log.Add);
                Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && w.Untouched, "as shipped, a latest release older than 0.5.8 is never installed (" + r.Outcome + ")");
                w.Publish("0.5.8", newer);
                r = SelfUpdateCore.Run(new SelfUpdateCore.Settings { Repo = kRepo, InstalledVersion = "0.5.6", DllPath = w.Dll, StagingDir = w.Staging }, w.Http, w.Log.Add);
                Check(r.Outcome == SelfUpdateCore.Outcome.Installed && r.Version == "0.5.8", "as shipped, 0.5.8 itself can be installed (" + r.Outcome + ")");
            }
            foreach (string floor in new[] { null, "", "dev" })
            {
                using (var w = new World())
                {
                    w.Publish("1.0.1", newer);
                    SelfUpdateCore.Result r = w.Run("1.0.0", oldestInstallable: floor);
                    Check(r.Outcome == SelfUpdateCore.Outcome.KeptNewerBuild && w.Untouched, "without a usable floor ('" + floor + "') nothing is installed (" + r.Outcome + ")");
                }
            }

            // A log that throws does not change the outcome.
            using (var w = new World())
            {
                w.Publish("1.0.1", newer);
                SelfUpdateCore.Result r = null;
                bool threw = Throws(() => r = SelfUpdateCore.Run(new SelfUpdateCore.Settings { Repo = kRepo, InstalledVersion = "1.0.0", DllPath = w.Dll, StagingDir = w.Staging, OldestInstallable = "1.0.0" }, w.Http, text => { throw new InvalidOperationException("log is broken"); }));
                Check(!threw && r != null && r.Outcome == SelfUpdateCore.Outcome.Installed && File.ReadAllBytes(w.Dll).SequenceEqual(newer), "a log that throws does not stop or undo an update (" + (r == null ? "no result" : r.Outcome.ToString()) + ")");
            }

            // Nothing in a run may throw, whatever it is given.
            using (var w = new World())
            {
                Check(!Throws(() => SelfUpdateCore.Run(null, w.Http, w.Log.Add)) && !Throws(() => w.Run("1.0.0")) && !Throws(() => SelfUpdateCore.Run(new SelfUpdateCore.Settings(), null, null)),
                    "a run never throws, even with nothing to work with");
            }
        }

        private static KeyValuePair<string, Action<World>> File2(string what, Action<World> setup)
        {
            return new KeyValuePair<string, Action<World>>(what, setup);
        }
    }
}
