using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    /// <summary>Short and full names for the motherboard map, from what Windows reports.</summary>
    public static class BoardNames
    {
        static readonly string[] DriveMakers = { "Samsung", "Crucial", "Kingston", "Corsair", "Seagate", "Sabrent", "Micron", "Intel", "SK hynix", "SKHynix", "Solidigm", "KIOXIA", "TEAM", "ADATA", "Lexar", "Patriot", "WDC", "WD" };

        /// <summary>Removes trademark signs and extra spaces.</summary>
        public static string Clean(string s) { return Regex.Replace(Regex.Replace(s ?? "", @"\((R|TM|C)\)|[®™]", " ", RegexOptions.IgnoreCase), @"\s+", " ").Trim(); }

        public static string Board(BoardSnapshot s)
        {
            string maker = s.Manufacturer.StartsWith("ASUSTeK", StringComparison.OrdinalIgnoreCase) ? "ASUS" : s.Manufacturer.StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase) ? "MSI" : s.Manufacturer;
            string name = Clean(maker + " " + s.Product);
            return name.Length > 0 ? name : "Unknown motherboard";
        }

        /// <summary>"AMD Ryzen 9 9950X3D 16-Core Processor" = "AMD Ryzen 9 9950X3D".</summary>
        public static string CleanCpu(string cpu)
        {
            return Regex.Replace(Clean(cpu), @"\s+\w+-Core Processor.*$|\s+CPU\b.*$|\s+@.*$|\s+(w/|with) Radeon.*$|\s+Processor$", "", RegexOptions.IgnoreCase).Trim();
        }

        /// <summary>The two lines on the processor: "Ryzen 9" and "9950X3D".</summary>
        public static void SplitCpu(string cpu, out string family, out string model)
        {
            string s = Regex.Replace(CleanCpu(cpu), @"^(\d+th Gen )?(AMD|Intel) (Core (?=i\d))?", "", RegexOptions.IgnoreCase);
            int cut = s.LastIndexOf(' ');
            family = cut > 0 ? s.Substring(0, cut) : "";
            model = cut > 0 ? s.Substring(cut + 1) : s;
        }

        /// <summary>"NVIDIA GeForce RTX 5090" = "RTX 5090".</summary>
        public static string ShortGpu(string name)
        {
            string s = Regex.Replace(Clean(name), @"^(NVIDIA|AMD|Intel|ATI)\s+", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^(GeForce|Radeon)\s+(?=(RTX|GTX|GT|RX|PRO)\b)", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+Graphics$", "", RegexOptions.IgnoreCase);
        }

        /// <summary>A capacity the way drive makers count it: "4 TB", "500 GB", or "".</summary>
        public static string Capacity(BoardDevice d)
        {
            double bytes = d.SizeBytes;
            if (bytes <= 0)
            {
                var m = Regex.Match(d.Name ?? "", @"(?<![A-Za-z0-9])(\d+)\s?(TB|GB)\b", RegexOptions.IgnoreCase);
                return m.Success ? m.Groups[1].Value + " " + m.Groups[2].Value.ToUpperInvariant() : "";
            }
            return bytes >= 0.95e12 ? Math.Round(bytes / 1e12, 1).ToString("0.#", CultureInfo.CurrentCulture) + " TB" : Math.Round(bytes / 1e9).ToString("0", CultureInfo.CurrentCulture) + " GB";
        }

        static string Model(BoardDevice d)
        {
            string s = Clean(Regex.Replace(Clean(d.Name), @"(?<![A-Za-z0-9])\d+\s?(TB|GB)\b|\bSSD\b|\b(SCSI|USB|ATA) Disk Device$|\bNVMe\b", " ", RegexOptions.IgnoreCase));
            return s.Length > 0 ? s : "Drive";
        }

        /// <summary>"Samsung 9100 PRO · 4 TB".</summary>
        public static string FullDrive(BoardDevice d) { string c = Capacity(d); return Model(d) + (c.Length > 0 ? " · " + c : ""); }

        /// <summary>"9100 PRO  4 TB".</summary>
        public static string ShortDrive(BoardDevice d)
        {
            string s = Model(d), c = Capacity(d);
            string maker = DriveMakers.FirstOrDefault(m => s.StartsWith(m + " ", StringComparison.OrdinalIgnoreCase));
            if (maker != null) s = s.Substring(maker.Length + 1);
            return s + (c.Length > 0 ? "  " + c : "");
        }

        /// <summary>The full name of a graphics card or drive.</summary>
        public static string Full(BoardDevice d) { return d.Kind == BoardDeviceKind.Graphics ? Clean(d.Name) : FullDrive(d); }

        /// <summary>Memory sizes are powers of two: 68,719,476,736 = "64 GB".</summary>
        public static string Gib(long bytes)
        {
            double gb = bytes / 1073741824.0;
            return gb >= 1 || bytes == 0 ? gb.ToString("0.#", CultureInfo.CurrentCulture) + " GB" : (bytes / 1048576).ToString(CultureInfo.CurrentCulture) + " MB";
        }
    }
}
