using System;
using System.Diagnostics;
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
    internal enum UpdateScope { None, CurrentUser, AllUsers, Ambiguous }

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
        /// <summary>Never ask Restart Manager to stop applications or let Setup restart the PC.</summary>
        public const string SilentArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS";
        internal const string AppProcess = "Tweak Bench", NotificationProcess = "Tweak Bench Notifications";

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

        // A machine install can coexist with a per-user install in a different folder.
        // Never select an installation or a privilege level solely by which key exists first.
        internal static UpdateScope ResolveScope(string folder, string user, string machine)
        {
            bool forUser = IsInstalledFolder(folder, user);
            bool forMachine = IsInstalledFolder(folder, machine);
            if (forUser && forMachine) return UpdateScope.Ambiguous;
            if (forMachine) return UpdateScope.AllUsers;
            return forUser ? UpdateScope.CurrentUser : UpdateScope.None;
        }

        static string InstallLocation(RegistryKey hive)
        {
            using (RegistryKey key = hive.OpenSubKey(UninstallKey))
                return key == null ? null : key.GetValue("InstallLocation") as string;
        }

        internal static UpdateScope InstalledScope(string folder)
        {
            try { return ResolveScope(folder, InstallLocation(Registry.CurrentUser), InstallLocation(Registry.LocalMachine)); }
            catch (Exception) { return UpdateScope.None; }
        }

        // An older installer can also stop other sessions' helpers by process name. If we
        // cannot rule that out, leave the user's current work alone and let them try later.
        internal static bool OtherProcessRunning()
        {
            int current;
            using (Process self = Process.GetCurrentProcess()) current = self.Id;
            foreach (string name in new[] { AppProcess, NotificationProcess })
            {
                Process[] processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes) if (process.Id != current) return true;
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            return false;
        }

        internal static string UpdateBlocker(bool network, bool recorder, bool sharing, bool notifications, Func<bool> otherRunning)
        {
            var parts = new List<string>();
            if (network) parts.Add("Watch for interruptions in Network health → Does your internet cut out?");
            if (recorder) parts.Add("background recording in What's using my PC → Timeline");
            if (sharing) parts.Add("sharing in Other PCs");
            if (notifications) parts.Add("Move notification pop-ups in System & desktop");
            if (parts.Count > 0)
                return "Update paused. When ready, turn off " + string.Join(", ", parts) +
                    ". Choose Update now again, then turn them back on as needed.";
            try
            {
                if (otherRunning()) return "Update paused. Wait for other Tweak Bench tasks and notification helpers to finish, including in other Windows sessions. Then try again.";
            }
            catch (Exception)
            {
                return "Update paused. Windows could not confirm that background tasks have finished. Reopen Tweak Bench as the signed-in user and try again.";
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
            if (!LocalPath(folder) || new DriveInfo(Path.GetPathRoot(folder)).DriveType != DriveType.Fixed)
                throw new IOException("Updates need a local folder on a fixed drive.");
            for (var dir = Directory.CreateDirectory(folder); dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The update folder uses a link. Choose a local installation folder before updating.");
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

        internal static bool LocalPath(string path)
        {
            return path != null && Regex.IsMatch(path, @"\A[A-Za-z]:\\") &&
                path.IndexOf(':', 2) < 0 && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
                string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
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
        /// Both finishers run with standard rights. For all users, only the verified setup executable prompts for
        /// elevation. Never give an elevated installer a log destination in a user-controlled folder. The standard
        /// process owns the result, cleanup and restart, including when a different account approves installation.
        /// </summary>
        public static string BuildScript(int appPid, string setupExe, string appExe, UpdateOffer offer, string resultFile, string logFile, bool allUsers)
        {
            if (appPid < 1 || !LocalPath(setupExe) || !LocalPath(appExe) || !LocalPath(resultFile) || (!allUsers && !LocalPath(logFile)) ||
                !string.Equals(Path.GetExtension(setupExe), ".exe", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(appExe), AppProcess + ".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use a local Tweak Bench installation and local update files.");
            string pid = appPid.ToString(CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { exit 1 }");
            sb.AppendLine("$code = -3");
            sb.AppendLine("$file = $null");
            sb.AppendLine("$setup = " + Quote(setupExe));
            sb.AppendLine("try {");
            sb.AppendLine("  $deadline = [DateTime]::UtcNow.AddSeconds(120)");
            sb.AppendLine("  while (Get-Process -Id " + pid + " -ErrorAction SilentlyContinue) {");
            sb.AppendLine("    if ([DateTime]::UtcNow -gt $deadline) { exit 1 }");
            sb.AppendLine("    Start-Sleep -Milliseconds 250");
            sb.AppendLine("  }");
            sb.AppendLine("  $path = $setup");
            sb.AppendLine("  while ($path) {");
            sb.AppendLine("    if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked update path' }");
            sb.AppendLine("    $path = [IO.Path]::GetDirectoryName($path)");
            sb.AppendLine("  }");
            sb.AppendLine("  $file = [IO.File]::Open($setup, 'Open', 'Read', 'Read')");
            sb.AppendLine("  if ($file.Length -ne " + offer.Bytes.ToString(CultureInfo.InvariantCulture) + ") { throw 'Wrong installer size' }");
            sb.AppendLine("  $sha = [Security.Cryptography.SHA256]::Create()");
            sb.AppendLine("  try { $hash = [BitConverter]::ToString($sha.ComputeHash($file)).Replace('-', '') } finally { $sha.Dispose() }");
            sb.AppendLine("  if ($hash -ne " + Quote(offer.Sha256) + ") { throw 'Wrong installer digest' }");
            sb.AppendLine("  $code = -4");
            foreach (string name in new[] { AppProcess, NotificationProcess })
                sb.AppendLine("  if ([Diagnostics.Process]::GetProcessesByName(" + Quote(name) + ").Length -gt 0) { throw 'Still active' }");
            sb.AppendLine("  $code = -2");
            sb.AppendLine("  $start = [Diagnostics.ProcessStartInfo]::new()");
            sb.AppendLine("  $start.FileName = $setup");
            sb.AppendLine("  $start.WorkingDirectory = [Environment]::SystemDirectory");
            if (allUsers)
            {
                sb.AppendLine("  $start.Arguments = " + Quote(SilentArguments + " /ALLUSERS"));
                sb.AppendLine("  $start.UseShellExecute = $true");
                sb.AppendLine("  $start.Verb = 'runas'");
            }
            else
            {
                sb.AppendLine("  $start.Arguments = " + Quote(SilentArguments + " /CURRENTUSER /LOG=") + " + [char]34 + " + Quote(logFile) + " + [char]34");
                sb.AppendLine("  $start.UseShellExecute = $false");
            }
            sb.AppendLine("  $p = [Diagnostics.Process]::Start($start)");
            sb.AppendLine("  try { $p.WaitForExit(); $code = $p.ExitCode } finally { $p.Dispose() }");
            sb.AppendLine("} catch {");
            if (allUsers)
                sb.AppendLine("  for ($e = $_.Exception; $e; $e = $e.InnerException) { if ($e -is [ComponentModel.Win32Exception] -and $e.NativeErrorCode -eq 1223) { $code = -5 } }");
            sb.AppendLine("} finally { if ($file) { $file.Dispose() } }");
            sb.AppendLine("try { [IO.File]::WriteAllText(" + Quote(resultFile) + ", " + Quote(offer.Version + "|") + " + $code" + (allUsers ? " + '|all'" : "") + ") } catch {}");
            sb.AppendLine("try { if ($file) { [IO.File]::Delete($setup) } } catch {}");
            sb.AppendLine("try { Start-Process -FilePath " + Quote(appExe) + " -ArgumentList '--no-elevate' } catch {}");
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
            failed = true;
            const string invalid = "The update result could not be read. Check the version in Tweak Bench before retrying.";
            if (resultText.Length > 128) return invalid;
            string[] parts = resultText.Trim().Split('|');
            bool machine = parts.Length == 3 && parts[2] == "all";
            if ((parts.Length != 2 && !machine) || !Version.TryParse(parts[0], out var target) || target.ToString() != parts[0] ||
                !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code)) return invalid;
            if (code == 0 && Version.TryParse(runningVersion, out var current) && current >= target)
            {
                failed = false;
                return "Tweak Bench was updated to " + runningVersion + ".";
            }
            if (code == -5) return "Administrator approval was canceled. Choose Update now when you are ready to update Tweak Bench for all users.";
            if (code == -4) return "Update paused. Wait for other Tweak Bench tasks and notification helpers to finish in all Windows sessions, then choose Update now.";
            if (code == -3) return "The installer could not be verified again. Tweak Bench stayed on " + runningVersion + ". Retry the update.";
            string why = code == 0 ? "the installer finished but this is still " + runningVersion
                : code == -2 ? "the installer could not be started"
                : code == -1 ? "the installer's result is unknown"
                : "the installer stopped with code " + code.ToString(CultureInfo.InvariantCulture);
            return "The update to " + target + " did not install (" + why + "). " +
                (machine ? "Check administrator access and retry when all users have finished." : "Details: " + logFile);
        }

        internal static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { } }
    }
}
