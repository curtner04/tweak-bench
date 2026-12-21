using System;
using System.Globalization;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TweakBench.Tools
{
    /// <summary>A newer Tweak Bench installer published on GitHub.</summary>
    public sealed class UpdateOffer
    {
        public readonly string Version, InstallerUrl, Sha256;
        public readonly int Bytes;

        internal UpdateOffer(string version, string url, string sha256, int bytes)
        {
            Version = version;
            InstallerUrl = url;
            Sha256 = sha256;
            Bytes = bytes;
        }
    }

    /// <summary>
    /// Updates an installed Tweak Bench from the public installer (github.com/curtner04/tweak-bench-downloads, built by the
    /// 4:00 AM installer queue with Inno Setup). Only an installed copy (the folder in Tweak Bench's uninstall entry) updates
    /// itself: a copy run from a build folder never replaces itself with the installer.
    /// </summary>
    public static class SelfUpdate
    {
        public const string FeedUrl = "https://raw.githubusercontent.com/curtner04/tweak-bench-downloads/main/latest.json";
        const int MaxFeedBytes = 16384;
        const int MaxSetupBytes = 128 * 1024 * 1024;
        public const string LatestInstallerUrl = "https://github.com/curtner04/tweak-bench-downloads/releases/latest/download/TB-Setup.exe";
        /// <summary>Inno Setup's uninstall entry for Tweak Bench (AppId in App Maintenance's Build-Installers.ps1).</summary>
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{D6E52E38-BF97-4330-94EE-82B154EEA445}_is1";
        /// <summary>No installer window, no message boxes, never restarts the PC; Restart Manager closes what holds the files.</summary>
        public const string SilentArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS";

        static readonly Regex TagVersion = new Regex(@"\Ahttps://github\.com/curtner04/tweak-bench-downloads/releases/download/tweak-bench-([0-9]+\.[0-9]+\.[0-9]+)(?:-([0-9a-f]{16}))?/TB-Setup\.exe\z", RegexOptions.CultureInvariant);

        /// <summary>The version in a versioned installer URL (".../releases/download/tweak-bench-1.10.0-e94caa1f2c66cbee/TB-Setup.exe"), or null.</summary>
        public static string VersionFromUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            Match m = TagVersion.Match(url);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>True when <paramref name="candidate"/> is a higher version than <paramref name="current"/>. Unreadable versions are never newer.</summary>
        public static bool IsNewer(string candidate, string current)
        {
            Version a, b;
            if (!Version.TryParse(candidate ?? "", out a) || !Version.TryParse(current ?? "", out b)) return false;
            return a > b;
        }

        /// <summary>True when <paramref name="appFolder"/> is the folder the installer put Tweak Bench in.</summary>
        public static bool IsInstalledFolder(string appFolder, string installLocation)
        {
            if (string.IsNullOrWhiteSpace(appFolder) || string.IsNullOrWhiteSpace(installLocation)) return false;
            try
            {
                string a = Path.GetFullPath(appFolder.Trim()).TrimEnd('\\', '/');
                string b = Path.GetFullPath(installLocation.Trim().Trim('"')).TrimEnd('\\', '/');
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// True when Tweak Bench was installed for all users (its uninstall entry is under HKLM and not HKCU). Such an install can only be
        /// updated with administrator rights: Inno Setup keeps the previous install mode and asks for /ALLUSERS.
        /// </summary>
        public static bool InstalledForAllUsers()
        {
            try
            {
                using (RegistryKey user = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    if (user != null && !string.IsNullOrWhiteSpace(user.GetValue("InstallLocation") as string)) return false;
                using (RegistryKey machine = Registry.LocalMachine.OpenSubKey(UninstallKey))
                    return machine != null && !string.IsNullOrWhiteSpace(machine.GetValue("InstallLocation") as string);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Where the installer put Tweak Bench for this user (or for all users), or null when it was never installed.</summary>
        public static string InstallLocation()
        {
            foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using (RegistryKey key = hive.OpenSubKey(UninstallKey))
                    {
                        string value = key == null ? null : key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(value)) return value;
                    }
                }
                catch (Exception) { }
            }
            return null;
        }

        /// <summary>Require the same TB release identity, exact length and SHA-256 as the installer publisher.</summary>
        public static UpdateOffer ParseFeed(string json)
        {
            const string problem = "The Tweak Bench update record is incomplete or inconsistent.";
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxFeedBytes) throw new InvalidDataException(problem);
            var reader = new JavaScriptSerializer { MaxJsonLength = MaxFeedBytes, RecursionLimit = 4 };
            Dictionary<string, object> values;
            try { values = reader.Deserialize<Dictionary<string, object>>(json); }
            catch (Exception ex) { throw new InvalidDataException(problem, ex); }
            if (values == null || !values.TryGetValue("Schema", out var schema) || !object.Equals(schema, 1)
                || !values.TryGetValue("App", out var app) || !object.Equals(app, "TB")
                || !values.TryGetValue("Bytes", out var size) || !(size is int bytes) || bytes < 256 * 1024 || bytes > MaxSetupBytes
                || !values.TryGetValue("Version", out var v) || !(v is string version) || !Version.TryParse(version, out var parsed) || parsed.ToString() != version
                || !values.TryGetValue("SHA256", out var digest) || !(digest is string hash) || !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z")
                || !values.TryGetValue("DownloadUrl", out var address) || !(address is string url))
                throw new InvalidDataException(problem);
            Match release = TagVersion.Match(url);
            if (!release.Success || release.Groups[1].Value != version ||
                !hash.StartsWith(release.Groups[2].Value, StringComparison.OrdinalIgnoreCase) || !release.Groups[2].Success)
                throw new InvalidDataException(problem);
            return new UpdateOffer(version, url, hash, bytes);
        }

        static HttpWebRequest Request(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.AllowAutoRedirect = false;
            req.Timeout = req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "TweakBench";
            return req;
        }

        public static UpdateOffer FindNewer(string currentVersion, int timeoutMs = 15000)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
            using (var response = (HttpWebResponse)Request(FeedUrl, timeoutMs).GetResponse())
            using (var body = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaxFeedBytes)
                    throw new InvalidDataException("The update record is unavailable.");
                CopyBounded(response.GetResponseStream(), body, MaxFeedBytes);
                var offer = ParseFeed(new UTF8Encoding(false, true).GetString(body.ToArray()).TrimStart('\uFEFF'));
                return IsNewer(offer.Version, currentVersion) ? offer : null;
            }
        }

        internal static bool IsReleaseAsset(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
                uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
                (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");
        }

        /// <summary>Only the pinned GitHub release may redirect once, to GitHub's HTTPS release storage.</summary>
        public static string Download(UpdateOffer offer, string folder, int timeoutMs = 120000)
        {
            using (var response = (HttpWebResponse)Request(offer.InstallerUrl, timeoutMs).GetResponse())
            {
                if (response.StatusCode == HttpStatusCode.OK)
                    return StageInstaller(response.GetResponseStream(), folder, offer);
                if ((int)response.StatusCode < 300 || (int)response.StatusCode > 399 ||
                    !Uri.TryCreate(response.Headers["Location"], UriKind.Absolute, out var location) || !IsReleaseAsset(location))
                    throw new InvalidDataException("The installer was redirected outside the release channel.");
                using (var asset = (HttpWebResponse)Request(location.AbsoluteUri, timeoutMs).GetResponse())
                {
                    if (asset.StatusCode != HttpStatusCode.OK) throw new InvalidDataException("The installer download did not finish.");
                    return StageInstaller(asset.GetResponseStream(), folder, offer);
                }
            }
        }

        static void CopyBounded(Stream input, Stream output, int limit)
        {
            byte[] buffer = new byte[32768];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (count > limit) throw new InvalidDataException("The download exceeded its published size limit.");
                output.Write(buffer, 0, count);
                limit -= count;
            }
        }

        internal static string StageInstaller(Stream input, string folder, UpdateOffer offer)
        {
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, "TB-Setup-" + Guid.NewGuid().ToString("N") + ".exe");
            bool created = false;
            try
            {
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    created = true;
                    CopyBounded(input, output, offer.Bytes);
                    output.Position = 0;
                    if (output.Length != offer.Bytes || output.ReadByte() != 'M' || output.ReadByte() != 'Z')
                        throw new InvalidDataException("The installer is incomplete or has the wrong file type.");
                    output.Position = 0;
                    using (var sha = SHA256.Create())
                        if (!string.Equals(BitConverter.ToString(sha.ComputeHash(output)).Replace("-", ""), offer.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("The installer differs from the published file. The update was canceled.");
                }
                return target;
            }
            catch { if (created) TryDelete(target); throw; }
        }

        /// <summary>
        /// The PowerShell script that finishes the update once Tweak Bench has closed: it waits for process <paramref name="appPid"/>,
        /// runs the installer silently, writes the installer's exit code to <paramref name="resultFile"/> ("version|code") and opens
        /// <paramref name="appExe"/> again (the new version, or the old one if the install failed).
        /// </summary>
        public static string BuildScript(int appPid, string setupExe, string appExe, UpdateOffer offer, string resultFile, string logFile)
        {
            return BuildScript(appPid, setupExe, appExe, offer, resultFile, logFile, false);
        }

        /// <summary>
        /// The finisher. A per-user install runs it with standard rights (and it refuses administrator rights, so files never land in
        /// another account's profile). An install for all users runs it elevated: it then passes /ALLUSERS and opens Tweak Bench again
        /// through Explorer, so the app comes back as the signed-in user, not as the administrator who approved the prompt.
        /// </summary>
        public static string BuildScript(int appPid, string setupExe, string appExe, UpdateOffer offer, string resultFile, string logFile, bool allUsers)
        {
            string pid = appPid.ToString(CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("$code = -3");
            sb.AppendLine("$file = $null");
            sb.AppendLine("try {");
            if (!allUsers) sb.AppendLine("  if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { exit 1 }");
            sb.AppendLine("  $deadline = [DateTime]::UtcNow.AddSeconds(120)");
            sb.AppendLine("  while (Get-Process -Id " + pid + " -ErrorAction SilentlyContinue) {");
            sb.AppendLine("    if ([DateTime]::UtcNow -gt $deadline) { exit 1 }");
            sb.AppendLine("    Start-Sleep -Milliseconds 250");
            sb.AppendLine("  }");
            sb.AppendLine("  $file = [IO.File]::Open(" + Quote(setupExe) + ", 'Open', 'Read', 'Read')");
            sb.AppendLine("  $sha = [Security.Cryptography.SHA256]::Create()");
            sb.AppendLine("  try { $hash = [BitConverter]::ToString($sha.ComputeHash($file)).Replace('-', '') } finally { $sha.Dispose() }");
            sb.AppendLine("  if ($file.Length -eq " + offer.Bytes.ToString(CultureInfo.InvariantCulture) + " -and $hash -eq " + Quote(offer.Sha256) + ") {");
            sb.AppendLine("    $code = -2");
            sb.AppendLine("    $opts = " + Quote(SilentArguments + (allUsers ? " /ALLUSERS" : "") + " /LOG=") + " + [char]34 + " + Quote(logFile) + " + [char]34");
            sb.AppendLine("    $p = Start-Process -FilePath " + Quote(setupExe) + " -ArgumentList $opts -Wait -PassThru");
            sb.AppendLine("    $code = $p.ExitCode");
            sb.AppendLine("  }");
            sb.AppendLine("} catch {} finally { if ($file) { $file.Dispose() } }");
            sb.AppendLine("try { [IO.File]::WriteAllText(" + Quote(resultFile) + ", " + Quote(offer.Version + "|") + " + $code) } catch {}");
            sb.AppendLine("try { Remove-Item -LiteralPath " + Quote(setupExe) + " -ErrorAction SilentlyContinue } catch {}");
            if (allUsers) sb.AppendLine("try { Start-Process -FilePath (Join-Path $env:SystemRoot 'explorer.exe') -ArgumentList ([char]34 + " + Quote(appExe) + " + [char]34) } catch {}");
            else sb.AppendLine("try { Start-Process -FilePath " + Quote(appExe) + " } catch {}");
            return sb.ToString();
        }

        /// <summary>A PowerShell single-quoted string literal.</summary>
        public static string Quote(string value)
        {
            if (value == null || value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0) throw new ArgumentException("Invalid update path.");
            // PowerShell also treats curly apostrophes as quote delimiters.
            return "'" + Regex.Replace(value, "['\u2018\u2019\u201a\u201b]", "$&$&") + "'";
        }

        /// <summary>
        /// What to tell the user after an update ran (the result file holds "version|exit code"), or null when there is nothing to say.
        /// <paramref name="failed"/> is true when the update did not install.
        /// </summary>
        public static string DescribeResult(string resultText, string runningVersion, string logFile, out bool failed)
        {
            failed = false;
            if (string.IsNullOrWhiteSpace(resultText)) return null;
            string[] parts = resultText.Trim().Split('|');
            string version = parts[0].Trim();
            int code;
            if (parts.Length < 2 || !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out code)) code = -1;
            if (code == 0 && Version.TryParse(version, out var target) && Version.TryParse(runningVersion, out var current) && current >= target) return "Tweak Bench was updated to " + runningVersion + ".";
            failed = true;
            if (code == -3) return "The installer could not be verified again. Tweak Bench stayed on " + runningVersion + ". Retry the update.";
            string why = code == 0 ? "the installer finished but this is still " + runningVersion
                : code == -2 ? "the installer could not be started"
                : code == -1 ? "the installer's result is unknown"
                : "the installer stopped with code " + code.ToString(CultureInfo.InvariantCulture);
            return "The update to " + version + " did not install (" + why + "). Details: " + logFile;
        }

        internal static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { } }
    }
}
