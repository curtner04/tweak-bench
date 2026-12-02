using System;
using System.Globalization;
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
        public string Version;
        /// <summary>The installer of exactly this version (where releases/latest/download/TB-Setup.exe redirects).</summary>
        public string InstallerUrl;
    }

    /// <summary>
    /// Updates an installed Tweak Bench from the public installer (github.com/curtner04/tweak-bench-downloads, built by the
    /// 4:00 AM installer queue with Inno Setup). Only an installed copy (the folder in Tweak Bench's uninstall entry) updates
    /// itself: a copy run from a build folder never replaces itself with the installer.
    /// </summary>
    public static class SelfUpdate
    {
        /// <summary>Always the newest installer; GitHub answers with a redirect to the versioned file, which names the version.</summary>
        public const string LatestInstallerUrl = "https://github.com/curtner04/tweak-bench-downloads/releases/latest/download/TB-Setup.exe";
        /// <summary>Inno Setup's uninstall entry for Tweak Bench (AppId in App Maintenance's Build-Installers.ps1).</summary>
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{D6E52E38-BF97-4330-94EE-82B154EEA445}_is1";
        /// <summary>No installer window, no message boxes, never restarts the PC; Restart Manager closes what holds the files.</summary>
        public const string SilentArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS";

        static readonly Regex TagVersion = new Regex(@"/releases/download/tweak-bench-(\d+\.\d+\.\d+)(?:-[0-9a-fA-F]+)?/", RegexOptions.CultureInvariant);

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

        /// <summary>
        /// Asks GitHub which installer is the latest (one small request, no download) and returns it when it is newer than
        /// <paramref name="currentVersion"/>; null when it is not. Throws when GitHub cannot be reached or answers unexpectedly.
        /// </summary>
        public static UpdateOffer FindNewer(string currentVersion, int timeoutMs = 15000)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
            var req = (HttpWebRequest)WebRequest.Create(LatestInstallerUrl);
            req.Method = "HEAD";
            req.AllowAutoRedirect = false;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "TweakBench";
            string location;
            HttpStatusCode code;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse()) { code = resp.StatusCode; location = resp.Headers["Location"]; }
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse)
            {
                using (var resp = (HttpWebResponse)ex.Response) { code = resp.StatusCode; location = resp.Headers["Location"]; }
            }
            if ((int)code < 300 || (int)code > 399 || string.IsNullOrEmpty(location))
                throw new InvalidOperationException("GitHub answered " + (int)code + " without pointing at an installer.");
            if (!location.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) location = new Uri(new Uri(LatestInstallerUrl), location).AbsoluteUri;
            string version = VersionFromUrl(location);
            if (version == null) throw new InvalidOperationException("The latest installer's address does not name a version: " + location);
            return IsNewer(version, currentVersion) ? new UpdateOffer { Version = version, InstallerUrl = location } : null;
        }

        /// <summary>Downloads the installer into <paramref name="folder"/> and returns its path. Throws when the download is not a Windows program.</summary>
        public static string Download(UpdateOffer offer, string folder, int timeoutMs = 120000)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, "TB-Setup-" + offer.Version + ".exe");
            string partial = target + ".part";
            var req = (HttpWebRequest)WebRequest.Create(offer.InstallerUrl);
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "TweakBench";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream input = resp.GetResponseStream())
            using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            string problem = CheckInstaller(partial);
            if (problem != null) { TryDelete(partial); throw new InvalidDataException(problem); }
            TryDelete(target);
            File.Move(partial, target);
            return target;
        }

        /// <summary>Null when the file looks like the installer (a Windows program of a plausible size), otherwise why not.</summary>
        public static string CheckInstaller(string file)
        {
            var info = new FileInfo(file);
            if (!info.Exists) return "The installer was not downloaded.";
            if (info.Length < 256 * 1024) return "The download is too small to be the installer (" + info.Length.ToString("N0", CultureInfo.InvariantCulture) + " bytes).";
            var head = new byte[2];
            using (var s = File.OpenRead(file)) if (s.Read(head, 0, 2) != 2 || head[0] != (byte)'M' || head[1] != (byte)'Z') return "The download is not a Windows program.";
            return null;
        }

        /// <summary>
        /// The PowerShell script that finishes the update once Tweak Bench has closed: it waits for process <paramref name="appPid"/>,
        /// runs the installer silently, writes the installer's exit code to <paramref name="resultFile"/> ("version|code") and opens
        /// <paramref name="appExe"/> again (the new version, or the old one if the install failed).
        /// </summary>
        public static string BuildScript(int appPid, string setupExe, string appExe, string version, string resultFile, string logFile)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Continue'");
            sb.AppendLine("try { Wait-Process -Id " + appPid.ToString(CultureInfo.InvariantCulture) + " -Timeout 120 -ErrorAction SilentlyContinue } catch {}");
            sb.AppendLine("$code = -1");
            sb.AppendLine("try {");
            sb.AppendLine("  $p = Start-Process -FilePath " + Quote(setupExe) + " -ArgumentList " + Quote(SilentArguments + " /LOG=\"" + logFile + "\"") + " -Wait -PassThru");
            sb.AppendLine("  $code = $p.ExitCode");
            sb.AppendLine("} catch { $code = -2 }");
            sb.AppendLine("try { [IO.File]::WriteAllText(" + Quote(resultFile) + ", " + Quote(version + "|") + " + $code) } catch {}");
            sb.AppendLine("try { Remove-Item -LiteralPath " + Quote(setupExe) + " -Force -ErrorAction SilentlyContinue } catch {}");
            sb.AppendLine("try { Start-Process -FilePath " + Quote(appExe) + " } catch {}");
            return sb.ToString();
        }

        /// <summary>A PowerShell single-quoted string literal.</summary>
        public static string Quote(string value) { return "'" + (value ?? "").Replace("'", "''") + "'"; }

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
            if (code == 0 && !IsNewer(version, runningVersion)) return "Tweak Bench was updated to " + runningVersion + ".";
            failed = true;
            string why = code == 0 ? "the installer finished but this is still " + runningVersion
                : code == -2 ? "the installer could not be started"
                : code == -1 ? "the installer's result is unknown"
                : "the installer stopped with code " + code.ToString(CultureInfo.InvariantCulture);
            return "The update to " + version + " did not install (" + why + "). Details: " + logFile;
        }

        static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { } }
    }
}
