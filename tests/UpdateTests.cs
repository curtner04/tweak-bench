using System;
using System.IO;
using System.Security.Cryptography;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>The update check and silent update (SelfUpdate). Nothing here contacts GitHub or runs an installer.</summary>
    public static class UpdateTests
    {
        public static void Run(T t)
        {
            VersionTests(t);
            FolderTests(t);
            SessionTests(t);
            FeedTests(t);
            InstallerFileTests(t);
            ScriptTests(t);
            ResultTests(t);
            SettingTests(t);
        }

        static void VersionTests(T t)
        {
            t.Equal("1.10.0", SelfUpdate.VersionFromUrl("https://github.com/curtner04/tweak-bench-downloads/releases/download/tweak-bench-1.10.0-e94caa1f2c66cbee/TB-Setup.exe"), "version from a versioned installer address");
            t.Equal("2.0.1", SelfUpdate.VersionFromUrl("https://github.com/curtner04/tweak-bench-downloads/releases/download/tweak-bench-2.0.1/TB-Setup.exe"), "tag without the hash");
            t.Equal<string>(null, SelfUpdate.VersionFromUrl(SelfUpdate.LatestInstallerUrl), "the latest/ address names no version");
            t.Equal<string>(null, SelfUpdate.VersionFromUrl("https://github.com/curtner04/tweak-bench-downloads/releases/download/macro-kit-3.0.0-abc/MK-Setup.exe"), "another app's release is not read as Tweak Bench");
            t.Equal<string>(null, SelfUpdate.VersionFromUrl(null), "no address");

            t.Check(SelfUpdate.IsNewer("1.10.0", "1.3.0"), "1.10.0 is newer than 1.3.0 (compared as numbers, not text)");
            t.Check(SelfUpdate.IsNewer("1.11.0", "1.10.0"), "1.11.0 is newer than 1.10.0");
            t.Check(!SelfUpdate.IsNewer("1.10.0", "1.10.0"), "the same version is not newer");
            t.Check(!SelfUpdate.IsNewer("1.9.0", "1.10.0"), "an older version is not newer");
            t.Check(!SelfUpdate.IsNewer("abc", "1.0.0") && !SelfUpdate.IsNewer("2.0.0", null), "unreadable versions are never newer");
        }

        static void FolderTests(T t)
        {
            string folder = @"C:\Users\Sam\AppData\Local\Programs\Tweak Bench";
            t.Check(SelfUpdate.IsInstalledFolder(folder, folder + @"\"), "Inno's InstallLocation ends in a backslash");
            t.Check(SelfUpdate.IsInstalledFolder(folder.ToLowerInvariant(), folder), "case does not matter");
            t.Check(!SelfUpdate.IsInstalledFolder(@"C:\dev\Windows", folder), "a build folder is not the installed copy");
            t.Check(!SelfUpdate.IsInstalledFolder(folder, null) && !SelfUpdate.IsInstalledFolder(folder, "  "), "not installed: no update");
            string machine = @"C:\Program Files\Tweak Bench";
            t.Equal(UpdateScope.CurrentUser, SelfUpdate.ResolveScope(folder, folder, machine), "the current user's copy keeps its own scope");
            t.Equal(UpdateScope.AllUsers, SelfUpdate.ResolveScope(machine, folder, machine), "a second user installation does not mask the machine copy");
            t.Equal(UpdateScope.None, SelfUpdate.ResolveScope(@"C:\Build", folder, machine), "a development build is never a target");
            t.Equal(UpdateScope.Ambiguous, SelfUpdate.ResolveScope(folder, folder, folder + @"\"), "do not guess when both entries point at one path");
            t.Check(SelfUpdate.LocalPath(folder), "normal absolute path");
            foreach (string path in new[] { null, "setup.exe", @"\\server\share\TB.exe", @"C:installer.exe", @"C:\logs\..\file.exe", @"C:\logs\file.exe:other" })
                t.Check(!SelfUpdate.LocalPath(path), "only normal local file paths may enter the handoff");
        }

        static void SessionTests(T t)
        {
            // No live mutex, process, monitor or installer is touched.
            t.Equal<string>(null, SelfUpdate.UpdateBlocker(false, false, false, false, () => false), "an idle session may update");
            t.Check(SelfUpdate.UpdateBlocker(true, false, false, false, () => false).Contains("Network health"), "show where to finish monitoring");
            t.Check(SelfUpdate.UpdateBlocker(false, true, false, false, () => false).Contains("Timeline"), "show where to finish recording");
            t.Check(SelfUpdate.UpdateBlocker(false, false, true, false, () => false).Contains("Other PCs"), "show where to finish sharing");
            t.Check(SelfUpdate.UpdateBlocker(false, false, false, true, () => false).Contains("System & desktop"), "protect the notification helper");
            bool inspected = false;
            string all = SelfUpdate.UpdateBlocker(true, true, true, true, () => { inspected = true; return false; });
            t.Check(!inspected && all.Contains("Network health") && all.Contains("Timeline") && all.Contains("Other PCs") && all.Contains("System & desktop"),
                "show all active controls without touching an active session");
            t.Check(SelfUpdate.UpdateBlocker(false, false, false, false, () => true).Contains("other Windows sessions"), "wait for other copies and sessions");
            t.Check(SelfUpdate.UpdateBlocker(false, false, false, false, () => { throw new IOException(); }).Contains("could not confirm"),
                "defer if the worker check cannot run");
        }

        static string Fixture(byte[] bytes)
        {
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            return Json.Serialize(new
            {
                Schema = 1, App = "TB", Version = "1.11.0", Bytes = bytes.Length, SHA256 = hash,
                DownloadUrl = "https://github.com/curtner04/tweak-bench-downloads/releases/download/tweak-bench-1.11.0-" + hash.Substring(0, 16) + "/TB-Setup.exe"
            });
        }

        static void FeedTests(T t)
        {
            string feed = Fixture(new byte[300 * 1024]);
            var offer = SelfUpdate.ParseFeed(feed);
            t.Equal("1.11.0", offer.Version, "match the TB publisher feed");
            t.Equal(300 * 1024, offer.Bytes, "exact published length");
            string tag = "-" + offer.Sha256.Substring(0, 16) + "/";
            foreach (string bad in new[]
            {
                "", "null", "{", "[]", feed.Replace("\"TB\"", "\"MK\""), feed.Replace("\"Schema\":1", "\"Schema\":2"),
                feed.Replace("\"1.11.0\"", "\"1.12.0\""), feed.Replace("\"Bytes\":307200", "\"Bytes\":2"),
                feed.Replace("\"Bytes\":307200", "\"Bytes\":2147483647"), feed.Replace("https:", "http:"),
                feed.Replace("github.com", "github.com.example.org"), feed.Replace("curtner04", "another-owner"),
                feed.Replace("tweak-bench-downloads", "other-repo"), feed.Replace("TB-Setup.exe", "other.exe"),
                feed.Replace(".exe", ".exe?next=1234"), feed.Replace(offer.Sha256, "aa"),
                feed.Replace(tag, "/"), feed.Replace(tag, "-ffffffffffffffff/"), feed + new string(' ', 16384)
            })
                t.Throws<InvalidDataException>(() => SelfUpdate.ParseFeed(bad), "reject malformed or mismatched update metadata");
            t.Check(SelfUpdate.IsReleaseAsset(new Uri("https://release-assets.githubusercontent.com/a?sig=sample")), "HTTPS release asset accepted");
            foreach (string bad in new[] { "https://unrelated.example.org/", "https://user@objects.githubusercontent.com/",
                "http://objects.githubusercontent.com/", "https://objects.githubusercontent.com.example.org/", "https://objects.githubusercontent.com:8443/a" })
                t.Check(!SelfUpdate.IsReleaseAsset(new Uri(bad)), "refuse other redirect targets");
        }

        static void InstallerFileTests(T t)
        {
            string dir = t.TempFolder();
            var bytes = new byte[300 * 1024];
            bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
            var offer = SelfUpdate.ParseFeed(Fixture(bytes));
            string good = SelfUpdate.StageInstaller(new MemoryStream(bytes), dir, offer);
            t.Check(File.Exists(good) && new FileInfo(good).Length == bytes.Length, "matching fixture stages successfully");
            t.Throws<InvalidDataException>(() => SelfUpdate.StageInstaller(new MemoryStream(new byte[4]), dir, offer), "truncated file rejected");
            t.Throws<InvalidDataException>(() => SelfUpdate.StageInstaller(new MemoryStream(new byte[bytes.Length + 1]), dir, offer), "oversized file rejected");
            bytes[bytes.Length - 1] = 1;
            t.Throws<InvalidDataException>(() => SelfUpdate.StageInstaller(new MemoryStream(bytes), dir, offer), "same size and header, different SHA-256 rejected");
            bytes[0] = (byte)'<';
            var html = SelfUpdate.ParseFeed(Fixture(bytes));
            t.Throws<InvalidDataException>(() => SelfUpdate.StageInstaller(new MemoryStream(bytes), dir, html), "valid checksum but wrong file type rejected");
            t.Check(Directory.GetFiles(dir).Length == 1 && File.Exists(good), "only the successful download remains");
        }

        static void ScriptTests(T t)
        {
            t.Equal("'it''s'", SelfUpdate.Quote("it's"), "single quotes are doubled");
            var offer = SelfUpdate.ParseFeed(Fixture(new byte[300 * 1024]));
            t.Throws<ArgumentException>(() => SelfUpdate.Quote("a\"b"), "command boundary cannot be quoted into a path");
            string script = SelfUpdate.BuildScript(4321, @"C:\Users\O'Neil\AppData\Local\Temp\Tweak Bench update\TB-Setup-1.11.0.exe",
                @"C:\Users\O'Neil\AppData\Local\Programs\Tweak Bench\Tweak Bench.exe", offer, @"C:\logs\update-result.txt", @"C:\logs\update-install.log");
            t.Check(script.Contains("Get-Process -Id 4321") && script.Contains("$deadline"), "waits for Tweak Bench to close first");
            t.Check(script.Contains("/LOG=") && script.Contains(@"C:\logs\update-install.log"), "the installer writes a log");
            t.Check(script.Contains("'C:\\Users\\O''Neil\\AppData\\Local\\Programs\\Tweak Bench\\Tweak Bench.exe'"), "paths with an apostrophe are quoted");
            t.Check(script.Contains("'1.11.0|' + $code"), "the result file records the version and exit code");
            t.Check(script.Contains("/CURRENTUSER") && !script.Contains("/ALLUSERS") && !script.Contains("runas") && script.Contains("UseShellExecute = $false"),
                "a per-user update stays per-user");

            // Only the all-users installer requests elevation. The caller retains the signed-in user's normal rights.
            string machine = SelfUpdate.BuildScript(4321, @"C:\Users\Sam\AppData\Local\Temp\Tweak Bench update\TB-Setup-1.11.0.exe",
                @"C:\Program Files\Tweak Bench\Tweak Bench.exe", offer, @"C:\logs\update-result.txt", @"C:\logs\update-install.log", true);
            t.Check(machine.Contains("/ALLUSERS") && !machine.Contains("/CURRENTUSER") && machine.Contains("$start.FileName = $setup") &&
                machine.Contains("$start.Verb = 'runas'") && machine.Contains("UseShellExecute = $true"), "only the machine installer asks for administrator rights");
            t.Check(!machine.Contains("/LOG=") && !machine.Contains("update-install.log") && machine.Contains("'|all'"),
                "never give the elevated installer a writable log path in another account");
            t.Check(machine.Contains("1223") && machine.Contains("$code = -5"), "report a declined Windows approval");
            foreach (string body in new[] { script, machine })
            {
                int start = body.IndexOf("[Diagnostics.Process]::Start($start)", StringComparison.Ordinal);
                int digest = body.IndexOf("ComputeHash($file)", StringComparison.Ordinal);
                int wait = body.IndexOf("$p.WaitForExit()", StringComparison.Ordinal);
                t.Check(body.Contains("Administrator)) { exit 1 }") && body.Contains("Get-Process -Id 4321"), "the finisher requires standard rights and waits for the old app");
                t.Check(body.Contains("Read', 'Read'") && body.Contains("ReparsePoint") && body.Contains("$file.Length -ne 307200") &&
                    body.Contains(offer.Sha256) && digest > 0 && start > digest && wait > start && body.IndexOf("$file.Dispose()", StringComparison.Ordinal) > wait,
                    "check the file and keep it read-locked until the installer finishes");
                foreach (string name in new[] { "Tweak Bench", "Tweak Bench Notifications" })
                {
                    int worker = body.IndexOf("GetProcessesByName('" + name + "')", StringComparison.Ordinal);
                    t.Check(worker > digest && worker < start, "check for background work again just before setup");
                }
                t.Check(!body.Contains("\""), "the embedded command cannot terminate its quoted argument");
                t.Check(body.Contains("/VERYSILENT") && body.Contains("/SUPPRESSMSGBOXES") && body.Contains("/NORESTART ") &&
                    body.Contains("/NOCLOSEAPPLICATIONS") && !body.Contains("/CLOSEAPPLICATIONS") && !body.Contains("Stop-Process"),
                    "do not request restarts or interrupt other applications");
                t.Check(body.IndexOf("Start-Process -FilePath", StringComparison.Ordinal) > wait && body.Contains("'--no-elevate'") && !body.Contains("explorer.exe"),
                    "reopen directly as the standard user after setup finishes");
            }
            t.Throws<ArgumentException>(() => SelfUpdate.BuildScript(4321, @"\\server\share\setup.exe", @"C:\app\Tweak Bench.exe", offer,
                @"C:\logs\update-result.txt", @"C:\logs\update-install.log", true), "no network installer handoff");
        }

        static void ResultTests(T t)
        {
            bool failed;
            t.Equal("Tweak Bench was updated to 1.11.0.", SelfUpdate.DescribeResult("1.11.0|0", "1.11.0", "log", out failed), "success message");
            t.Check(!failed, "success is not a failure");
            string m = SelfUpdate.DescribeResult("1.11.0|5", "1.10.0", @"C:\logs\update-install.log", out failed);
            t.Check(failed && m.Contains("code 5") && m.Contains(@"C:\logs\update-install.log"), "a failed install names the code and the log");
            m = SelfUpdate.DescribeResult("1.11.0|0", "1.10.0", "log", out failed);
            t.Check(failed && m.Contains("still 1.10.0"), "exit code 0 but still the old version is a failure");
            m = SelfUpdate.DescribeResult("1.11.0|-2", "1.10.0", "log", out failed);
            t.Check(failed && m.Contains("could not be started"), "installer that never started");
            m = SelfUpdate.DescribeResult("1.11.0|-3", "1.10.0", "log", out failed);
            t.Check(failed && m.Contains("verified"), "late integrity failure is reported");
            m = SelfUpdate.DescribeResult("1.11.0|-4|all", "1.10.0", "log", out failed);
            t.Check(failed && m.Contains("other Tweak Bench tasks"), "late worker startup leaves the update deferred");
            m = SelfUpdate.DescribeResult("1.11.0|-5|all", "1.10.0", "log", out failed);
            t.Check(failed && m.Contains("approval was canceled"), "explain a declined machine install");
            m = SelfUpdate.DescribeResult("1.11.0|5|all", "1.10.0", "missing.log", out failed);
            t.Check(failed && !m.Contains("missing.log") && m.Contains("code 5"), "machine failure does not promise a per-user log");
            m = SelfUpdate.DescribeResult("1.11.0|0|all", "1.11.0", "log", out failed);
            t.Check(!failed && m.Contains("updated"), "successful machine install");
            SelfUpdate.DescribeResult("1.11.0|0|unexpected", "1.11.0", "log", out failed);
            t.Check(failed, "reject arbitrary result suffixes");
            SelfUpdate.DescribeResult("bad|0", "1.10.0", "log", out failed);
            t.Check(failed, "a malformed update result cannot claim success");
            t.Equal<string>(null, SelfUpdate.DescribeResult("  ", "1.10.0", "log", out failed), "nothing to report");
        }

        static void SettingTests(T t)
        {
            string dir = t.TempFolder();
            string file = Path.Combine(dir, "settings.json");
            t.Check(AppSettings.Load(file).CheckForUpdates, "update check is on by default");
            File.WriteAllText(file, "{\"Schema\":1,\"Theme\":\"dark\"}");
            t.Check(AppSettings.Load(file).CheckForUpdates, "settings saved before 1.12.0 keep the check on");
            var s = new AppSettings { CheckForUpdates = false };
            s.Save(file);
            t.Check(!AppSettings.Load(file).CheckForUpdates, "turning it off is saved");
        }
    }
}
