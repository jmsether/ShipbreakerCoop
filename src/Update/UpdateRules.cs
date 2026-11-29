using System;
using System.Collections.Generic;

namespace ShipbreakerCoop
{
    /// <summary>
    /// What the self-updater accepts from GitHub, as pure rules. Engine-free.
    ///
    /// Rail contract
    ///   Release   An answer is used only if it is JSON for a release whose tag is "v" plus a version of digits
    ///             and dots, with a mod zip chosen as the installer chooses it (the first ".zip" that is neither a
    ///             "source" nor a "PluginOnly" archive), whose download address is this repository's release
    ///             page for exactly that tag and file (the repository's name may differ in capitals, as GitHub
    ///             spells it its own way), with a SHA-256 checksum and a size from 1 byte to MaxZipBytes.
    ///             Anything else is refused with a reason; nothing is ever guessed or repaired.
    ///   Versions  Compared number by number; a missing part counts as zero.
    ///   Withdrawn Only an answer that is about the asked release and says "prerelease": true counts.
    /// </summary>
    internal static class UpdateRules
    {
        public const int MaxZipBytes = 64 * 1024 * 1024;
        private const string kPlain = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.+-";

        internal sealed class Release
        {
            public string Tag;        // as GitHub has it, e.g. "v0.5.8"
            public string Version;    // digits and dots, e.g. "0.5.8"
            public bool Prerelease;   // flagged as a prerelease or a draft
            public string ZipUrl;
            public string ZipSha256;  // 64 hexadecimal digits, small letters
            public int ZipSize;
        }

        /// <summary>Negative when a is older than b, zero when equal, positive when newer. Both are digits and dots.</summary>
        public static int CompareVersions(string a, string b)
        {
            string[] x = (a ?? string.Empty).Split('.'), y = (b ?? string.Empty).Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                string p = (i < x.Length ? x[i] : string.Empty).TrimStart('0'), q = (i < y.Length ? y[i] : string.Empty).TrimStart('0');
                int order = p.Length != q.Length ? p.Length.CompareTo(q.Length) : string.CompareOrdinal(p, q);
                if (order != 0)
                {
                    return order;
                }
            }
            return 0;
        }

        public static string LatestUrl(string repo)
        {
            return "https://api.github.com/repos/" + repo + "/releases/latest";
        }

        public static string ReleaseUrl(string repo, string version)
        {
            return "https://api.github.com/repos/" + repo + "/releases/tags/v" + version;
        }

        public static bool IsRepository(string repo)
        {
            if (repo == null)
            {
                return false;
            }
            string[] parts = repo.Split('/');
            return parts.Length == 2 && IsPlain(parts[0]) && IsPlain(parts[1]) && repo.IndexOf('+') < 0;
        }

        private static bool IsPlain(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "." || s == "..")
            {
                return false;
            }
            foreach (char c in s)
            {
                if (kPlain.IndexOf(c) < 0)
                {
                    return false;
                }
            }
            return true;
        }

        public static bool TryReadRelease(string json, string repo, out Release release, out string why)
        {
            release = null;
            if (!IsRepository(repo))
            {
                why = "the repository name is not valid";
                return false;
            }
            if (!MiniJson.TryParse(json, out object parsed))
            {
                why = "the answer is not JSON";
                return false;
            }
            var root = parsed as Dictionary<string, object>;
            if (root == null)
            {
                why = "the answer is not a release";
                return false;
            }
            string tag = Text(root, "tag_name");
            string version = tag != null && tag.StartsWith("v", StringComparison.Ordinal) ? tag.Substring(1) : null;
            if (version == null || version.Length == 0 || PeerVersion.Clean(version) != version)
            {
                why = "the release has no usable version tag";
                return false;
            }
            Dictionary<string, object> zip = null;
            string name = null;
            if (root.TryGetValue("assets", out object assets) && assets is List<object> list)
            {
                foreach (object item in list)
                {
                    var asset = item as Dictionary<string, object>;
                    string candidate = asset == null ? null : Text(asset, "name");
                    if (candidate != null && candidate.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                        && candidate.IndexOf("source", StringComparison.OrdinalIgnoreCase) < 0 && candidate.IndexOf("PluginOnly", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        zip = asset;
                        name = candidate;
                        break;
                    }
                }
            }
            if (zip == null)
            {
                why = "the release has no mod download";
                return false;
            }
            string url = Text(zip, "browser_download_url");
            string page = "https://github.com/" + repo + "/releases/download/";
            if (!IsPlain(name) || url == null || !url.StartsWith(page, StringComparison.OrdinalIgnoreCase) || url.Substring(page.Length) != tag + "/" + name)
            {
                why = "the download address is not this mod's release page";
                return false;
            }
            string digest = Text(zip, "digest");
            if (digest == null || digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsHex(digest, 7))
            {
                why = "GitHub lists no SHA-256 checksum for the download";
                return false;
            }
            if (!zip.TryGetValue("size", out object size) || !(size is double bytes) || bytes < 1 || bytes > MaxZipBytes || bytes != Math.Floor(bytes))
            {
                why = "the download's size is missing or out of range";
                return false;
            }
            release = new Release
            {
                Tag = tag,
                Version = version,
                Prerelease = True(root, "prerelease") || True(root, "draft"),
                ZipUrl = url,
                ZipSha256 = digest.Substring(7).ToLowerInvariant(),
                ZipSize = (int)bytes
            };
            why = null;
            return true;
        }

        /// <summary>
        /// True only when the answer is about the release of this version and says it is a prerelease: that is how
        /// a release is withdrawn. An answer that cannot be read, or is about another release, is not a withdrawal.
        /// </summary>
        public static bool SaysWithdrawn(string json, string version)
        {
            return MiniJson.TryParse(json, out object parsed) && parsed is Dictionary<string, object> root
                && Text(root, "tag_name") == "v" + version && True(root, "prerelease");
        }

        private static string Text(Dictionary<string, object> fields, string name)
        {
            return fields.TryGetValue(name, out object value) ? value as string : null;
        }

        private static bool True(Dictionary<string, object> fields, string name)
        {
            return fields.TryGetValue(name, out object value) && value is bool flag && flag;
        }

        private static bool IsHex(string s, int from)
        {
            for (int i = from; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
