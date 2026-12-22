using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    /// <summary>Short, readable names and speeds for USB devices.</summary>
    public static class UsbNames
    {
        const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        /// <summary>Names that say nothing about what the thing is.</summary>
        static readonly Regex Generic = new Regex(@"^(generic\b.*|unknown\b.*|usb[\d. ]*(hub|device)?|(superspeed )?usb.*\bhub|asm\d+\w*|usb (composite|input|mass storage|attached scsi|serial).*|usb receiver|usb audio( device)?|hid-compliant.*|(mass )?storage device|wireless_device|composite device|billboard device|.*\(standard .*)$", Loose);

        public static string Clean(string name)
        {
            string s = BoardNames.Clean(name);
            return Regex.Replace(s, @"\s+(SCSI Disk Device|USB Device|Aura Device|Device)$", "", Loose).Trim();
        }

        /// <summary>The first name that says something, or "".</summary>
        public static string Pick(IEnumerable<string> names)
        {
            return names.Where(n => !string.IsNullOrWhiteSpace(n) && !Generic.IsMatch(BoardNames.Clean(n))).Select(Clean).FirstOrDefault(n => n.Length > 0) ?? "";
        }

        /// <summary>What to call it: its own name, or for a hub the first thing on it that has one (a display's hub has no name of its own).</summary>
        public static string Full(UsbDevice d)
        {
            if (d.Name.Length > 0) return d.Name;
            string inside = d.Devices.Select(Full).FirstOrDefault(n => n != "USB hub" && n != "USB device");
            return inside ?? (d.IsHub ? "USB hub" : "USB device");
        }

        /// <summary>The same without filler words, for the picture.</summary>
        public static string Short(UsbDevice d)
        {
            string full = Full(d);
            if (full.Length <= 14) return full;
            string s = Regex.Replace(Regex.Replace(full, @"\b(Wireless|Gaming|LIGHTSPEED|RGB|USB)\b", " ", Loose), @"\s+", " ").Trim(' ', '/', '-');
            return s.Length > 2 ? s : full;
        }

        /// <summary>A plain word for it, taken from its name. "device" when the name does not tell.</summary>
        public static string Noun(UsbDevice d)
        {
            string name = Full(d);
            if (d.IsHub) return Regex.IsMatch(name, @"\b(display|monitor)\b", Loose) ? "display" : "hub";
            foreach (string word in new[] { "display", "monitor", "receiver", "webcam", "camera", "headset", "keyboard", "mousepad", "mouse", "microphone", "printer", "controller", "drive", "SSD" })
                if (Regex.IsMatch(name, @"\b" + word + @"\b", Loose)) return word == "monitor" ? "display" : word == "SSD" ? "drive" : word;
            return "device";
        }

        /// <summary>"480 Mbps", "10 Gbps".</summary>
        public static string Speed(double mbps)
        {
            return mbps <= 0 ? "an unknown speed" : mbps >= 1000 ? (mbps / 1000).ToString("0.#", CultureInfo.CurrentCulture) + " Gbps" : mbps.ToString("0.#", CultureInfo.CurrentCulture) + " Mbps";
        }

        public static string List(IEnumerable<string> names)
        {
            var all = names.ToList();
            return all.Count < 2 ? string.Join("", all) : string.Join(", ", all.Take(all.Count - 1)) + " and " + all.Last();
        }
    }
}
