using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    /// <summary>One line of a gateway's own event log.</summary>
    public sealed class GatewayEvent
    {
        public string When = "", Text = "";
        /// <summary>restart, line, address, wifi, other.</summary>
        public string Kind = "other";
    }

    /// <summary>What a router or provider gateway says about itself on its status pages (read-only, no sign-in).</summary>
    public sealed class GatewayInfo
    {
        public IPAddress Address;
        public string Title = "", Server = "", Manufacturer = "", Model = "", Firmware = "", Uptime = "";
        /// <summary>The reader that understood it ("att" for AT&amp;T BGW/Pace/Arris/Nokia gateways), or "" for an unknown device.</summary>
        public string Reader = "";
        public int NatUsed = -1, NatMax = -1;
        public List<KeyValuePair<string, int>> NatByHost = new List<KeyValuePair<string, int>>();
        public Dictionary<string, string> Line = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<GatewayEvent> Events = new List<GatewayEvent>();
        public List<string> PagesRead = new List<string>();
        public string Error;
        public bool Answered { get { return Error == null || PagesRead.Count > 0; } }
        public string Name { get { string n = (Manufacturer + " " + Model).Trim(); return n.Length > 0 ? n : Title.Length > 0 ? Title : "Router"; } }
    }

    /// <summary>
    /// Reads a router's or provider gateway's status pages without signing in: the model and firmware, how long since it restarted, its
    /// connection (NAT) table, its broadband line and its event log. Understands AT&amp;T gateways (BGW210/320, Pace 5268AC, Arris NVG); for
    /// other makes it names the device and says where its log is. Only HTTP GETs on the local network.
    /// </summary>
    public static class GatewayReader
    {
        public const string Area = "Gateway";
        const int TimeoutMs = 3000;
        static readonly string[] AttPages = { "/cgi-bin/sysinfo.ha", "/cgi-bin/broadbandstatistics.ha", "/cgi-bin/nattable.ha", "/cgi-bin/logs.ha", "/cgi-bin/eventlog.ha" };

        public static GatewayInfo Read(IPAddress address)
        {
            var g = new GatewayInfo { Address = address };
            string home;
            string server;
            if (!Get(address, "/", out home, out server, out g.Error)) return g;
            g.PagesRead.Add("/");
            g.Server = server ?? "";
            g.Title = Title(home);
            if (LooksAtt(home, g.Server, g.Title))
            {
                g.Reader = "att";
                foreach (string page in AttPages)
                {
                    string html, srv, err;
                    if (!Get(address, page, out html, out srv, out err)) continue;
                    g.PagesRead.Add(page);
                    ApplyAtt(g, page, html);
                }
                g.Error = null;
            }
            return g;
        }

        static bool Get(IPAddress address, string path, out string html, out string server, out string error)
        {
            html = server = error = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://" + address + path);
                req.Timeout = req.ReadWriteTimeout = TimeoutMs;
                req.Proxy = null;
                req.AllowAutoRedirect = true;
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) TweakBench";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    server = resp.Headers["Server"];
                    var buf = new char[512 * 1024];
                    int n = reader.ReadBlock(buf, 0, buf.Length);
                    html = new string(buf, 0, n);
                    return true;
                }
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                error = resp != null ? "it answered " + (int)resp.StatusCode + " " + resp.StatusDescription : ex.Message;
                if (resp != null) resp.Dispose();
                return false;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // ------------------------------------------------------------------ parsing (pure)

        public static string Title(string html)
        {
            var m = Regex.Match(html ?? "", @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return m.Success ? Clean(m.Groups[1].Value) : "";
        }

        public static bool LooksAtt(string html, string server, string title)
        {
            string all = (html ?? "") + " " + (server ?? "") + " " + (title ?? "");
            return Regex.IsMatch(all, @"\bBGW\d{3}|5268AC|NVG\d{3}|AT&amp;T|AT&T|att\.com/|cgi-bin/[a-z]+\.ha", RegexOptions.IgnoreCase);
        }

        /// <summary>Every table in a page as rows of cell texts (tags removed, entities decoded).</summary>
        public static List<List<string>> Rows(string html)
        {
            var rows = new List<List<string>>();
            foreach (Match tr in Regex.Matches(html ?? "", @"<tr[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                var cells = Regex.Matches(tr.Groups[1].Value, @"<t[hd][^>]*>(.*?)</t[hd]>", RegexOptions.IgnoreCase | RegexOptions.Singleline)
                    .Cast<Match>().Select(c => Clean(c.Groups[1].Value)).ToList();
                if (cells.Count > 0 && cells.Any(c => c.Length > 0)) rows.Add(cells);
            }
            return rows;
        }

        /// <summary>Label-value pairs from two-cell rows ("Model Number" | "BGW320-505").</summary>
        public static Dictionary<string, string> Pairs(string html)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Rows(html))
                if (r.Count == 2 && r[0].Length > 0 && r[0].Length < 60 && !d.ContainsKey(r[0])) d[r[0].TrimEnd(':')] = r[1];
            return d;
        }

        static string Clean(string s)
        {
            s = Regex.Replace(s ?? "", @"<br\s*/?>", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<[^>]+>", " ");
            s = WebUtility.HtmlDecode(s);
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        static string Find(Dictionary<string, string> d, params string[] labels)
        {
            foreach (string l in labels)
            {
                var hit = d.FirstOrDefault(kv => kv.Key.Equals(l, StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith(l, StringComparison.OrdinalIgnoreCase));
                if (hit.Key != null && hit.Value.Length > 0) return hit.Value;
            }
            return "";
        }

        public static void ApplyAtt(GatewayInfo g, string page, string html)
        {
            var pairs = Pairs(html);
            if (page.Contains("sysinfo"))
            {
                g.Manufacturer = Find(pairs, "Manufacturer");
                g.Model = Find(pairs, "Model Number", "Model");
                g.Firmware = Find(pairs, "Software Version", "Firmware Version");
                g.Uptime = Find(pairs, "Time Since Last Reboot", "Uptime", "System Uptime");
            }
            else if (page.Contains("broadband"))
            {
                foreach (var kv in pairs)
                    if (Regex.IsMatch(kv.Key, @"status|state|connection|source|error|drop|discard|collision|crc|fec|uptime|speed|rate|sync", RegexOptions.IgnoreCase) && kv.Value.Length < 80)
                        g.Line[kv.Key] = kv.Value;
            }
            else if (page.Contains("nattable"))
            {
                string text = Clean(html);
                var used = Regex.Match(text, @"sessions in use\s*:?\s*(\d+)", RegexOptions.IgnoreCase);
                var max = Regex.Match(text, @"sessions available\s*:?\s*(\d+)", RegexOptions.IgnoreCase);
                if (used.Success) g.NatUsed = int.Parse(used.Groups[1].Value, CultureInfo.InvariantCulture);
                if (max.Success) g.NatMax = int.Parse(max.Groups[1].Value, CultureInfo.InvariantCulture);
                // Session rows: find the column holding a private address and count sessions per address.
                var counts = new Dictionary<string, int>();
                foreach (var r in Rows(html))
                {
                    string ip = r.Select(c => Regex.Match(c, @"\b(?:\d{1,3}\.){3}\d{1,3}\b").Value).FirstOrDefault(v => v.Length > 0);
                    if (ip == null || r.Count < 3) continue;
                    int n; counts.TryGetValue(ip, out n); counts[ip] = n + 1;
                }
                g.NatByHost = counts.OrderByDescending(kv => kv.Value).Take(5).ToList();
                if (g.NatUsed < 0 && counts.Count > 0) g.NatUsed = counts.Values.Sum();
            }
            else if (page.Contains("log"))
            {
                foreach (var r in Rows(html))
                {
                    if (r.Count < 2) continue;
                    int dateCol = r.FindIndex(c => Regex.IsMatch(c, @"\d{1,4}[-/]\d{1,2}[-/]\d{1,4}|\d{1,2}:\d{2}:\d{2}"));
                    if (dateCol < 0) continue;
                    string text = string.Join(" · ", r.Where((c, i) => i != dateCol && c.Length > 0));
                    if (text.Length == 0) continue;
                    g.Events.Add(new GatewayEvent { When = r[dateCol], Text = text.Length > 200 ? text.Substring(0, 200) + "…" : text, Kind = Classify(text) });
                }
            }
        }

        /// <summary>What a gateway log line is about, from its words.</summary>
        public static string Classify(string text)
        {
            string t = text ?? "";
            if (Regex.IsMatch(t, @"reboot|restart|power[- ]?(on|up|cycle)|cold start|warm start|system start|booting", RegexOptions.IgnoreCase)) return "restart";
            if (Regex.IsMatch(t, @"link (down|lost|fail)|carrier|\bLOS\b|\bLOF\b|loss of (signal|frame)|\bPON\b|ONT|sync (lost|down)|broadband (down|disconnect)|WAN (down|disconnect)|training|retrain", RegexOptions.IgnoreCase)) return "line";
            if (Regex.IsMatch(t, @"DHCP|lease|PPP|IPv6 prefix|address (change|renew)", RegexOptions.IgnoreCase)) return "address";
            if (Regex.IsMatch(t, @"wi-?fi|wireless|wlan|SSID|radio|channel", RegexOptions.IgnoreCase)) return "wifi";
            return "other";
        }

        /// <summary>Where to find the log on makes Tweak Bench cannot read, by words in the page title, server or UPnP description.</summary>
        public static string WhereIsTheLog(string name)
        {
            string n = name ?? "";
            var hints = new[]
            {
                Tuple.Create(@"deco|tp-?link", "TP-Link: the Deco app > More > System Log (Deco), or the web page > System Tools > System Log."),
                Tuple.Create(@"netgear|orbi|nighthawk", "Netgear: the web page > Advanced > Administration > Logs."),
                Tuple.Create(@"asus|rt-[a-z]{2}\d", "ASUS: the web page > System Log > General Log."),
                Tuple.Create(@"eero", "eero: logs are only in the eero app (Settings > Troubleshooting); the app's activity history shows outages."),
                Tuple.Create(@"google|nest ?wifi", "Google/Nest Wifi: the Google Home app > Wi-Fi > Settings shows outages; there is no full log."),
                Tuple.Create(@"xfinity|comcast|technicolor|cga\d|xb\d", "Xfinity gateways: http://10.0.0.1 > Troubleshooting > Logs (sign in with the admin password)."),
                Tuple.Create(@"verizon|fios|cr1000", "Verizon Fios routers: the web page > Advanced > Monitoring > System Logging."),
                Tuple.Create(@"ubiquiti|unifi|edgerouter|dream ?machine", "UniFi: the UniFi Network app > System Log / Events."),
                Tuple.Create(@"sagemcom|spectrum|askey", "Spectrum routers: the My Spectrum app; the router's web page may also have Status > Logs."),
                Tuple.Create(@"arris|surfboard|motorola", "ARRIS/Motorola cable modems: http://192.168.100.1 > Event Log (no sign-in on most), which shows line problems directly."),
                Tuple.Create(@"fritz|avm", "FRITZ!Box: the web page > System > Event Log."),
                Tuple.Create(@"linksys|velop", "Linksys: the web page > Troubleshooting > Logs, or the app."),
                Tuple.Create(@"openwrt|luci", "OpenWrt: Status > System Log and Kernel Log."),
            };
            foreach (var h in hints) if (Regex.IsMatch(n, h.Item1, RegexOptions.IgnoreCase)) return h.Item2;
            return "Open the router's web page in a browser and look for Status, Logs, Event Log or System Log; most routers sign in with the password on their label.";
        }

        // ------------------------------------------------------------------ verdicts (pure)

        /// <summary>Turns what the gateways said into checks.</summary>
        public static List<DiagCheck> Judge(List<GatewayInfo> gateways, DateTime now)
        {
            var list = new List<DiagCheck>();
            foreach (var g in gateways.Where(x => x != null))
            {
                var c = new DiagCheck(Area, g.Name + " (" + g.Address + ")");
                list.Add(c);
                if (!g.Answered) { c.Set(CheckStatus.Skipped, "Its web page did not answer (" + g.Error + "), so its status could not be read."); continue; }
                if (g.Reader.Length == 0)
                {
                    c.Set(CheckStatus.Info, "Tweak Bench cannot read this device's log without signing in. " + WhereIsTheLog(g.Name + " " + g.Title + " " + g.Server));
                    if (g.Title.Length > 0) c.Details.Add("Its page is titled \"" + g.Title + "\"" + (g.Server.Length > 0 ? " (server " + g.Server + ")" : ""));
                    c.Advice.Add("In the log, look for restarts, \"link down\" or \"WAN down\", and DHCP renewals at the times of the drops in the drop report.");
                    continue;
                }
                var parts = new List<string>();
                var status = CheckStatus.Good;
                if (g.Firmware.Length > 0) c.Details.Add("Firmware " + g.Firmware);
                TimeSpan up;
                if (g.Uptime.Length > 0)
                {
                    c.Details.Add("Up for " + g.Uptime);
                    if (TryUptime(g.Uptime, out up) && up < TimeSpan.FromDays(1)) { parts.Add("it restarted " + EventAnalyzer.Duration(up) + " ago"); status = CheckStatus.Info; }
                }
                if (g.NatUsed >= 0)
                {
                    string nat = g.NatUsed.ToString("N0", CultureInfo.CurrentCulture) + (g.NatMax > 0 ? " of " + g.NatMax.ToString("N0", CultureInfo.CurrentCulture) : "") + " connection table entries in use";
                    c.Details.Add(nat + (g.NatByHost.Count > 0 ? "; most by " + string.Join(", ", g.NatByHost.Take(3).Select(kv => kv.Key + " (" + kv.Value + ")")) : ""));
                    if (g.NatMax > 0 && g.NatUsed * 100 >= g.NatMax * 80)
                    {
                        parts.Add("its connection table is " + (g.NatUsed * 100 / g.NatMax) + "% full");
                        status = CheckStatus.Warning;
                        c.Advice.Add("When the connection table fills up, new connections fail and existing ones can drop. Close apps that open many connections (hundreds of browser tabs, torrents, game launchers), and check for a device on the network making far more connections than the rest.");
                    }
                }
                foreach (var kv in g.Line) c.Details.Add("Line: " + kv.Key + " = " + kv.Value);
                var restarts = g.Events.Where(e => e.Kind == "restart").ToList();
                var line = g.Events.Where(e => e.Kind == "line").ToList();
                if (g.Events.Count > 0)
                {
                    c.Details.Add(g.Events.Count + " log entries read: " + restarts.Count + " restart(s), " + line.Count + " line or WAN event(s), " + g.Events.Count(e => e.Kind == "address") + " address renewal(s)");
                    foreach (var e in g.Events.Where(e => e.Kind == "restart" || e.Kind == "line").Take(8)) c.Details.Add(e.When + ": " + e.Text);
                    if (line.Count >= 3) { parts.Add("its log shows " + line.Count + " line or WAN events"); status = CheckStatus.Warning; c.Advice.Add("Line or WAN events in the gateway's own log mean the provider's connection itself went down, not your home network. Give the provider these times along with the drop report."); }
                    if (restarts.Count >= 2) { parts.Add("it restarted " + restarts.Count + " times"); if (status == CheckStatus.Good) status = CheckStatus.Info; c.Advice.Add("A gateway that restarts by itself may be overheating or failing (its power adapter too). If nobody restarted it, ask the provider to replace it."); }
                }
                else if (g.PagesRead.Any(p => p.Contains("log"))) c.Details.Add("Its event log page was read but held no entries Tweak Bench understood.");
                else c.Details.Add("Its event log needs a sign-in, so it was not read.");
                c.Set(status, parts.Count == 0 ? "Read its status pages: nothing unusual." : char.ToUpper(parts[0][0]) + parts[0].Substring(1) + (parts.Count > 1 ? "; " + string.Join("; ", parts.Skip(1)) : "") + ".");
            }
            return list;
        }

        /// <summary>Parses "3 days 04:12:56", "03:04:12:56" (d:h:m:s) or "04:12:56".</summary>
        public static bool TryUptime(string text, out TimeSpan up)
        {
            up = TimeSpan.Zero;
            var m = Regex.Match(text ?? "", @"(?:(\d+)\s*days?,?\s*)?(\d+):(\d{2}):(\d{2})(?::(\d{2}))?", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            int a = int.Parse(m.Groups[2].Value), b = int.Parse(m.Groups[3].Value), c = int.Parse(m.Groups[4].Value);
            int days = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0;
            if (m.Groups[5].Success) { days += a; up = new TimeSpan(days, b, c, int.Parse(m.Groups[5].Value)); }
            else up = new TimeSpan(days, a, b, c);
            return true;
        }

        /// <summary>Which devices to read: the router (hop 1) and, when there is one, a provider gateway right behind it (a near private hop 2).</summary>
        public static List<IPAddress> Targets(NetPath path, List<NetHop> hops)
        {
            var list = new List<IPAddress>();
            if (path != null && path.Gateway != null) list.Add(path.Gateway);
            if (hops != null && hops.Count > 1 && hops[1].Address != null && NetProbe.IsPrivate(hops[1].Address) && !list.Contains(hops[1].Address)) list.Add(hops[1].Address);
            return list;
        }
    }
}
