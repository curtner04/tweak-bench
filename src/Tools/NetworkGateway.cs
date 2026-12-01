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
        /// <summary>Pages that answered with a sign-in (access code) request.</summary>
        public List<string> NeedsLogin = new List<string>();
        /// <summary>The gateway's firewall log, counted by reason (AT&amp;T logs.ha), and how many entries it held.</summary>
        public Dictionary<string, int> Firewall = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public int FirewallEntries;
        /// <summary>IP passthrough and cascaded-router status, as the gateway reports it.</summary>
        public Dictionary<string, string> Passthrough = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Make words found in its pages (deco, netgear...), for where-is-the-log hints.</summary>
        public string Brand = "";
        public string Error;
        public bool Answered { get { return Error == null || PagesRead.Count > 0; } }
        public string Name
        {
            get
            {
                string n = (Manufacturer + " " + Model).Trim();
                if (n.Length > 0) return n;
                if (UsefulTitle) return Title;
                if (Brand.Contains("deco")) return "TP-Link Deco";
                if (Brand.Contains("tp-link")) return "TP-Link router";
                return "Router";
            }
        }

        /// <summary>False for placeholder titles ("Opening...", "Loading", "Index") that say nothing about the device.</summary>
        public bool UsefulTitle { get { return Title.Trim().Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(Title.Trim(), @"^(opening|loading|redirect\w*|please wait|index|home|untitled)\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase); } }
    }

    /// <summary>
    /// Reads a router's or provider gateway's status pages without signing in: the model and firmware, how long since it restarted, its
    /// connection (NAT) table, its broadband line and its event log. Understands AT&amp;T gateways (BGW210/320, Pace 5268AC, Arris NVG); for
    /// other makes it names the device and says where its log is. Only HTTP GETs on the local network.
    /// </summary>
    public static class GatewayReader
    {
        public const string Area = "Gateway";
        const int TimeoutMs = 8000;
        static readonly string[] AttPages = { "/cgi-bin/sysinfo.ha", "/cgi-bin/broadbandstatistics.ha", "/cgi-bin/fiberstat.ha", "/cgi-bin/nattable.ha", "/cgi-bin/logs.ha" };
        static readonly string[] Brands = { "deco", "tp-link", "netgear", "orbi", "nighthawk", "asus", "eero", "nest wifi", "google wifi", "xfinity", "technicolor", "verizon", "fios", "unifi", "ubiquiti", "sagemcom", "spectrum", "arris", "surfboard", "motorola", "fritz", "linksys", "velop", "openwrt", "luci" };

        public static GatewayInfo Read(IPAddress address)
        {
            var g = new GatewayInfo { Address = address };
            string home, server, location, err;
            // The home page is not followed when it redirects: AT&T gateways send "/" to a page that can take 20 seconds.
            bool gotHome = Get(address, "/", false, out home, out server, out location, out g.Error);
            if (gotHome)
            {
                g.PagesRead.Add("/");
                g.Server = server ?? "";
                g.Title = Title(home);
                g.Brand = BrandWords(home + " " + g.Server + " " + g.Title);
                // Many routers' home page is a bare shell that refreshes to the real one (TP-Link/Deco: /webpages/index.html).
                string next = MetaRefresh(home);
                string page2, srv2, loc2;
                if (g.Brand.Length == 0 && next != null && Get(address, next, false, out page2, out srv2, out loc2, out err))
                {
                    g.PagesRead.Add(next);
                    if (g.Title.Length == 0) g.Title = Title(page2);
                    g.Brand = BrandWords(page2 + " " + srv2 + " " + next);
                }
            }
            bool att = gotHome && (LooksAtt(home, g.Server, g.Title) || (location ?? "").IndexOf("/cgi-bin/", StringComparison.OrdinalIgnoreCase) >= 0 && location.EndsWith(".ha", StringComparison.OrdinalIgnoreCase));
            if (!att)
            {
                // A home page that timed out or said little: an AT&T gateway still answers its status page quickly.
                string html, srv, loc;
                if (Get(address, "/cgi-bin/sysinfo.ha", false, out html, out srv, out loc, out err) && LooksAtt(html, srv, Title(html))) att = true;
            }
            if (!gotHome && !att) return g;
            if (att)
            {
                g.Reader = "att";
                foreach (string page in AttPages)
                {
                    string html, srv, loc;
                    if (!Get(address, page, false, out html, out srv, out loc, out err)) continue;
                    if (NeedsLogin(html)) { g.NeedsLogin.Add(page); continue; }
                    g.PagesRead.Add(page);
                    ApplyAtt(g, page, html);
                }
                g.Error = null;
            }
            return g;
        }

        static bool Get(IPAddress address, string path, bool follow, out string html, out string server, out string location, out string error)
        {
            html = server = location = error = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://" + address + path);
                req.Timeout = req.ReadWriteTimeout = TimeoutMs;
                req.Proxy = null;
                req.AllowAutoRedirect = follow;
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) TweakBench";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Charset(resp.CharacterSet)))
                {
                    server = resp.Headers["Server"];
                    location = resp.Headers["Location"];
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

        static Encoding Charset(string name)
        {
            try { if (!string.IsNullOrEmpty(name)) return Encoding.GetEncoding(name.Trim('"')); } catch (Exception) { }
            return Encoding.GetEncoding(1252);   // what most router pages use
        }

        /// <summary>A page that asks for the device access code or a password instead of showing its contents.</summary>
        public static bool NeedsLogin(string html)
        {
            return Regex.IsMatch(html ?? "", @"Access Code Required|type=[""']?password|<title>[^<]*(log ?in|sign ?in)[^<]*</title>", RegexOptions.IgnoreCase);
        }

        public static string BrandWords(string text)
        {
            string t = (text ?? "").ToLowerInvariant();
            var words = Brands.Where(b => t.Contains(b)).ToList();
            // TP-Link's web UI (Deco included) never names itself, but loads its own tpEncrypt.js.
            if (t.Contains("tpencrypt") && !words.Contains("tp-link")) words.Add("tp-link");
            return string.Join(" ", words);
        }

        /// <summary>The local path a meta-refresh home page sends the browser to, or null.</summary>
        public static string MetaRefresh(string html)
        {
            var m = Regex.Match(html ?? "", @"<meta[^>]+http-equiv=[""']?refresh[""']?[^>]+content=[""']?\s*\d+\s*;\s*url=([^""'>\s]+)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string url = m.Groups[1].Value;
            if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || url.StartsWith("//")) return null;   // stays on the device
            return url.StartsWith("/") ? url : "/" + url;
        }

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
                // An exact label first: "Broadband Connection" must not pick up "Broadband Connection Source".
                var hit = d.FirstOrDefault(kv => kv.Key.Equals(l, StringComparison.OrdinalIgnoreCase) && kv.Value.Length > 0);
                if (hit.Key == null) hit = d.FirstOrDefault(kv => kv.Key.StartsWith(l, StringComparison.OrdinalIgnoreCase) && kv.Value.Length > 0);
                if (hit.Key != null) return hit.Value;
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
                foreach (string key in new[] { "Broadband Connection Source", "Broadband Connection", "Line State", "Current Speed (Mbps)", "Current Duplex" })
                {
                    string v = Find(pairs, key);
                    if (v.Length > 0 && v.Length < 80) g.Line[key] = v;
                }
                foreach (var kv in pairs)
                    if (Regex.IsMatch(kv.Key, @"error|discard|drop|collision|crc|fec", RegexOptions.IgnoreCase) && kv.Value.Length < 40 && !g.Line.ContainsKey(kv.Key))
                        g.Line[kv.Key] = kv.Value;
            }
            else if (page.Contains("fiberstat"))
            {
                string text = Clean(html);
                var rx = Regex.Match(text, @"Rx Power\s*Currently\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
                double v;
                if (rx.Success && double.TryParse(rx.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                {
                    if (Math.Abs(v) > 60) v /= 10;   // tenths of a dBm
                    g.Line["Fiber receive power"] = v.ToString("0.0", CultureInfo.InvariantCulture) + " dBm";
                }
                foreach (string key in new[] { "Optical WAN Operational Status", "Link State" })
                {
                    string val = Find(pairs, key);
                    if (val.Length > 0 && val.Length < 80) g.Line[key] = val;
                }
            }
            else if (page.Contains("lanstatistics"))
            {
                foreach (string key in new[] { "IP Passthrough Status", "Cascaded Router Status" })
                {
                    string val = Find(pairs, key);
                    if (val.Length > 0 && val.Length < 80) g.Passthrough[key] = val;
                }
            }
            else if (page.Contains("nattable"))
            {
                string text = Clean(html);
                var used = Regex.Match(text, @"sessions in use\s*:?\s*(\d+)", RegexOptions.IgnoreCase);
                var max = Regex.Match(text, @"sessions available\s*:?\s*(\d+)", RegexOptions.IgnoreCase);
                if (used.Success) g.NatUsed = int.Parse(used.Groups[1].Value, CultureInfo.InvariantCulture);
                if (max.Success) g.NatMax = int.Parse(max.Groups[1].Value, CultureInfo.InvariantCulture);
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
            else if (page.Contains("logs.ha") && Regex.IsMatch(html, @"firewall log", RegexOptions.IgnoreCase))
            {
                // AT&T's logs.ha is the firewall log: what the gateway blocked, not its own events.
                var rows = Rows(html);
                var head = rows.FirstOrDefault(r => r.Any(c => c.Equals("Reason", StringComparison.OrdinalIgnoreCase)));
                int reasonCol = head == null ? -1 : head.FindIndex(c => c.Equals("Reason", StringComparison.OrdinalIgnoreCase));
                foreach (var r in rows)
                {
                    if (r == head || reasonCol < 0 || r.Count <= reasonCol) continue;
                    if (!r.Any(c => Regex.IsMatch(c, @"\d{4}-\d{2}-\d{2}"))) continue;
                    g.FirewallEntries++;
                    int n; g.Firewall.TryGetValue(r[reasonCol], out n); g.Firewall[r[reasonCol]] = n + 1;
                }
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
                    c.Set(CheckStatus.Info, "Tweak Bench cannot read this device's log without signing in. " + WhereIsTheLog(g.Name + " " + g.Title + " " + g.Server + " " + g.Brand));
                    if (g.UsefulTitle) c.Details.Add("Its page is titled \"" + g.Title + "\"" + (g.Server.Length > 0 ? " (server " + g.Server + ")" : ""));
                    c.Advice.Add("In the log, look for restarts, \"link down\" or \"WAN down\", and DHCP renewals at the times of the drops in the drop report.");
                    continue;
                }
                var parts = new List<string>();
                var status = CheckStatus.Good;
                if (g.Firmware.Length > 0) c.Details.Add("Firmware " + g.Firmware);
                TimeSpan up;
                if (g.Uptime.Length > 0)
                {
                    c.Details.Add("Up for " + (TryUptime(g.Uptime, out up) ? Uptime(up) : g.Uptime));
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
                foreach (var kv in g.Passthrough) c.Details.Add(kv.Key + ": " + kv.Value);
                string rxText;
                double rxDbm;
                if (g.Line.TryGetValue("Fiber receive power", out rxText) && double.TryParse(rxText.Replace(" dBm", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out rxDbm) && (rxDbm < -27 || rxDbm > -8))
                {
                    parts.Add("the fiber signal is " + (rxDbm < -27 ? "weak" : "too strong") + " (" + rxText + ")");
                    status = CheckStatus.Warning;
                    c.Advice.Add("A fiber receive level outside about -8 to -27 dBm makes the line drop. It is the provider's side (a dirty or bent fiber, a bad connector): ask them to check the line and quote this value.");
                }
                string bb;
                if (g.Line.TryGetValue("Broadband Connection", out bb) && !bb.Equals("Up", StringComparison.OrdinalIgnoreCase)) { parts.Add("its broadband connection is " + bb.ToLowerInvariant()); status = CheckStatus.Problem; }
                if (g.FirewallEntries > 0)
                    c.Details.Add("Firewall log: " + g.FirewallEntries + " recent blocked or dropped packets (" + string.Join(", ", g.Firewall.OrderByDescending(kv => kv.Value).Take(4).Select(kv => kv.Value + " " + kv.Key)) + "). Normal background noise unless one reason is suddenly huge.");
                if (g.NeedsLogin.Count > 0)
                    c.Details.Add("Needs the device access code (on the gateway's label), so not read: " + string.Join(", ", g.NeedsLogin.Select(p => p.Replace("/cgi-bin/", "").Replace(".ha", ""))) + (g.NeedsLogin.Any(p => p.Contains("nattable")) ? ". The connection table (nattable) shows how full it is: open http://" + g.Address + "/cgi-bin/nattable.ha in a browser and sign in." : "."));
                var restarts = g.Events.Where(e => e.Kind == "restart").ToList();
                var line = g.Events.Where(e => e.Kind == "line").ToList();
                if (g.Events.Count > 0)
                {
                    c.Details.Add(g.Events.Count + " log entries read: " + restarts.Count + " restart(s), " + line.Count + " line or WAN event(s), " + g.Events.Count(e => e.Kind == "address") + " address renewal(s)");
                    foreach (var e in g.Events.Where(e => e.Kind == "restart" || e.Kind == "line").Take(8)) c.Details.Add(e.When + ": " + e.Text);
                    if (line.Count >= 3) { parts.Add("its log shows " + line.Count + " line or WAN events"); status = CheckStatus.Warning; c.Advice.Add("Line or WAN events in the gateway's own log mean the provider's connection itself went down, not your home network. Give the provider these times along with the drop report."); }
                    if (restarts.Count >= 2) { parts.Add("it restarted " + restarts.Count + " times"); if (status == CheckStatus.Good) status = CheckStatus.Info; c.Advice.Add("A gateway that restarts by itself may be overheating or failing (its power adapter too). If nobody restarted it, ask the provider to replace it."); }
                }
                else if (g.Reader == "att") c.Details.Add("Its event log (syslog) needs the access code, so restarts and line drops come from its uptime and line status instead.");
                else c.Details.Add("Its event log needs a sign-in, so it was not read.");
                c.Set(status, parts.Count == 0 ? "Read its status pages: nothing unusual." : char.ToUpper(parts[0][0]) + parts[0].Substring(1) + (parts.Count > 1 ? "; " + string.Join("; ", parts.Skip(1)) : "") + ".");
            }
            return list;
        }

        public static string Uptime(TimeSpan up)
        {
            if (up.TotalDays >= 1) return up.Days + (up.Days == 1 ? " day " : " days ") + up.Hours + (up.Hours == 1 ? " hour" : " hours");
            if (up.TotalHours >= 1) return up.Hours + (up.Hours == 1 ? " hour " : " hours ") + up.Minutes + " min";
            return up.Minutes + " min";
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
