using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>One NVIDIA card's power numbers from nvidia-smi (watts; NaN when the driver does not report it).</summary>
    public sealed class GpuPowerInfo
    {
        public int Index;
        public string Name = "", Uuid = "";
        public double DrawW = double.NaN, LimitW = double.NaN, DefaultW = double.NaN, MinW = double.NaN, MaxW = double.NaN;

        /// <summary>The driver reports a range, so the limit can be changed.</summary>
        public bool CanLimit { get { return !double.IsNaN(MinW) && !double.IsNaN(MaxW) && MaxW >= MinW && MaxW > 0; } }
        /// <summary>The limit is below the card's default (by more than rounding).</summary>
        public bool IsLimited { get { return !double.IsNaN(LimitW) && !double.IsNaN(DefaultW) && LimitW < DefaultW - 0.5; } }
        /// <summary>Lowest and highest whole watts nvidia-smi accepts.</summary>
        public int LowestW { get { return (int)Math.Ceiling(MinW - 0.001); } }
        public int HighestW { get { return (int)Math.Floor(MaxW + 0.001); } }
        public int DefaultWhole { get { return (int)Math.Round(double.IsNaN(DefaultW) ? MaxW : DefaultW); } }
    }

    /// <summary>What the GPU power page shows.</summary>
    public sealed class GpuPowerState
    {
        public List<GpuPowerInfo> Cards = new List<GpuPowerInfo>();
        /// <summary>Graphics adapters that are not NVIDIA (no power limit control here).</summary>
        public List<string> Others = new List<string>();
        /// <summary>Path of nvidia-smi.exe, or null when it is not installed.</summary>
        public string Smi;
        /// <summary>nvidia-smi failed (message), or null.</summary>
        public string Error;
        /// <summary>Limits the startup task sets again (card UUID = watts). Empty when there is no task.</summary>
        public Dictionary<string, int> Startup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public DateTime Read = DateTime.Now;

        public double TotalDraw { get { return Cards.Where(c => !double.IsNaN(c.DrawW)).Sum(c => c.DrawW); } }
        public double TotalLimit { get { return Cards.Where(c => !double.IsNaN(c.LimitW)).Sum(c => c.LimitW); } }
        public double TotalDefault { get { return Cards.Where(c => !double.IsNaN(c.DefaultW)).Sum(c => c.DefaultW); } }
    }

    /// <summary>Result of setting one card's limit.</summary>
    public sealed class GpuLimitResult
    {
        public GpuPowerInfo Card;
        public int Watts;
        public bool Ok;
        public string Message = "";
    }

    /// <summary>
    /// GPU power limit: reads and sets the most power an NVIDIA card may draw with nvidia-smi (<c>-i &lt;uuid&gt; -pl &lt;watts&gt;</c>,
    /// administrator rights). The driver forgets a limit when Windows restarts or the driver is reinstalled, so the optional startup task
    /// (<see cref="TaskName"/>, run as SYSTEM at start-up and at every sign-in) runs nvidia-smi from the Windows folder once per card.
    /// Every command goes through <see cref="ISystem.Run"/>, so tests use MemorySystem and never touch the real cards.
    /// </summary>
    public static class GpuPower
    {
        public const string Fields = "index,name,uuid,power.draw,power.limit,power.default_limit,power.min_limit,power.max_limit";
        public const string TaskName = @"\Tweak Bench\GPU power limits";

        static double D(string s)
        {
            double v;
            return double.TryParse((s ?? "").Trim().Trim('[', ']'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        /// <summary>Parses <c>--query-gpu=Fields --format=csv,noheader,nounits</c>. "[N/A]" values become NaN.</summary>
        public static List<GpuPowerInfo> Parse(string text)
        {
            var list = new List<GpuPowerInfo>();
            foreach (string line in (text ?? "").Split('\n'))
            {
                var f = line.Split(',');
                if (f.Length < 8) continue;
                int index;
                if (!int.TryParse(f[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out index)) continue;
                string uuid = f[2].Trim();
                if (!uuid.StartsWith("GPU-", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new GpuPowerInfo
                {
                    Index = index, Name = f[1].Trim(), Uuid = uuid,
                    DrawW = D(f[3]), LimitW = D(f[4]), DefaultW = D(f[5]), MinW = D(f[6]), MaxW = D(f[7]),
                });
            }
            return list;
        }

        /// <summary>Rounds <paramref name="watts"/> to whole watts inside the card's allowed range.</summary>
        public static int Clamp(GpuPowerInfo g, double watts)
        {
            int w = (int)Math.Round(watts, MidpointRounding.AwayFromZero);
            return Math.Max(g.LowestW, Math.Min(g.HighestW, w));
        }

        /// <summary>A share of the card's default limit, kept inside its allowed range.</summary>
        public static int PercentOfDefault(GpuPowerInfo g, int percent)
        {
            double def = double.IsNaN(g.DefaultW) ? g.MaxW : g.DefaultW;
            return Clamp(g, def * percent / 100.0);
        }

        static readonly Regex UuidPattern = new Regex(@"^GPU-[0-9A-Fa-f\-]{8,64}$");

        /// <summary>nvidia-smi arguments that set one card's limit. Throws on a malformed UUID (it goes into a command line).</summary>
        public static string LimitArgs(string uuid, int watts)
        {
            if (uuid == null || !UuidPattern.IsMatch(uuid)) throw new ArgumentException("Not an NVIDIA card id: " + uuid);
            if (watts <= 0) throw new ArgumentOutOfRangeException("watts");
            return "-i " + uuid + " -pl " + watts.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Path of nvidia-smi.exe (installed with the NVIDIA driver), or null.</summary>
        public static string FindSmi() { return Diagnostics.NvidiaSmi(); }

        /// <summary>Reads every NVIDIA card and the startup task. <paramref name="others"/> lists other adapters (null: read them from WMI).</summary>
        public static GpuPowerState Read(ISystem sys, string smi, IEnumerable<string> others = null)
        {
            var s = new GpuPowerState { Smi = smi };
            try { s.Others = (others ?? OtherAdapters()).ToList(); } catch (Exception) { }
            if (smi == null) return s;
            ProcessResult r = sys.Run(smi, "--query-gpu=" + Fields + " --format=csv,noheader,nounits", 15000);
            if (r.TimedOut) s.Error = "nvidia-smi did not answer within 15 seconds.";
            else if (!r.Ok) s.Error = Clean(r.Combined, "nvidia-smi failed (exit code " + r.ExitCode + ").");
            else s.Cards = Parse(r.Output);
            try { s.Startup = ReadStartup(sys); } catch (Exception) { }
            return s;
        }

        /// <summary>Non-NVIDIA graphics adapters from WMI (read-only), for an honest "not supported" line.</summary>
        public static List<string> OtherAdapters()
        {
            var list = new List<string>();
            try
            {
                using (var q = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name, AdapterCompatibility FROM Win32_VideoController"))
                    foreach (ManagementBaseObject m in q.Get())
                    {
                        string name = Convert.ToString(m["Name"], CultureInfo.InvariantCulture) ?? "";
                        string vendor = Convert.ToString(m["AdapterCompatibility"], CultureInfo.InvariantCulture) ?? "";
                        if (name.Length == 0 || name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 || vendor.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (name.IndexOf("Basic Display", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Remote Display", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        list.Add(name.Trim());
                    }
            }
            catch (Exception) { }
            return list.Distinct().ToList();
        }

        static string Clean(string text, string fallback)
        {
            string t = string.Join(" ", (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Equals("All done.", StringComparison.OrdinalIgnoreCase)));
            return t.Length == 0 ? fallback : t;
        }

        /// <summary>Plain words for nvidia-smi's usual refusals.</summary>
        public static string Explain(string message)
        {
            string m = message ?? "";
            if (m.IndexOf("Insufficient Permissions", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("administrator", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Windows refused: setting a power limit needs administrator rights.";
            if (m.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0)
                return "This card or driver does not let programs change its power limit.";
            if (m.IndexOf("not a valid", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("range", StringComparison.OrdinalIgnoreCase) >= 0)
                return "The driver refused that number: " + m;
            return m;
        }

        /// <summary>Sets one card's limit (whole watts inside its range) and checks what the driver reports afterwards.</summary>
        public static GpuLimitResult SetLimit(ISystem sys, string smi, GpuPowerInfo card, int watts)
        {
            var res = new GpuLimitResult { Card = card, Watts = watts };
            if (smi == null) { res.Message = "nvidia-smi was not found. It comes with the NVIDIA driver."; return res; }
            if (!card.CanLimit) { res.Message = "The driver does not report a power range for this card, so its limit cannot be changed."; return res; }
            if (watts < card.LowestW || watts > card.HighestW) { res.Message = watts + " W is outside what this card allows (" + card.LowestW + "–" + card.HighestW + " W)."; return res; }
            ProcessResult r = sys.Run(smi, LimitArgs(card.Uuid, watts), 30000);
            if (r.TimedOut) { res.Message = "nvidia-smi did not answer within 30 seconds."; return res; }
            if (!r.Ok) { res.Message = Explain(Clean(r.Combined, "nvidia-smi failed (exit code " + r.ExitCode + ").")); return res; }
            res.Ok = true;
            res.Message = card.Name + ": limit set to " + watts + " W.";
            return res;
        }

        /// <summary>Limits worth keeping at startup: every card set below its default (UUID = whole watts).</summary>
        public static Dictionary<string, int> LimitsToKeep(IEnumerable<GpuPowerInfo> cards)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cards) if (c.CanLimit && c.IsLimited) d[c.Uuid] = Clamp(c, c.LimitW);
            return d;
        }

        // ------------------------------------------------------------------ startup task

        /// <summary>
        /// Task Scheduler XML: runs as SYSTEM (no window, no sign-in needed) one minute after start-up and 30 seconds after any sign-in,
        /// one nvidia-smi action per card. nvidia-smi lives in the Windows folder, which only administrators can change.
        /// </summary>
        public static string TaskXml(string smi, IDictionary<string, int> limits)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n");
            sb.Append("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n");
            sb.Append("  <RegistrationInfo><Author>Tweak Bench</Author><Description>Sets the GPU power limits chosen in Tweak Bench again after Windows starts (the NVIDIA driver forgets them). Remove it in Tweak Bench &gt; GPU power limit.</Description></RegistrationInfo>\r\n");
            sb.Append("  <Triggers>\r\n");
            sb.Append("    <BootTrigger><Enabled>true</Enabled><Delay>PT1M</Delay></BootTrigger>\r\n");
            sb.Append("    <LogonTrigger><Enabled>true</Enabled><Delay>PT30S</Delay></LogonTrigger>\r\n");
            sb.Append("  </Triggers>\r\n");
            sb.Append("  <Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n");
            sb.Append("  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.Append("<AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.Append("<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden>");
            sb.Append("<RunOnlyIfIdle>false</RunOnlyIfIdle><WakeToRun>false</WakeToRun><ExecutionTimeLimit>PT5M</ExecutionTimeLimit><Priority>7</Priority></Settings>\r\n");
            sb.Append("  <Actions Context=\"Author\">\r\n");
            foreach (var kv in limits.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                sb.Append("    <Exec><Command>" + SecurityElement.Escape(smi) + "</Command><Arguments>" + SecurityElement.Escape(LimitArgs(kv.Key, kv.Value)) + "</Arguments></Exec>\r\n");
            sb.Append("  </Actions>\r\n");
            sb.Append("</Task>\r\n");
            return sb.ToString();
        }

        static readonly Regex ArgsPattern = new Regex(@"-i\s+(GPU-[0-9A-Fa-f\-]+)\s+-pl\s+(\d+)", RegexOptions.IgnoreCase);

        /// <summary>The limits in a task's XML (as <c>schtasks /query /xml</c> prints it). Unreadable XML: empty.</summary>
        public static Dictionary<string, int> ParseTaskXml(string xml)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(xml)) return d;
            var doc = new XmlDocument { XmlResolver = null };
            try { doc.LoadXml(xml.Trim().TrimStart((char)0xFEFF)); }
            catch (Exception) { return d; }
            foreach (XmlNode a in doc.GetElementsByTagName("*"))
            {
                if (a.LocalName != "Arguments") continue;
                var m = ArgsPattern.Match(a.InnerText);
                int w;
                if (m.Success && int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out w)) d[m.Groups[1].Value] = w;
            }
            return d;
        }

        static string Schtasks() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"); }

        /// <summary>The limits the startup task sets (empty when there is no task). Read-only.</summary>
        public static Dictionary<string, int> ReadStartup(ISystem sys)
        {
            ProcessResult r = sys.Run(Schtasks(), "/query /tn \"" + TaskName + "\" /xml", 15000);
            return r.Ok ? ParseTaskXml(r.Output) : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Makes the startup task set exactly <paramref name="limits"/> (replacing it), or removes it when there are none.
        /// Needs administrator rights. Returns null when it worked, otherwise a message.
        /// </summary>
        public static string SaveStartup(ISystem sys, string smi, IDictionary<string, int> limits)
        {
            if (limits == null || limits.Count == 0)
            {
                if (ReadStartup(sys).Count == 0 && !TaskExists(sys)) return null;
                ProcessResult d = sys.Run(Schtasks(), "/delete /tn \"" + TaskName + "\" /f", 30000);
                return d.Ok ? null : "The startup task could not be removed: " + Clean(d.Combined, "exit code " + d.ExitCode);
            }
            if (smi == null) return "nvidia-smi was not found, so there is nothing to run at startup.";
            string file = Path.Combine(Path.GetTempPath(), "TweakBench-gpu-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(file, TaskXml(smi, limits), Encoding.Unicode);
                ProcessResult r = sys.Run(Schtasks(), "/create /tn \"" + TaskName + "\" /xml \"" + file + "\" /f", 30000);
                return r.Ok ? null : "The startup task could not be saved: " + Explain(Clean(r.Combined, "exit code " + r.ExitCode));
            }
            finally { try { File.Delete(file); } catch (Exception) { } }
        }

        static bool TaskExists(ISystem sys)
        {
            return sys.Run(Schtasks(), "/query /tn \"" + TaskName + "\"", 15000).Ok;
        }

        // ------------------------------------------------------------------ text

        public static string W(double v) { return double.IsNaN(v) ? "?" : Math.Round(v).ToString("0", CultureInfo.CurrentCulture) + " W"; }

        /// <summary>A copyable summary (also the <c>--gpu-power</c> output).</summary>
        public static string Report(GpuPowerState s)
        {
            var sb = new StringBuilder();
            if (s.Smi == null) sb.AppendLine("nvidia-smi was not found (it comes with the NVIDIA driver).");
            if (s.Error != null) sb.AppendLine("nvidia-smi failed: " + s.Error);
            foreach (var c in s.Cards)
            {
                sb.AppendLine("GPU " + c.Index + ": " + c.Name + " (" + c.Uuid + ")");
                sb.AppendLine("    drawing " + W(c.DrawW) + ", limit " + W(c.LimitW) + ", default " + W(c.DefaultW) + ", allowed " + W(c.MinW) + " to " + W(c.MaxW));
                int keep;
                if (s.Startup.TryGetValue(c.Uuid, out keep)) sb.AppendLine("    set to " + keep + " W again at every start-up");
            }
            if (s.Cards.Count > 1) sb.AppendLine("Together: drawing " + W(s.TotalDraw) + ", limits add up to " + W(s.TotalLimit) + " (defaults " + W(s.TotalDefault) + ")");
            foreach (string o in s.Others) sb.AppendLine(o + ": not an NVIDIA card; no power limit control.");
            return sb.ToString();
        }

        /// <summary>Two cards for the demo and the screenshots (never read from the PC).</summary>
        public static GpuPowerState Demo()
        {
            var s = new GpuPowerState { Smi = @"C:\Windows\System32\nvidia-smi.exe" };
            s.Cards.Add(new GpuPowerInfo { Index = 0, Name = "NVIDIA GeForce RTX 5090", Uuid = "GPU-00000000-1111-2222-3333-444444444444", DrawW = 396.2, LimitW = 450, DefaultW = 600, MinW = 400, MaxW = 600 });
            s.Cards.Add(new GpuPowerInfo { Index = 1, Name = "NVIDIA GeForce RTX 3070", Uuid = "GPU-55555555-6666-7777-8888-999999999999", DrawW = 31.5, LimitW = 220, DefaultW = 220, MinW = 100, MaxW = 240 });
            s.Others.Add("AMD Radeon(TM) Graphics");
            s.Startup["GPU-00000000-1111-2222-3333-444444444444"] = 450;
            return s;
        }
    }
}
