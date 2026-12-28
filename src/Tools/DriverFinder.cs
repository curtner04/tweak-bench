using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>A driver Windows Update offers for this PC.</summary>
    public sealed class DriverOffer
    {
        public string UpdateId = "", Title = "", HardwareId = "", Maker = "", Date = "";
    }

    /// <summary>
    /// Asks Windows Update (its own agent on this PC) which drivers it offers, and installs one the person chose. Searching changes nothing and
    /// needs no administrator rights; installing asks Windows for them. Tweak Bench downloads nothing itself.
    /// </summary>
    public static class DriverFinder
    {
        const string SearchScript = @"
$ErrorActionPreference = 'Stop'
$searcher = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
$found = $searcher.Search(""IsInstalled=0 and IsHidden=0 and Type='Driver'"")
$list = @($found.Updates | ForEach-Object {
    [pscustomobject]@{ UpdateId = $_.Identity.UpdateID; Title = $_.Title; HardwareId = $_.DriverHardwareID; Maker = $_.DriverManufacturer; Date = $_.DriverVerDate.ToString('yyyy-MM-dd') }
})
ConvertTo-Json -InputObject $list -Compress";

        /// <summary>Every driver on offer. Throws with a plain message when Windows Update cannot answer.</summary>
        public static List<DriverOffer> Search()
        {
            var r = Cmd.RunPowerShell(SearchScript, 180000);
            if (r == null || r.ExitCode != 0) throw new InvalidOperationException("Windows Update did not answer. It may be turned off, busy or offline.");
            return Parse(r.Output);
        }

        public static List<DriverOffer> Parse(string json)
        {
            return Cmd.JsonObjects(json).Select(o => new DriverOffer
            {
                UpdateId = Cmd.Str(o, "UpdateId"), Title = Cmd.Str(o, "Title"), HardwareId = Cmd.Str(o, "HardwareId"), Maker = Cmd.Str(o, "Maker"), Date = Cmd.Str(o, "Date"),
            }).Where(o => IsId(o.UpdateId) && o.Title.Length > 0).ToList();
        }

        static bool IsId(string s) { Guid g; return Guid.TryParse(s, out g); }

        /// <summary>The offers made for one of these hardware ids (a device lists its own, most specific first).</summary>
        public static List<DriverOffer> For(IEnumerable<DriverOffer> offers, IEnumerable<string> hardwareIds)
        {
            var ids = new HashSet<string>(hardwareIds ?? new string[0], StringComparer.OrdinalIgnoreCase);
            return offers.Where(o => ids.Contains(o.HardwareId)).ToList();
        }

        /// <summary>The script that installs one update; its exit code is 0 = installed, 10 = installed, restart needed, 1 = failed, 2 = no longer offered.</summary>
        public static string InstallScript(string updateId)
        {
            Guid id = Guid.Parse(updateId);    // Only a real id may reach the elevated script.
            return @"
try {
    $session = New-Object -ComObject Microsoft.Update.Session
    $found = $session.CreateUpdateSearcher().Search(""IsInstalled=0 and UpdateID='" + id.ToString("D") + @"'"")
    if ($found.Updates.Count -eq 0) { exit 2 }
    $set = New-Object -ComObject Microsoft.Update.UpdateColl
    foreach ($u in $found.Updates) { if (-not $u.EulaAccepted) { $u.AcceptEula() }; [void]$set.Add($u) }
    $d = $session.CreateUpdateDownloader(); $d.Updates = $set; [void]$d.Download()
    $i = $session.CreateUpdateInstaller(); $i.Updates = $set; $r = $i.Install()
    if ($r.ResultCode -ne 2) { exit 1 }
    if ($r.RebootRequired) { exit 10 }
    exit 0
} catch { exit 1 }";
        }

        /// <summary>Installs one offer with administrator rights (Windows asks) and waits. Returns what happened, in plain words.</summary>
        public static string Install(DriverOffer offer, out bool ok)
        {
            ok = false;
            var psi = new ProcessStartInfo(ProcessRunner.PowerShell, ProcessRunner.PowerShellArgs(InstallScript(offer.UpdateId))) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            try
            {
                using (var p = Process.Start(psi))
                {
                    if (p == null) return "Windows did not start the installation.";
                    if (!p.WaitForExit(20 * 60 * 1000)) return "The installation is still running after 20 minutes. Look in Settings > Windows Update > Update history.";
                    ok = p.ExitCode == 0 || p.ExitCode == 10;
                    return p.ExitCode == 0 ? "The driver was installed." : p.ExitCode == 10 ? "The driver was installed. Restart the PC to finish." : p.ExitCode == 2 ? "Windows Update no longer offers this driver." : "Windows Update could not install the driver.";
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                return ex.NativeErrorCode == 1223 ? "Cancelled: installing a driver needs administrator approval." : ex.Message;
            }
        }
    }

    /// <summary>Opens the PC maker's own app or support page, where the performance mode, BIOS and laptop drivers live.</summary>
    public static class MakerHelp
    {
        static readonly string[][] Pages =
        {
            new[] { "Razer", "https://mysupport.razer.com/" }, new[] { "ASUS", "https://www.asus.com/support/" }, new[] { "Dell", "https://www.dell.com/support/home/" },
            new[] { "Alienware", "https://www.dell.com/support/home/" }, new[] { "HP", "https://support.hp.com/" }, new[] { "Hewlett", "https://support.hp.com/" },
            new[] { "Lenovo", "https://support.lenovo.com/" }, new[] { "MSI", "https://www.msi.com/support" }, new[] { "Micro-Star", "https://www.msi.com/support" },
            new[] { "Acer", "https://www.acer.com/support" }, new[] { "Gigabyte", "https://www.gigabyte.com/Support" }, new[] { "ASRock", "https://www.asrock.com/support/" },
            new[] { "Microsoft", "https://support.microsoft.com/surface" },
        };

        /// <summary>Apps that hold a laptop maker's performance mode, by maker: the name of their Start menu shortcut.</summary>
        static readonly string[][] Apps =
        {
            new[] { "Razer", "Razer Synapse" }, new[] { "ASUS", "Armoury Crate" }, new[] { "Alienware", "Alienware Command Center" }, new[] { "Dell", "MyDell" },
            new[] { "HP", "OMEN Gaming Hub" }, new[] { "Lenovo", "Lenovo Vantage" }, new[] { "MSI", "MSI Center" }, new[] { "Micro-Star", "MSI Center" }, new[] { "Acer", "NitroSense" },
        };

        static string Match(string[][] table, string maker) { var r = table.FirstOrDefault(x => (maker ?? "").StartsWith(x[0], StringComparison.OrdinalIgnoreCase)); return r == null ? null : r[1]; }

        /// <summary>The support page for a maker or board name ("Razer CH580"), or null.</summary>
        public static string Support(string maker) { return Match(Pages, maker); }
        public static string AppName(string maker) { return Match(Apps, maker); }

        /// <summary>The Start menu shortcut whose name starts with <paramref name="name"/>, or null when the app is not installed.</summary>
        public static string Shortcut(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var folder in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
            {
                try
                {
                    string root = Environment.GetFolderPath(folder);
                    string hit = root.Length == 0 ? null : Directory.EnumerateFiles(root, name + "*.lnk", SearchOption.AllDirectories).FirstOrDefault(f => Path.GetFileName(f).IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) < 0);
                    if (hit != null) return hit;
                }
                catch (Exception) { }
            }
            return null;
        }
    }
}
