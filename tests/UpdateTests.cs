using System;
using System.IO;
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
        }

        static void InstallerFileTests(T t)
        {
            string dir = t.TempFolder();
            string small = Path.Combine(dir, "small.exe");
            File.WriteAllBytes(small, new byte[] { (byte)'M', (byte)'Z', 0, 0 });
            t.Check(SelfUpdate.CheckInstaller(small) != null, "a tiny file is refused");
            string html = Path.Combine(dir, "page.exe");
            var bytes = new byte[300 * 1024];
            bytes[0] = (byte)'<'; bytes[1] = (byte)'h';
            File.WriteAllBytes(html, bytes);
            t.Check(SelfUpdate.CheckInstaller(html) != null, "a web page saved as .exe is refused");
            string good = Path.Combine(dir, "good.exe");
            bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
            File.WriteAllBytes(good, bytes);
            t.Equal<string>(null, SelfUpdate.CheckInstaller(good), "a Windows program of a plausible size is accepted");
            t.Check(SelfUpdate.CheckInstaller(Path.Combine(dir, "missing.exe")) != null, "a missing file is refused");
        }

        static void ScriptTests(T t)
        {
            t.Equal("'it''s'", SelfUpdate.Quote("it's"), "single quotes are doubled");
            string script = SelfUpdate.BuildScript(4321, @"C:\Users\O'Neil\AppData\Local\Temp\Tweak Bench update\TB-Setup-1.11.0.exe",
                @"C:\Users\O'Neil\AppData\Local\Programs\Tweak Bench\Tweak Bench.exe", "1.11.0", @"C:\logs\update-result.txt", @"C:\logs\update-install.log");
            t.Check(script.Contains("Wait-Process -Id 4321"), "waits for Tweak Bench to close first");
            t.Check(script.Contains("/VERYSILENT") && script.Contains("/SUPPRESSMSGBOXES") && script.Contains("/NORESTART"), "the installer runs silently and never restarts the PC");
            t.Check(script.Contains("/LOG=\"C:\\logs\\update-install.log\""), "the installer writes a log");
            t.Check(script.Contains("'C:\\Users\\O''Neil\\AppData\\Local\\Programs\\Tweak Bench\\Tweak Bench.exe'"), "paths with an apostrophe are quoted");
            t.Check(script.IndexOf("Start-Process -FilePath 'C:\\Users\\O''Neil\\AppData\\Local\\Programs", StringComparison.Ordinal) > script.IndexOf("-Wait -PassThru", StringComparison.Ordinal), "Tweak Bench opens again after the installer finished");
            t.Check(script.Contains("'1.11.0|' + $code"), "the result file records the version and exit code");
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
