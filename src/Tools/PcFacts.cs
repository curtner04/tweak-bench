using System;
using System.Globalization;
using System.Management;
using Microsoft.Win32;

namespace TweakBench.Tools
{
    /// <summary>
    /// A few facts about this PC that make crash advice concrete: the motherboard and BIOS/UEFI version and date, and whether the
    /// memory runs faster than its standard speed (an XMP/EXPO profile or overclock). Read-only (registry and WMI), no administrator rights.
    /// </summary>
    public sealed class PcFacts
    {
        public string Board = "";
        public string BiosVersion = "";
        public DateTime? BiosDate;
        public int MemoryModules;
        public long MemoryBytes;
        /// <summary>The speed the memory is set to run at (MT/s), or 0.</summary>
        public int MemorySetMts;
        /// <summary>The standard speed the modules report (MT/s), or 0.</summary>
        public int MemoryStandardMts;

        /// <summary>The Windows Update policy AUOptions (2/3 = ask before downloading/installing, 4 = install on a schedule), or 0 when not set.</summary>
        public int UpdateMode;
        /// <summary>True when the policy asks Windows not to restart while someone is signed in (NoAutoRebootWithLoggedOnUsers = 1).</summary>
        public bool AskNotToRestart;
        /// <summary>True on Windows Home, which ignores the Windows Update policies.</summary>
        public bool IsHome;

        /// <summary>True when Windows waits for the user to install updates (AUOptions 2 or 3).</summary>
        public bool AsksBeforeInstalling { get { return UpdateMode == 2 || UpdateMode == 3; } }

        /// <summary>True when the memory is set faster than the modules' standard speed.</summary>
        public bool MemoryAboveStandard { get { return MemorySetMts > 0 && MemoryStandardMts > 0 && MemorySetMts > MemoryStandardMts; } }

        /// <summary>"ASUS ROG CROSSHAIR X870E HERO, BIOS 1715 from 19 Sep 2025 (about 14 months old)", or null.</summary>
        public string BiosLine(DateTime now)
        {
            if (string.IsNullOrWhiteSpace(BiosVersion)) return null;
            string s = (Board.Length > 0 ? Board + ", " : "") + "BIOS " + BiosVersion;
            if (BiosDate.HasValue)
            {
                s += " from " + BiosDate.Value.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
                int months = (now.Year - BiosDate.Value.Year) * 12 + now.Month - BiosDate.Value.Month;
                if (months >= 2) s += " (about " + (months >= 24 ? months / 12 + " years" : months + " months") + " old)";
            }
            return s;
        }

        /// <summary>"2 x 64 GB set to 6,000 MT/s, faster than the modules' standard 5,600 MT/s", or null.</summary>
        public string MemoryLine()
        {
            if (MemoryModules == 0 || MemorySetMts == 0) return null;
            long each = MemoryBytes / MemoryModules;
            string size = MemoryModules + " x " + (each / (1024L * 1024 * 1024)).ToString(CultureInfo.CurrentCulture) + " GB";
            string line = size + " set to " + MemorySetMts.ToString("N0", CultureInfo.CurrentCulture) + " MT/s";
            if (MemoryAboveStandard) line += ", faster than the modules' standard " + MemoryStandardMts.ToString("N0", CultureInfo.CurrentCulture) + " MT/s";
            return line;
        }

        /// <summary>Reads the facts; never throws (missing parts stay empty).</summary>
        public static PcFacts Read()
        {
            var f = new PcFacts();
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (key != null)
                    {
                        string maker = Convert.ToString(key.GetValue("BaseBoardManufacturer") ?? "", CultureInfo.InvariantCulture).Trim();
                        string product = Convert.ToString(key.GetValue("BaseBoardProduct") ?? "", CultureInfo.InvariantCulture).Trim();
                        if (maker.StartsWith("ASUSTeK", StringComparison.OrdinalIgnoreCase)) maker = "ASUS";
                        else if (maker.StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase)) maker = "MSI";
                        else if (maker.StartsWith("Gigabyte", StringComparison.OrdinalIgnoreCase)) maker = "Gigabyte";
                        else if (maker.StartsWith("ASRock", StringComparison.OrdinalIgnoreCase)) maker = "ASRock";
                        f.Board = (maker + " " + product).Trim();
                        f.BiosVersion = Convert.ToString(key.GetValue("BIOSVersion") ?? "", CultureInfo.InvariantCulture).Trim();
                        DateTime d;
                        string date = Convert.ToString(key.GetValue("BIOSReleaseDate") ?? "", CultureInfo.InvariantCulture).Trim();
                        if (DateTime.TryParseExact(date, new[] { "MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) f.BiosDate = d;
                    }
                }
            }
            catch (Exception) { }
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    if (key != null) f.IsHome = WindowsFeatures.IsHome(Convert.ToString(key.GetValue("EditionID") ?? "", CultureInfo.InvariantCulture));
            }
            catch (Exception) { }
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU"))
                {
                    if (key != null)
                    {
                        object mode = key.GetValue("AUOptions"), noReboot = key.GetValue("NoAutoRebootWithLoggedOnUsers"), off = key.GetValue("NoAutoUpdate");
                        if (mode is int && !(off is int && (int)off == 1)) f.UpdateMode = (int)mode;
                        f.AskNotToRestart = noReboot is int && (int)noReboot == 1;
                    }
                }
            }
            catch (Exception) { }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Capacity, Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory"))
                using (var results = searcher.Get())
                {
                    int set = 0, standard = 0;
                    foreach (ManagementObject m in results)
                    {
                        using (m)
                        {
                            f.MemoryModules++;
                            f.MemoryBytes += Convert.ToInt64(m["Capacity"] ?? 0L, CultureInfo.InvariantCulture);
                            int c = Convert.ToInt32(m["ConfiguredClockSpeed"] ?? 0, CultureInfo.InvariantCulture);
                            int s = Convert.ToInt32(m["Speed"] ?? 0, CultureInfo.InvariantCulture);
                            if (c > 0 && (set == 0 || c < set)) set = c;
                            if (s > 0 && (standard == 0 || s < standard)) standard = s;
                        }
                    }
                    f.MemorySetMts = set;
                    f.MemoryStandardMts = standard;
                }
            }
            catch (Exception) { }
            return f;
        }
    }
}
