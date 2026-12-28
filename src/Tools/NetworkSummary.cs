using System;
using System.Collections.Generic;
using System.Linq;

namespace TweakBench.Tools
{
    /// <summary>Only fixed phrases and counts belong here. Never include a raw check, free text or network identity in the short copy.</summary>
    public sealed class NetworkSummary
    {
        public readonly CheckStatus Status;
        public readonly string Headline, Meaning, Next;
        public readonly bool OfferSettings;
        public readonly List<Reading> Readings = new List<Reading>();

        public sealed class Reading
        {
            public string Label, Value;
            public CheckStatus Status;
        }

        NetworkSummary(CheckStatus status, string headline, string meaning, string next, bool offerSettings = false)
        {
            Status = status;
            Headline = headline;
            Meaning = meaning;
            Next = next;
            OfferSettings = offerSettings;
        }

        void Add(string label, string value, CheckStatus status)
        {
            Readings.Add(new Reading { Label = label, Value = value, Status = status });
        }

        public string ForSharing()
        {
            return "Tweak Bench · " + Headline + Environment.NewLine + Meaning + Environment.NewLine + Next
                + string.Concat(Readings.Select(x => Environment.NewLine + x.Label + " | " + x.Value));
        }

        const CheckStatus Good = CheckStatus.Good, Warn = CheckStatus.Warning, Info = CheckStatus.Info, Bad = CheckStatus.Problem;
        const string Retry = "Run the check again while the problem is happening.";
        const string TryPage = "Open a website you usually visit. If it loads, you can keep browsing.";
        const string Move = "If you can, move closer to your Wi-Fi router and check again.";
        const string Cable = "Check that the network cable is firmly plugged in at both ends.";

        public static NetworkSummary Stopped()
        {
            return new NetworkSummary(Info, "Check stopped", "There isn’t enough information for a result.", "Check again when you’re ready.");
        }

        public static NetworkSummary Check(NetMeasurements m, DiagReport report)
        {
            if (report.Cancelled) return Stopped();
            if (m.Path == null)
                return new NetworkSummary(Bad, "We couldn’t find a connection", "This computer doesn’t seem to be on a network.",
                    "Open network settings and choose your Wi-Fi network. If you use a cable, check both ends.", true);

            bool wifi = m.Path.Wireless;
            bool signal = wifi && m.Wifi != null && !m.Wifi.NeedsLocation && m.Wifi.Connected && m.Wifi.Dbm != 0;
            bool weak = signal && m.Wifi.Dbm < -67;
            bool page = m.Web == "ok", portal = m.Web == "portal";
            bool answered = new[] { m.Cloudflare, m.Google }.Any(s => s != null && s.Sent > 0 && !s.AllLost);
            bool router = m.Path.Gateway != null && m.Router != null && m.Router.Sent > 0 && !m.Router.AllLost;
            bool localIssue = router && NetworkCheck.RouterCheck(m, page || answered).Status <= Warn;
            bool slow = answered && NetworkCheck.InternetCheck(m, true).Status <= Warn;
            bool names = m.Dns.Any(d => d.Answered);
            bool lookupIssue = m.Dns.Count > 0 && NetworkCheck.DnsCheck(m, page || answered).Status <= Warn;
            bool past = report.Checks.Any(c => (c.Area == NetworkCheck.History || c.Area == NetMonitorReport.Area) && c.Status <= Warn);
            string localStep = wifi ? Move : m.Path.Ethernet && !m.Path.LooksLikeVpn ? Cable : Retry;
            NetworkSummary result;
            if (portal)
                result = new NetworkSummary(Warn, "This network may need a sign-in",
                    "A different page opened in place of the test page. A network filter can also do this.",
                    "Make sure you recognize the network. On guest Wi-Fi, ask the host how to connect.");
            else if (!page && !answered)
            {
                bool attempted = m.Web == "fail" && new[] { m.Cloudflare, m.Google }.All(s => s != null && s.Sent > 0);
                if (!attempted)
                    result = new NetworkSummary(Info, "We couldn’t finish the check", "There were too few answers to tell if the internet is working.", TryPage);
                else if (weak)
                    result = new NetworkSummary(Bad, "We couldn’t reach the internet", "Your Wi-Fi signal is weak. That can keep websites from opening.", Move);
                else
                    result = new NetworkSummary(Bad, "We couldn’t reach the internet",
                        router ? "This computer reached your router, but the test sites didn’t answer."
                               : "The test sites didn’t answer. Some networks block these checks.",
                        "Try a website on another device using the same network. If both devices have trouble, contact whoever provides your internet.");
            }
            else if (!page)
                result = new NetworkSummary(Warn, "The internet responded, but the page didn’t open",
                    lookupIssue && !names ? "This computer had trouble finding a website by name." : "The test page may be unavailable or blocked on this network.", TryPage);
            else if (weak)
                result = new NetworkSummary(Warn, "You’re online, but your Wi-Fi signal is weak",
                    "The test page opened, but a weak signal can make video calls freeze or websites load slowly.", Move);
            else if (wifi && m.Wifi != null && !m.Wifi.NeedsLocation && !m.Wifi.Connected && string.IsNullOrEmpty(m.Wifi.Error))
                result = new NetworkSummary(Warn, "Wi-Fi may have disconnected", "The page opened, but Windows later reported no Wi-Fi connection.",
                    "Open network settings to see if your Wi-Fi network is still connected.", true);
            else if (localIssue || m.NewErrors > 0)
                result = new NetworkSummary(Warn, "Your connection may cut in and out",
                    "The page opened, but this computer had trouble sending or receiving data on your network.", localStep);
            else if (slow)
                result = new NetworkSummary(Warn, "Your internet may feel slow",
                    "The test page opened. Some replies were slow or missing, which can interrupt calls.",
                    "Pause any large downloads you control and check again.");
            else if (lookupIssue)
                result = new NetworkSummary(Warn, "Some websites may be slow to open",
                    "The page opened, but this computer had trouble looking up a website address.", TryPage);
            else if (!answered)
                result = new NetworkSummary(Info, "The test page opened",
                    "Your network may block timing checks. We couldn’t tell how steady the connection was.", TryPage);
            else if (past)
                result = new NetworkSummary(Good, "Your internet worked during this check",
                    "The test page opened normally. Earlier records show some connection trouble.", Retry);
            else
                result = new NetworkSummary(Good, "Your internet looks good",
                    "The test page opened and replies came back quickly.",
                    "You don’t need to change anything. If the problem comes back, check again then.");

            if (signal) result.Add("Wi-Fi signal", weak ? "Weak" : "Good", weak ? Warn : Good);
            else if (wifi) result.Add("Wi-Fi signal", "Not measured", Info);
            else result.Add("This computer", m.Path.LooksLikeVpn ? "Using a VPN" : m.Path.Ethernet ? "Cable connected" : "Connected", Info);
            result.Add("Internet", slow ? "Unsteady" : page || answered ? "Online" : portal ? "Unsure" : "No answer",
                slow ? Warn : page || answered ? Good : Info);
            result.Add("Test page", page ? "Opened" : portal ? "Unexpected page" : m.Web == "fail" ? "Didn’t open" : "Unchecked",
                page ? Good : portal || m.Web == "fail" ? Warn : Info);
            return result;
        }

        static string Duration(double seconds)
        {
            double rounded = Math.Max(1, Math.Round(seconds));
            if (rounded < 60) return rounded + (rounded == 1 ? " second" : " seconds");
            double minutes = Math.Floor(rounded / 60);
            if (minutes >= 60) return Math.Floor(minutes / 60) + " hr " + minutes % 60 + " min";
            return minutes + " min" + (rounded % 60 == 0 ? "" : " " + rounded % 60 + " sec");
        }

        public static NetworkSummary History(List<NetDrop> events, List<NetMinute> minutes)
        {
            int drops = events.Count(d => d.Kind == NetDrop.KindDrop);
            bool watched = minutes.Any(m => m.Samples > 0);
            bool other = events.Any(d => d.Kind == NetDrop.KindSlow || d.Kind == NetDrop.KindDns) || minutes.Any(m => m.Blips > 0 || m.InternetOk < m.Samples);
            if (drops > 0)
            {
                var lost = events.Where(d => d.Kind == NetDrop.KindDrop).ToList();
                string meaning = "The internet stopped answering for several seconds or longer while the monitor was on.";
                string next = "If this keeps happening, see if another device loses its connection at the same time.";
                int wireless = lost.Count(d => d.Cause == NetDrop.CauseWifiLink || (d.Cause == NetDrop.CausePc && d.Wireless));
                if (wireless * 2 > drops)
                {
                    meaning = "The monitor saw trouble between this computer and your Wi-Fi router.";
                    next = Move;
                }
                else if (lost.Count(d => d.Cause == NetDrop.CausePc && !d.Wireless) * 2 > drops)
                {
                    meaning = "Windows reported that this computer lost its wired connection.";
                    next = Cable;
                }
                else if (lost.Count(d => d.Cause == NetDrop.CauseProvider) * 2 > drops)
                {
                    meaning = "Your router usually responded even when the internet didn’t. The problem may be farther away.";
                    next = "If other devices lose internet at the same time, contact your internet provider.";
                }
                else if (lost.Count(d => d.Cause == NetDrop.CauseRouter) * 2 > drops)
                    meaning = "Your router stopped responding even though this computer’s cable stayed connected.";
                var summary = new NetworkSummary(Warn, drops == 1 ? "1 interruption recorded" : drops + " interruptions recorded", meaning, next);
                bool durations = lost.All(d => d.Seconds > 0 && d.Seconds < 365 * 86400.0);
                summary.Add("Total time lost", durations ? Duration(lost.Sum(d => d.Seconds)) : "Unknown", Info);
                summary.Add("Longest break", durations ? Duration(lost.Max(d => d.Seconds)) : "Unknown", Info);
                summary.Add("Slow periods", events.Count(d => d.Kind == NetDrop.KindSlow).ToString(), Info);
                return summary;
            }
            if (other)
                return new NetworkSummary(Info, "Some checks had trouble",
                    "The monitor recorded missing replies, delays or trouble finding websites.", Retry);
            if (!watched)
                return new NetworkSummary(Info, "No recordings for this period", "We can’t tell if the connection dropped during that time.",
                    "Choose a longer period or turn on monitoring to watch for future problems.");
            return new NetworkSummary(Good, "No interruptions recorded", "This covers only the time the monitor was running.", Retry);
        }

        public static NetworkSummary Load(DiagReport report, bool burst)
        {
            if (report.Cancelled) return Stopped();
            CheckStatus s = report.Checks.Count == 0 ? CheckStatus.Skipped : report.Checks[0].Status;
            if (s == CheckStatus.Skipped)
                return new NetworkSummary(Info, "We couldn’t finish this test", "The test service didn’t respond as expected.", TryPage);
            if (s == Info)
                return new NetworkSummary(Info, "The results were mixed", "Some parts of the test were slow or incomplete.", Retry);
            if (s <= Warn)
                return new NetworkSummary(Warn, "Heavy use can slow things down",
                    burst ? "Your connection struggled when many connections opened at once." : "Your connection took longer to respond during large transfers.",
                    burst ? "Try opening fewer tabs at a time." : "Pause large file transfers during video calls.");
            return new NetworkSummary(Good, "Your connection kept up", "Replies stayed quick during this test.", "No changes needed based on this test.");
        }
    }
}
