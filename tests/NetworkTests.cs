using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>Tests for Network health: probe parsing, the check's verdicts, drop detection and attribution, event analysis and the log files. Synthetic data only.</summary>
    public static class NetworkTests
    {
        public static void Run(T t)
        {
            Probes(t);
            Verdicts(t);
            PlainLanguage(t);
            Detector(t);
            Events(t);
            LogFiles(t);
            Activity(t);
            MonitorNames(t);
            DoubleNat(t);
            Blips(t);
            BeforeAfter(t);
            FreshStart(t);
            LoadTests(t);
            Alerts(t);
            Gateways(t);
            Fixes(t);
        }

        static void Fixes(T t)
        {
            var a = AdapterSettings.FromValues(new Dictionary<string, string> { { "DriverDesc", "Intel(R) Ethernet Controller I226-V" }, { "DriverDate", "3-14-2023" }, { "DriverVersion", "1.1.4.3" }, { "ProviderName", "Intel" }, { "*EEE", "1" }, { "EnableGreenEthernet", "0" }, { "PnPCapabilities", "24" }, { "*SpeedDuplex", "0" } });
            t.Check(a.PowerSavingOn.Count == 1 && a.PowerSavingOn[0] == "Energy-Efficient Ethernet", "EEE on, Green Ethernet off");
            t.Check(a.WindowsMayTurnOff == false, "PnPCapabilities 24: Windows may not turn it off");
            t.Equal("Auto Negotiation", a.SpeedDuplex, "speed setting 0");
            t.Check(a.DriverDate == new DateTime(2023, 3, 14) && a.DriverIsOld(T0) && !a.InboxDriver, "driver date and age");
            t.Check(AdapterSettings.FromValues(new Dictionary<string, string>()).WindowsMayTurnOff == true, "no PnPCapabilities: Windows may turn it off");

            // The sample: Wi-Fi at -76 dBm on a crowded 2.4 GHz channel, double NAT behind an AT&T gateway, an old driver.
            var r = NetworkCheck.Sample(T0);
            var ids = r.Guides.Select(g => g.Id).ToList();
            foreach (string id in new[] { "double-nat", "weak-wifi", "wifi-band", "wifi-channel", "adapter-power", "driver", "provider" })
                t.Check(ids.Contains(id), "sample suggests " + id + " (" + string.Join(", ", ids) + ")");
            t.Check(!ids.Contains("dns") && !ids.Contains("cable-speed"), "nothing about DNS or cables");
            var nat = r.Guides.First(g => g.Id == "double-nat");
            t.Check(nat.Variant.Contains("AT&T") && nat.Steps.Any(st => st.Contains("DHCPS-fixed")) && nat.Steps.Any(st => st.Contains("WAN MAC")), "AT&T passthrough steps");
            t.Check(r.Guides.First(g => g.Id == "weak-wifi").Steps.Any(st => st.Contains("Add Deco")), "Deco mesh step");
            t.Check(r.Guides.First(g => g.Id == "wifi-band").Steps.Any(st => st.Contains("picks the band itself")), "Deco band steering");
            t.Equal(CheckStatus.Problem, r.Guides[0].Impact, "most important first (" + r.Guides[0].Id + ")");
            t.Check(r.Text("x").Contains("== Suggested fixes ==") && r.Text("x").Contains("1. "), "fixes in the copied report");

            // A wired PC at 100 Mbps whose link keeps dropping, with EEE on.
            var m = new NetMeasurements
            {
                Path = new NetPath { Name = "Ethernet 2", Description = "Intel(R) Ethernet Controller I226-V", Up = true, Ethernet = true, SpeedBps = 100000000, Gateway = IPAddress.Parse("192.168.68.1"), Dns = { IPAddress.Parse("192.168.68.1") } },
                Dns = { new DnsResult { Server = "192.168.68.1", Answered = true, Ms = 12 } },
            };
            var checks = new List<DiagCheck>
            {
                new DiagCheck(NetworkCheck.Connection, "Ethernet: Ethernet 2").Set(CheckStatus.Warning, "The cable connection runs at only 100 Mbps."),
                new DiagCheck(NetworkCheck.History, "Cable link lost").Set(CheckStatus.Warning, "The network adapter reported its cable link going down 26 times in the last 7 days."),
            };
            var eee = AdapterSettings.FromValues(new Dictionary<string, string> { { "DriverDesc", "Intel(R) Ethernet Controller I226-V" }, { "*EEE", "1" }, { "*SpeedDuplex", "4" }, { "DriverDate", "1-10-2026" } }, k => k == "*SpeedDuplex|4" ? "100 Mbps Full Duplex" : null);
            var wired = NetFixes.Suggest(checks, m, eee, T0);
            ids = wired.Select(g => g.Id).ToList();
            t.Check(ids.Contains("cable-speed") && ids.Contains("adapter-power") && !ids.Contains("driver") && !ids.Contains("weak-wifi"), "wired: cable and power saving, recent driver (" + string.Join(", ", ids) + ")");
            t.Check(wired.First(g => g.Id == "cable-speed").Steps.Any(st => st.Contains("100 Mbps Full Duplex") && st.Contains("Auto Negotiation")), "fixed speed setting named");
            var power = wired.First(g => g.Id == "adapter-power");
            t.Check(power.Why.Contains("I226-V") && power.Steps.Any(st => st.Contains("Energy-Efficient Ethernet")) && power.Steps.Any(st => st.Contains("Allow the computer to turn off")), "EEE and power management steps");

            // Healthy: nothing to suggest.
            var ok = new List<DiagCheck> { new DiagCheck(NetworkCheck.Connection, "Ethernet: Ethernet 2").Set(CheckStatus.Good, "Connected at 1 Gbps.") };
            m.Path.SpeedBps = 1000000000;
            t.Equal(0, NetFixes.Suggest(ok, m, eee, T0).Count, "healthy: no fixes");

            // Slow DNS.
            ok.Add(new DiagCheck(NetworkCheck.DnsArea, "Name lookups (DNS)").Set(CheckStatus.Warning, "Name lookups are slow (240 ms)."));
            var dns = NetFixes.Suggest(ok, m, eee, T0);
            t.Check(dns.Count == 1 && dns[0].Links.Any(l => l.Value == "page:network"), "slow DNS: open the DNS chooser");

            // Makes.
            t.Equal(NetFixes.Make.Deco, NetFixes.MakeOf(new GatewayInfo { Brand = "tp-link", Title = "Deco" }), "Deco");
            t.Equal(NetFixes.Make.TpLink, NetFixes.MakeOf(new GatewayInfo { Brand = "tp-link" }), "TP-Link");
            t.Equal(NetFixes.Make.Att, NetFixes.MakeOf(new GatewayInfo { Reader = "att" }), "AT&T");
            t.Equal(NetFixes.Make.Unknown, NetFixes.MakeOf(new GatewayInfo { Title = "Router" }), "unknown");

            // Bufferbloat: grade C or worse gets the SQM guide with 90% limits.
            var bloat = BloatTest.Report(BloatTest.Sample(), T0, TimeSpan.FromSeconds(27));
            t.Check(bloat.Guides.Count == 1 && bloat.Guides[0].Id == "sqm" && bloat.Guides[0].Steps.Any(st => st.Contains("394 Mbps")), "SQM guide with limits");
        }

        static void Gateways(T t)
        {
            t.Equal("Home", GatewayReader.Title("<html><head><TITLE>\n Home </TITLE></head>"), "page title");
            t.Check(GatewayReader.LooksAtt("<a href=\"/cgi-bin/home.ha\">", "", "Home"), "AT&T pages end in .ha");
            t.Check(!GatewayReader.LooksAtt("<html>Deco</html>", "lighttpd", "Deco"), "a Deco is not AT&T");
            var g = new GatewayInfo { Address = IPAddress.Parse("192.168.1.254"), Reader = "att" };
            GatewayReader.ApplyAtt(g, "/cgi-bin/sysinfo.ha", "<table><tr><th>Manufacturer</th><td>HUMAX</td></tr><tr><th>Model Number</th><td>BGW320-505</td></tr><tr><th>Software Version</th><td>6.30.5</td></tr><tr><th>Time Since Last Reboot</th><td>12:04:31:07</td></tr></table>");
            t.Equal("BGW320-505", g.Model, "model");
            t.Equal("HUMAX BGW320-505", g.Name, "name");
            GatewayReader.ApplyAtt(g, "/cgi-bin/nattable.ha", "<p>Total sessions in use: 812</p><p>Total sessions available: 8192</p><table><tr><th>Protocol</th><th>Address</th><th>Port</th></tr>"
                + "<tr><td>tcp</td><td>45.30.1.2</td><td>51000</td></tr><tr><td>tcp</td><td>45.30.1.2</td><td>51001</td></tr><tr><td>udp</td><td>192.168.1.70</td><td>5353</td></tr></table>");
            t.Check(g.NatUsed == 812 && g.NatMax == 8192, "sessions in use and available");
            t.Check(g.NatByHost[0].Key == "45.30.1.2" && g.NatByHost[0].Value == 2, "sessions by address");
            GatewayReader.ApplyAtt(g, "/cgi-bin/logs.ha", "<table><tr><th>Time</th><th>Event</th></tr><tr><td>2026-12-01 12:31:57</td><td>WAN link down</td></tr><tr><td>2026-12-01 12:32:40</td><td>System reboot</td></tr><tr><td>2026-12-01 12:40:00</td><td>DHCP lease renewed</td></tr></table>");
            t.Equal(3, g.Events.Count, "log rows read");
            t.Check(g.Events[0].Kind == "line" && g.Events[1].Kind == "restart" && g.Events[2].Kind == "address", "log lines classified");
            t.Check(GatewayReader.NeedsLogin("<h1>Access Code Required</h1>"), "access code page");
            t.Check(GatewayReader.NeedsLogin("<form><input type=\"password\" name=\"pw\"></form>"), "password field");
            t.Check(!GatewayReader.NeedsLogin("<table><tr><th>Model</th><td>X</td></tr></table>"), "a status page needs no login");
            t.Equal("deco tp-link", GatewayReader.BrandWords("Deco by TP-Link"), "brand words");
            t.Equal("/webpages/index.html", GatewayReader.MetaRefresh("<meta http-equiv=\"refresh\" content=\"0; URL=/webpages/index.html\" />"), "meta refresh path");
            t.Check(GatewayReader.MetaRefresh("<meta http-equiv=\"refresh\" content=\"0; URL=http://example.com/\">") == null, "refresh off the device is ignored");
            t.Equal("tp-link", GatewayReader.BrandWords("<title>Opening...</title><script src=\"js/libs/tpEncrypt.js\"></script>"), "TP-Link web UI fingerprint");
            t.Check(GatewayReader.WhereIsTheLog("Router tp-link").Contains("Deco app"), "TP-Link log hint");
            var tp = new GatewayInfo { Address = IPAddress.Parse("192.168.68.1"), Title = "Opening...", Brand = "tp-link", PagesRead = { "/" } };
            t.Equal("TP-Link router", tp.Name, "placeholder title falls back to the brand");
            var tc = GatewayReader.Judge(new List<GatewayInfo> { tp }, T0)[0];
            t.Check(tc.Summary.Contains("Deco app") && !tc.Details.Any(d => d.Contains("Opening")), "TP-Link hint, no placeholder title line");
            var fw = new GatewayInfo { Address = IPAddress.Parse("192.168.1.254") };
            GatewayReader.ApplyAtt(fw, "/cgi-bin/logs.ha", "<h2>Firewall Log</h2><table><tr><th>Time</th><th>Source</th><th>Reason</th></tr>"
                + "<tr><td>2026-12-01 13:01:02</td><td>198.51.100.7</td><td>Unsolicited</td></tr><tr><td>2026-12-01 13:01:09</td><td>198.51.100.8</td><td>Unsolicited</td></tr><tr><td>2026-12-01 13:02:00</td><td>203.0.113.9</td><td>Invalid TCP flags</td></tr></table>");
            t.Equal(3, fw.FirewallEntries, "firewall rows counted");
            t.Check(fw.Firewall["Unsolicited"] == 2 && fw.Firewall["Invalid TCP flags"] == 1 && fw.Events.Count == 0, "counted by reason, not read as events");
            GatewayReader.ApplyAtt(fw, "/cgi-bin/fiberstat.ha", "<h2>Rx Power&nbsp;&nbsp;Currently -157</h2><table><tr><th>Optical WAN Operational Status</th><td>Up</td></tr></table>");
            t.Equal("-15.7 dBm", fw.Line["Fiber receive power"], "fiber Rx power in tenths of a dBm");
            t.Equal("Up", fw.Line["Optical WAN Operational Status"], "optical status");
            GatewayReader.ApplyAtt(fw, "/cgi-bin/lanstatistics.ha", "<table><tr><th>IP Passthrough Status</th><td>Enabled</td></tr><tr><th>Cascaded Router Status</th><td>Disabled</td></tr></table>");
            t.Equal("Enabled", fw.Passthrough["IP Passthrough Status"], "passthrough status");
            GatewayReader.ApplyAtt(fw, "/cgi-bin/broadbandstatistics.ha", "<table><tr><th>Broadband Connection Source</th><td>FIBER</td></tr><tr><th>Broadband Connection</th><td>Up</td></tr><tr><th>Line State</th><td>Up</td></tr></table>");
            t.Equal("Up", fw.Line["Broadband Connection"], "exact label beats a longer one that starts the same");
            t.Equal("19 days 13 hours", GatewayReader.Uptime(new TimeSpan(19, 13, 44, 28)), "uptime in words");
            fw.Reader = "att"; fw.PagesRead.Add("/cgi-bin/sysinfo.ha"); fw.Uptime = "12:00:00:00";
            fw.NeedsLogin.Add("/cgi-bin/nattable.ha");
            var fc = GatewayReader.Judge(new List<GatewayInfo> { fw }, T0)[0];
            t.Equal(CheckStatus.Good, fc.Status, "healthy fiber line (" + fc.Summary + ")");
            t.Check(fc.Details.Any(d => d.StartsWith("Firewall log: 3")) && fc.Details.Any(d => d.Contains("nattable.ha")), "firewall summary and access-code hint");
            fw.Line["Fiber receive power"] = "-29.0 dBm";
            t.Equal(CheckStatus.Warning, GatewayReader.Judge(new List<GatewayInfo> { fw }, T0)[0].Status, "weak fiber signal: warning");
            fw.Line["Fiber receive power"] = "-15.7 dBm"; fw.Line["Broadband Connection"] = "Down";
            t.Equal(CheckStatus.Problem, GatewayReader.Judge(new List<GatewayInfo> { fw }, T0)[0].Status, "broadband down: problem");
            TimeSpan up;
            t.Check(GatewayReader.TryUptime("12:04:31:07", out up) && up == new TimeSpan(12, 4, 31, 7), "d:h:m:s uptime");
            t.Check(GatewayReader.TryUptime("3 days 01:02:03", out up) && up == new TimeSpan(3, 1, 2, 3), "days and h:m:s");
            var c = GatewayReader.Judge(new List<GatewayInfo> { g }, T0)[0];
            t.Equal(CheckStatus.Good, c.Status, "12 days up, 10% table, one line event: fine (" + c.Summary + ")");
            g.NatUsed = 7500;
            g.Uptime = "0 days 02:00:00";
            c = GatewayReader.Judge(new List<GatewayInfo> { g }, T0)[0];
            t.Equal(CheckStatus.Warning, c.Status, "table 91% full: warning");
            t.Check(c.Summary.StartsWith("It restarted") && c.Summary.Contains("91% full"), c.Summary);
            var deco = new GatewayInfo { Address = IPAddress.Parse("192.168.68.1"), Title = "Deco", PagesRead = { "/" } };
            var dc = GatewayReader.Judge(new List<GatewayInfo> { deco }, T0)[0];
            t.Check(dc.Status == CheckStatus.Info && dc.Summary.Contains("Deco app"), "unknown make: where its log is");
            t.Equal(CheckStatus.Skipped, GatewayReader.Judge(new List<GatewayInfo> { new GatewayInfo { Address = IPAddress.Parse("10.0.0.1"), Error = "timed out" } }, T0)[0].Status, "no answer: skipped");
            t.Check(GatewayReader.WhereIsTheLog("unknown thing").Contains("Status, Logs"), "generic advice");
            var targets = GatewayReader.Targets(new NetPath { Gateway = IPAddress.Parse("192.168.68.1") }, new List<NetHop> { Hop(1, "192.168.68.1", 0.5), Hop(2, "192.168.1.254", 1) });
            t.Equal(2, targets.Count, "router and the gateway behind it");
            t.Equal(1, GatewayReader.Targets(new NetPath { Gateway = IPAddress.Parse("192.168.68.1") }, new List<NetHop> { Hop(1, "192.168.68.1", 0.5), Hop(2, "203.0.113.1", 4) }).Count, "a public hop 2 is not read");
        }

        static void Alerts(T t)
        {
            var on = new AlertSettings { Drops = true, Patterns = true };
            var p = new AlertPolicy();
            DateTime start = T0;
            t.Equal(0, p.Step(start.AddSeconds(5), "drop", start, null, null, 0, on).Count, "5 seconds down: not yet");
            var down = p.Step(start.AddSeconds(10), "drop", start, null, null, 0, on);
            t.Check(down.Count == 1 && down[0].Kind == "down", "10 seconds down: one alert");
            t.Equal(0, p.Step(start.AddSeconds(11), "drop", start, null, null, 0, on).Count, "only once per drop");
            var d1 = new NetDrop { Kind = NetDrop.KindDrop, Start = start, End = start.AddSeconds(28), Seconds = 28, Cause = NetDrop.CauseProvider };
            var back = p.Step(start.AddSeconds(30), "online", null, new List<NetDrop> { d1 }, new List<NetDrop> { d1 }, 0, on);
            t.Check(back.Count == 1 && back[0].Kind == "back" && back[0].Text.Contains("28 seconds"), "back online with the length: " + string.Join(" | ", back));
            var shortDrop = new NetDrop { Kind = NetDrop.KindDrop, Start = start.AddMinutes(1), Seconds = 4, Cause = NetDrop.CauseProvider };
            t.Equal(0, p.Step(start.AddMinutes(1).AddSeconds(5), "online", null, new List<NetDrop> { shortDrop }, new List<NetDrop> { d1, shortDrop }, 0, on).Count, "a 4-second drop is not announced");
            var third = new NetDrop { Kind = NetDrop.KindDrop, Start = start.AddMinutes(2), Seconds = 5, Cause = NetDrop.CauseProvider };
            var pattern = p.Step(start.AddMinutes(2).AddSeconds(6), "online", null, new List<NetDrop> { third }, new List<NetDrop> { d1, shortDrop, third }, 0, on);
            t.Check(pattern.Any(a => a.Kind == "drops" && a.Title.StartsWith("3 drops")), "three drops in an hour");
            t.Check(!p.Step(start.AddMinutes(20), "online", null, null, new List<NetDrop> { d1, shortDrop, third }, 0, on).Any(a => a.Kind == "drops"), "not again within 2 hours");
            t.Check(p.Step(start.AddHours(2).AddMinutes(3), "online", null, null, new List<NetDrop> { d1, shortDrop, third }, 0, on).Any(a => a.Kind == "drops"), "again after 2 hours");
            t.Check(p.Step(start.AddMinutes(30), "online", null, null, null, 25, on).Any(a => a.Kind == "blips"), "25 blips in an hour");

            var f = new AlertPolicy();
            var alerts = new List<NetAlert>();
            for (int i = 0; i < 3; i++)
            {
                DateTime s0 = T0.AddMinutes(i * 2);
                alerts.AddRange(f.Step(s0.AddSeconds(10), "drop", s0, null, null, 0, new AlertSettings { Drops = true }));
                alerts.AddRange(f.Step(s0.AddSeconds(40), "online", null, new List<NetDrop> { new NetDrop { Kind = NetDrop.KindDrop, Start = s0, Seconds = 30, Cause = NetDrop.CauseRouter } }, null, 0, new AlertSettings { Drops = true }));
            }
            t.Equal(1, alerts.Count(a => a.Kind == "flapping"), "flapping: one pause alert");
            t.Equal(4, alerts.Count(a => a.Kind == "down" || a.Kind == "back"), "then drop alerts pause: " + string.Join(" | ", alerts));

            var spikeDrop = NetMonitorReport.SampleDrops(T0).Last();
            t.Check(new AlertPolicy().Step(T0, "online", null, new List<NetDrop> { spikeDrop }, new List<NetDrop> { spikeDrop }, 0, new AlertSettings { Patterns = true }).Any(a => a.Kind == "spike" && a.Text.Contains("Jancy")), "drop after a spike");
            t.Equal(0, new AlertPolicy().Step(T0.AddMinutes(1), "drop", T0, new List<NetDrop> { spikeDrop }, new List<NetDrop> { spikeDrop, spikeDrop, spikeDrop }, 99, new AlertSettings()).Count, "all off: nothing");

            string old = Environment.GetEnvironmentVariable("TWEAKBENCH_DATA");
            try
            {
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", Path.Combine(t.TempFolder(), "alerts"));
                t.Check(!AlertSettings.Read().Drops && !AlertSettings.Read().Patterns, "off by default");
                new AlertSettings { Drops = true, MinDropSeconds = 1 }.Save();
                var back2 = AlertSettings.Read();
                t.Check(back2.Drops && !back2.Patterns && back2.MinDropSeconds == 3, "saved, with the minimum kept");
            }
            finally { Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", old); }
        }

        static PingStats Pings(int sent, int lost, double ms)
        {
            var p = new PingStats { Sent = sent, Lost = lost };
            for (int i = 0; i < sent - lost; i++) p.Times.Add(ms);
            return p;
        }

        static void LoadTests(T t)
        {
            t.Equal("A+", BloatTest.Grade(3), "A+ under 5 ms");
            t.Equal("A", BloatTest.Grade(29), "A under 30");
            t.Equal("B", BloatTest.Grade(59), "B under 60");
            t.Equal("C", BloatTest.Grade(199), "C under 200");
            t.Equal("D", BloatTest.Grade(399), "D under 400");
            t.Equal("F", BloatTest.Grade(400), "F from 400");
            var c = BloatTest.Judge(BloatTest.Sample())[0];
            t.Equal(CheckStatus.Warning, c.Status, "sample is a C");
            t.Check(c.Summary.Contains("Grade C") && c.Summary.Contains("while uploading"), "grade and the worse direction: " + c.Summary);
            t.Check(c.Advice.Any(a => a.Contains("SQM")) && c.Advice.Any(a => a.Contains("Uploads hurt most")), "SQM and upload advice");
            var good = new BloatResult { Idle = Pings(25, 0, 12), Download = Pings(50, 0, 14), Upload = Pings(50, 0, 13), DownMbps = 900, UpMbps = 900, BytesDown = 1, BytesUp = 1 };
            t.Equal(CheckStatus.Good, BloatTest.Judge(good)[0].Status, "2 ms more is an A+");
            t.Check(BloatTest.Judge(good)[0].Advice.Count == 0, "no advice when fine");
            t.Equal(CheckStatus.Skipped, BloatTest.Judge(new BloatResult { Idle = Pings(25, 0, 12), DownError = "blocked" })[0].Status, "server unreachable: skipped");
            var half = BloatTest.Judge(new BloatResult { Idle = Pings(25, 0, 12), Download = Pings(50, 0, 12), Upload = Pings(50, 0, 14), BytesUp = 900000000, UpMbps = 750, DownError = "403 Forbidden" })[0];
            t.Check(half.Status == CheckStatus.Info && half.Summary.StartsWith("Uploads only") && half.Details.Any(d => d.Contains("download half could not run")), "a direction that moved nothing is not graded: " + half.Summary);
            t.Equal(CheckStatus.Skipped, BloatTest.Judge(new BloatResult { Idle = Pings(25, 25, 0) })[0].Status, "no pings: skipped");

            var ok = new BurstResult { Wanted = 500, TcpOk = 500, OpenSeconds = 5.2, RouterBefore = Pings(20, 0, 1), InternetBefore = Pings(20, 0, 12), RouterDuring = Pings(80, 0, 1), InternetDuring = Pings(80, 0, 14), InternetAfter = Pings(20, 0, 12) };
            ok.ConnectMs.AddRange(new double[] { 12, 13, 15 });
            t.Equal(CheckStatus.Good, BurstTest.Judge(ok)[0].Status, "no losses: good");
            var beyond = new BurstResult { Wanted = 1000, TcpOk = 700, TcpFailed = 300, OpenSeconds = 9, RouterBefore = Pings(20, 0, 1), InternetBefore = Pings(20, 0, 12), RouterDuring = Pings(80, 0, 1), InternetDuring = Pings(80, 30, 40), InternetAfter = Pings(20, 0, 12) };
            var b = BurstTest.Judge(beyond)[0];
            t.Equal(CheckStatus.Problem, b.Status, "failures and losses: problem");
            t.Check(!b.Summary.Contains("router itself") && b.Advice.Any(a => a.Contains("passthrough")) && b.Advice.Any(a => a.Contains("SYN flood")), "router answered: table or flood protection: " + b.Summary);
            beyond.RouterDuring = Pings(80, 40, 1);
            t.Check(BurstTest.Judge(beyond)[0].Summary.Contains("router itself stopped"), "router lost too: the router");
            var limited = new BurstResult { Wanted = 1000, TcpOk = 800, TcpFailed = 200, OpenSeconds = 6, RouterBefore = Pings(20, 0, 1), InternetBefore = Pings(20, 0, 12), RouterDuring = Pings(80, 0, 1), InternetDuring = Pings(80, 0, 13), InternetAfter = Pings(20, 0, 12) };
            foreach (var site in new[] { "a", "b", "c", "d", "e", "f" }) limited.ByTarget[site] = new BurstTarget { Ok = site == "a" || site == "b" ? 67 : 167, Failed = site == "a" || site == "b" ? 100 : 0 };
            limited.FailReasons["refused"] = 200;
            var l = BurstTest.Judge(limited)[0];
            t.Equal(CheckStatus.Info, l.Status, "failures at 2 of 6 sites only: the sites limit, not the network (" + l.Summary + ")");
            t.Check(l.Details.Any(d => d.Contains("200 refused")) && l.Details.Any(d => d.StartsWith("By site: a 100/167")), "per site and reason");
            var report = new DiagReport();
            report.Checks.Add(new DiagCheck("X", "y").Set(CheckStatus.Skipped, "Could not run."));
            t.Check(report.Headline.StartsWith("Nothing could be tested"), "all skipped is not healthy");
            var slow = new BurstResult { Wanted = 250, TcpOk = 250, OpenSeconds = 5, RouterBefore = Pings(20, 0, 1), InternetBefore = Pings(20, 0, 12), RouterDuring = Pings(80, 0, 2), InternetDuring = Pings(80, 0, 90) };
            t.Equal(CheckStatus.Warning, BurstTest.Judge(slow)[0].Status, "slowdown only: warning");
            t.Equal(CheckStatus.Skipped, BurstTest.Judge(new BurstResult { Wanted = 250, Error = "This PC is not connected to a network." })[0].Status, "no network: skipped");
        }

        static NetHop Hop(int ttl, string address, params double[] times)
        {
            var h = new NetHop { Ttl = ttl, Address = address == null ? null : IPAddress.Parse(address) };
            h.Times.AddRange(times);
            return h;
        }

        static void DoubleNat(T t)
        {
            var path = new NetPath { Name = "Ethernet", Wireless = false, Gateway = IPAddress.Parse("192.168.1.1") };
            var m = new NetMeasurements { Path = path, Hops = new List<NetHop> { Hop(1, "192.168.1.1", 0.5, 0.6), Hop(2, "192.168.1.254", 0.9, 1), Hop(3, "203.0.113.1", 4, 5) } };
            var c = NetworkCheck.NatCheck(m);
            t.Equal(CheckStatus.Warning, c.Status, "two home routers: double NAT");
            t.Check(c.Summary.StartsWith("Probably double NAT"), "without the router's own address it is probable: " + c.Summary);
            t.Check(c.Advice.Any(a => a.Contains("bridge mode")), "bridge mode advice");
            t.Check(c.Advice.Any(a => a.Contains("passthrough") && a.Contains("still show up")), "passthrough caveat");
            m.RouterWan = IPAddress.Parse("45.30.1.2");
            var pass = NetworkCheck.NatCheck(m);
            t.Equal(CheckStatus.Good, pass.Status, "router holds a public address: passthrough, not double NAT (" + pass.Summary + ")");
            t.Check(pass.Summary.Contains("192.168.1.254") && pass.Summary.Contains("passthrough"), "names the gateway");
            m.RouterWan = IPAddress.Parse("192.168.1.104");
            var sure = NetworkCheck.NatCheck(m);
            t.Check(sure.Status == CheckStatus.Warning && sure.Summary.StartsWith("Double NAT"), "router's own address private: certain");
            m.Hops = new List<NetHop> { Hop(1, "192.168.1.1", 0.5), Hop(2, null), Hop(3, null) };
            t.Equal(CheckStatus.Warning, NetworkCheck.NatCheck(m).Status, "private WAN address alone is enough");
            m.RouterWan = null;

            m.Hops = new List<NetHop> { Hop(1, "192.168.1.1", 0.5), Hop(2, "203.0.113.1", 3, 4) };
            t.Equal(CheckStatus.Good, NetworkCheck.NatCheck(m).Status, "one router, then the provider");

            m.Hops = new List<NetHop> { Hop(1, "192.168.1.1", 0.5), Hop(2, "10.20.0.1", 9, 10), Hop(3, "203.0.113.1", 11) };
            t.Equal(CheckStatus.Good, NetworkCheck.NatCheck(m).Status, "a far private hop is the provider's network");

            m.Hops = new List<NetHop> { Hop(1, "10.0.0.1", 0.5), Hop(2, "10.0.0.138", 1) };
            var maybe = NetworkCheck.NatCheck(m);
            t.Check(maybe.Status == CheckStatus.Warning && maybe.Summary.StartsWith("Probably"), "a near 10.x hop is probably double NAT");

            m.Hops = new List<NetHop> { Hop(1, "192.168.1.1", 0.5), Hop(2, "100.72.0.1", 6), Hop(3, "203.0.113.1", 9) };
            t.Equal(CheckStatus.Info, NetworkCheck.NatCheck(m).Status, "carrier-grade NAT noted");

            m.Hops = new List<NetHop> { Hop(1, "203.0.113.7", 1), Hop(2, "203.0.113.1", 3) };
            t.Equal(CheckStatus.Good, NetworkCheck.NatCheck(m).Status, "public first hop: no NAT at home");

            m.Hops = new List<NetHop> { Hop(1, null), Hop(2, null) };
            t.Equal(CheckStatus.Skipped, NetworkCheck.NatCheck(m).Status, "nothing answered");
            m.Hops = null;
            t.Check(NetworkCheck.NatCheck(m) == null, "not traced: no check");
            t.Equal("http://192.168.68.1:1900/igd.xml", NetProbe.SsdpLocation("HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=120\r\nLocation: http://192.168.68.1:1900/igd.xml\r\nST: x\r\n\r\n"), "SSDP location");
            t.Check(NetProbe.SsdpLocation("HTTP/1.1 200 OK\r\nST: x\r\n") == null, "no location");
            string desc = "<root><device><serviceList><service><serviceType>urn:schemas-upnp-org:service:Layer3Forwarding:1</serviceType><controlURL>/l3</controlURL></service>"
                + "<service>\n <serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>\n <controlURL>/ctl/IPConn</controlURL></service></serviceList></device></root>";
            var svcs = NetProbe.UpnpWanServices(desc, "http://192.168.68.1:1900/igd.xml");
            t.Equal(1, svcs.Count, "one WAN service");
            t.Equal("http://192.168.68.1:1900/ctl/IPConn", svcs[0].Item2, "control URL made absolute");
            t.Equal("http://192.168.68.1:5000/c", NetProbe.UpnpWanServices("<URLBase>http://192.168.68.1:5000/</URLBase><service><serviceType>urn:schemas-upnp-org:service:WANPPPConnection:1</serviceType><controlURL>c</controlURL></service>", "http://192.168.68.1:1900/x.xml")[0].Item2, "URLBase respected");
            t.Equal("45.30.1.2", NetProbe.UpnpExternalAddress("<s:Envelope><s:Body><u:GetExternalIPAddressResponse><NewExternalIPAddress>45.30.1.2</NewExternalIPAddress></u:GetExternalIPAddressResponse></s:Body></s:Envelope>").ToString(), "external address read");
            t.Check(NetProbe.UpnpExternalAddress("<NewExternalIPAddress>0.0.0.0</NewExternalIPAddress>") == null, "0.0.0.0 is no address");
            t.Check(NetProbe.IsPrivate(IPAddress.Parse("172.31.0.1")) && !NetProbe.IsPrivate(IPAddress.Parse("172.32.0.1")), "172.16/12 edges");
            t.Check(NetProbe.IsCarrierNat(IPAddress.Parse("100.127.255.1")) && !NetProbe.IsCarrierNat(IPAddress.Parse("100.128.0.1")), "100.64/10 edges");
        }

        static void Blips(T t)
        {
            int s;
            var d = Warm(out s);
            d.Feed(S(s++, X)); d.Feed(S(s++, X)); d.Feed(S(s++, 20));         // router answered: beyond it
            d.Feed(S(s++, X, X)); d.Feed(S(s++, 20));                          // router missed too: local
            d.Stop(T0.AddSeconds(s));
            t.Equal(2, d.FinishedMinutes.Sum(m => m.Blips), "two blips");
            t.Equal(3, d.FinishedMinutes.Sum(m => m.BlipSeconds), "three seconds lost");
            t.Equal(1, d.FinishedMinutes.Sum(m => m.BlipsLocal), "one where the router missed too");

            var minutes = new List<NetMinute>();
            for (int i = 0; i < 120; i++) minutes.Add(new NetMinute { Time = T0.AddMinutes(i), Samples = 60, InternetOk = 59, Blips = i % 6 == 0 ? 1 : 0, BlipSeconds = i % 6 == 0 ? 1 : 0 });
            var c = NetMonitorReport.BlipCheck(minutes);
            t.Equal(CheckStatus.Warning, c.Status, "10 an hour is a warning");
            t.Check(c.Advice.Any(a => a.Contains("beyond it")), "router kept answering: beyond the router");
            t.Check(NetMonitorReport.BlipCheck(minutes.Take(5).ToList()) == null, "too little monitoring");
            foreach (var m in minutes) m.Blips = 0;
            t.Equal(CheckStatus.Good, NetMonitorReport.BlipCheck(minutes).Status, "no blips is good");
            t.Check(NetMonitorReport.Build(new List<NetDrop>(), minutes, T0, T0.AddHours(2)).Checks.Any(x => x.Name == "Short blips"), "in the drop report");

            var buckets = ChartData.FromMinutes(new List<NetMinute> { new NetMinute { Time = T0, Samples = 60, Blips = 2 }, new NetMinute { Time = T0.AddMinutes(1), Samples = 60, Blips = 1 } }, T0, T0.AddMinutes(2), 1);
            t.Equal(3, buckets[0].Blips, "blips add up in a chart bar");
        }

        static void BeforeAfter(T t)
        {
            var mark = new NetMark { Time = T0.AddDays(1), Text = "Turned on passthrough" };
            var minutes = new List<NetMinute>();
            for (int i = 0; i < 48 * 60; i++) minutes.Add(new NetMinute { Time = T0.AddMinutes(i), Samples = 60, InternetOk = 60, InternetAvg = 20, Blips = i < 24 * 60 && i % 10 == 0 ? 1 : 0 });
            var drops = new List<NetDrop>();
            for (int i = 0; i < 20; i++) drops.Add(new NetDrop { Kind = NetDrop.KindDrop, Start = T0.AddHours(i + 0.5), End = T0.AddHours(i + 0.5).AddSeconds(10), Seconds = 10, Cause = NetDrop.CauseProvider });
            var c = NetCompare.Compare(mark, new List<NetMark> { mark }, drops, minutes, T0.AddDays(2));
            t.Equal(CheckStatus.Good, c.Status, "fewer drops and blips after: better (" + c.Summary + ")");
            t.Check(c.Summary.Contains("ewer drops") && c.Summary.Contains("ewer blips"), "names what improved");
            t.Check(c.Details[0].StartsWith("Before: 24 hours"), "before is the same length: " + c.Details[0]);

            var early = NetCompare.Compare(mark, new List<NetMark> { mark }, drops, minutes, T0.AddDays(1).AddMinutes(20));
            t.Equal(CheckStatus.Info, early.Status, "20 minutes after: too early");
            t.Check(early.Summary.StartsWith("Too early"), "says so");

            foreach (var m in minutes) m.Blips = 0;
            drops.Add(new NetDrop { Kind = NetDrop.KindDrop, Start = T0.AddHours(30), End = T0.AddHours(30).AddSeconds(5), Seconds = 5 });
            for (int i = 0; i < 60; i++) drops.Add(new NetDrop { Kind = NetDrop.KindDrop, Start = T0.AddHours(26).AddMinutes(i * 20), End = T0.AddHours(26).AddMinutes(i * 20).AddSeconds(5), Seconds = 5 });
            t.Equal(CheckStatus.Warning, NetCompare.Compare(mark, new List<NetMark> { mark }, drops, minutes, T0.AddDays(2)).Status, "more drops after: worse");

            var second = new NetMark { Time = T0.AddDays(1).AddHours(12), Text = "New cable" };
            var both = new List<NetMark> { mark, second };
            var first = NetCompare.Compare(mark, both, new List<NetDrop>(), minutes, T0.AddDays(2));
            t.Check(first.Details[1].StartsWith("After: 12 hours"), "after stops at the next mark: " + first.Details[1]);
            var later = NetCompare.Compare(second, both, new List<NetDrop>(), minutes, T0.AddDays(2));
            t.Check(later.Details[0].StartsWith("Before: 12 hours"), "before starts at the previous mark: " + later.Details[0]);
            t.Equal(2, NetCompare.Recent(both, new List<NetDrop>(), minutes, T0.AddDays(2)).Count, "recent marks compared");

            string old = Environment.GetEnvironmentVariable("TWEAKBENCH_DATA");
            try
            {
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", Path.Combine(t.TempFolder(), "marks"));
                t.Equal(0, NetMarks.Read().Count, "no marks yet");
                var a = NetMarks.Add(DateTime.Now.AddHours(-2), "  New router  ");
                NetMarks.Add(DateTime.Now.AddHours(-5), new string('x', 200));
                var back = NetMarks.Read();
                t.Equal(2, back.Count, "two marks");
                t.Equal("New router", back[1].Text, "trimmed, oldest first");
                t.Equal(80, back[0].Text.Length, "long text cut");
                NetMarks.Remove(a);
                t.Equal(1, NetMarks.Read().Count, "removed");
                var r = new DiagReport();
                r.Checks.Add(new DiagCheck("A", "Overview"));
                r.Checks.Add(new DiagCheck("A", "Next"));
                NetCompare.AddTo(r, new List<DiagCheck> { new DiagCheck(NetCompare.Area, "x") });
                t.Equal(NetCompare.Area, r.Checks[1].Area, "comparison right after the overview");
            }
            finally { Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", old); }
        }

        static void FreshStart(T t)
        {
            // Two days monitored: a blip every 10 minutes on day one and 10 provider drops after the cable was marked, then a fresh start, then 1 drop and no blips.
            var fresh = new NetMark { Time = T0.AddDays(1), Text = NetFresh.DefaultText, Fresh = true };
            var plain = new NetMark { Time = T0.AddHours(12), Text = "New cable" };
            var marks = new List<NetMark> { plain, fresh };
            var minutes = new List<NetMinute>();
            for (int i = 0; i < 48 * 60; i++) minutes.Add(new NetMinute { Time = T0.AddMinutes(i), Samples = 60, InternetOk = 60, InternetAvg = 20, Blips = i < 24 * 60 && i % 10 == 0 ? 1 : 0 });
            var drops = new List<NetDrop>();
            for (int i = 0; i < 10; i++) drops.Add(new NetDrop { Kind = NetDrop.KindDrop, Start = T0.AddHours(i + 12.5), End = T0.AddHours(i + 12.5).AddSeconds(10), Seconds = 10, Cause = NetDrop.CauseProvider });
            drops.Add(new NetDrop { Kind = NetDrop.KindSlow, Start = T0.AddHours(20), End = T0.AddHours(20).AddSeconds(8), Seconds = 8, Cause = NetDrop.CauseUpstreamSlow });
            drops.Add(new NetDrop { Kind = NetDrop.KindDrop, Start = T0.AddHours(30), End = T0.AddHours(30).AddSeconds(10), Seconds = 10, Cause = NetDrop.CauseRouter });
            DateTime now = T0.AddDays(2), from = T0;

            t.Check(NetFresh.Latest(marks, now) == fresh, "the fresh start, not the plain mark");
            t.Check(NetFresh.Latest(new List<NetMark> { plain }, now) == null, "a plain mark is not a fresh start");
            t.Check(NetFresh.Latest(marks, T0.AddHours(20)) == null, "a fresh start in the future does not count yet");
            t.Equal(T0.AddDays(1), NetFresh.Start(fresh, from), "counts from the fresh start");
            t.Equal(T0.AddDays(1).AddHours(6), NetFresh.Start(fresh, T0.AddDays(1).AddHours(6)), "a range that starts later is not widened");

            var comparisons = NetCompare.Recent(marks, drops, minutes, now);
            List<NetDrop> shownDrops; List<NetMinute> shownMinutes; DateTime start;
            var r = NetFresh.Report(drops, minutes, marks, comparisons, from, now, false, out shownDrops, out shownMinutes, out start);
            t.Equal(T0.AddDays(1), start, "report starts at the fresh start");
            t.Equal(1, shownDrops.Count, "only the drop after the fresh start");
            t.Equal(24 * 60, shownMinutes.Count, "only the minutes after the fresh start");
            t.Check(r.Checks[0].Name == "Drops recorded" && r.Checks[0].Summary.StartsWith("1 drop"), "overview counts 1 drop: " + r.Checks[0].Summary);
            t.Check(!r.Checks.Any(c => c.Name == "Short blips" && c.Status != CheckStatus.Good), "no blips after the fresh start");
            t.Check(!r.Checks.Any(c => c.Name == "Slow spells"), "the earlier slow spell is left out");
            t.Equal("Started fresh", r.Checks[1].Name, "the note comes right after the overview");
            t.Check(r.Checks[1].Summary.Contains("10 drops, 144 blips and 1 slow spell(s)") && r.Checks[1].Summary.Contains("Nothing was deleted"), "says what is left out: " + r.Checks[1].Summary);
            var compared = r.Checks.Where(c => c.Area == NetCompare.Area).ToList();
            t.Equal(2, compared.Count, "both marks still compared");
            t.Equal(CheckStatus.Good, compared[0].Status, "the fresh start's comparison uses the drops before it (" + compared[0].Summary + ")");
            t.Check(compared[0].Details[0].Contains(" 10 drop(s)"), "before the fresh start has its drops: " + compared[0].Details[0]);

            var all = NetFresh.Report(drops, minutes, marks, comparisons, from, now, true, out shownDrops, out shownMinutes, out start);
            t.Equal(from, start, "Show earlier drops: the whole range");
            t.Equal(drops.Count, shownDrops.Count, "every drop shown");
            t.Check(all.Checks[0].Summary.StartsWith("11 drops"), "overview counts them all: " + all.Checks[0].Summary);
            t.Check(all.Checks[1].Name == "Started fresh" && all.Checks[1].Summary.Contains("Earlier drops are shown too"), "the note says earlier drops are shown");

            var plainOnly = NetFresh.Report(drops, minutes, new List<NetMark> { plain }, new List<DiagCheck>(), from, now, false, out shownDrops, out shownMinutes, out start);
            t.Equal(from, start, "no fresh start: the whole range");
            t.Check(!plainOnly.Checks.Any(c => c.Name == "Started fresh"), "no note without a fresh start");
            t.Check(NetFresh.Note(fresh, drops, minutes, T0.AddDays(1).AddHours(1), false) == null, "no note when the fresh start is before the range");

            string old = Environment.GetEnvironmentVariable("TWEAKBENCH_DATA");
            try
            {
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", Path.Combine(t.TempFolder(), "fresh"));
                var a = NetMarks.Add(DateTime.Now.AddHours(-1), "  ", true);
                var b = NetMarks.Add(DateTime.Now.AddHours(-1), "Turned off EEE", true);
                NetMarks.Add(DateTime.Now.AddHours(-3), "New cable");
                var back = NetMarks.Read();
                t.Equal(3, back.Count, "three marks");
                t.Check(back.Count(m => m.Fresh) == 2 && !back[0].Fresh, "fresh flag kept in marks.jsonl");
                t.Equal(NetFresh.DefaultText, a.Text, "empty text: \"Started fresh\"");
                NetMarks.Remove(a);
                back = NetMarks.Read();
                t.Check(back.Count == 2 && back.Any(m => m.Text == b.Text && m.Fresh), "removing one fresh start leaves the others");
                t.Check(!TweakBench.Core.Json.Serialize(new NetMark { Text = "x" }).Contains("\"Time\""), "Time is not written twice");
                var legacy = TweakBench.Core.Json.Deserialize<NetMark>("{\"TimeText\":\"2026-12-01T12:30:00.000-05:00\",\"Text\":\"Old mark\"}");
                t.Check(legacy != null && !legacy.Fresh, "marks saved before 1.13.0 read as plain marks");
            }
            finally { Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", old); }
        }

        static void MonitorNames(T t)
        {
            string saved = Environment.GetEnvironmentVariable("TWEAKBENCH_DATA");
            try
            {
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", null);
                t.Equal(@"Local\TweakBench.NetworkMonitor", NetMonitorControl.MutexName, "real monitor keeps its lock name");
                t.Equal(@"Local\TweakBench.NetworkMonitor.Quit", NetMonitorControl.QuitEventName, "real monitor keeps its quit name");
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", @"C:\Temp\tb-a\data");
                string a = NetMonitorControl.MutexName, aq = NetMonitorControl.QuitEventName;
                t.Check(a.StartsWith(@"Local\TweakBench.NetworkMonitor.") && a != @"Local\TweakBench.NetworkMonitor", "a scratch copy gets its own lock");
                t.Check(aq.EndsWith(".Quit") && aq != @"Local\TweakBench.NetworkMonitor.Quit", "a scratch copy gets its own quit signal");
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", @"c:\temp\TB-A\data\");
                t.Equal(a, NetMonitorControl.MutexName, "same folder, same lock");
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", @"C:\Temp\tb-b\data");
                t.Check(NetMonitorControl.MutexName != a, "another folder, another lock");
            }
            finally { Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", saved); }
        }

        static void Activity(T t)
        {
            DateTime at = T0.AddHours(2);
            var history = NetActivity.SampleHistory(at);
            var a = NetActivity.Before(at, at.AddSeconds(20), history);
            t.Check(a.Spike && a.SpikeKind == "connections", "hundreds of new connections before a drop is a spike");
            t.Equal("Jancy", a.TopApps[0].Name, "busiest app named");
            t.Check(a.TypicalNew >= 20 && a.TypicalNew < 100, "usual level from the hour before (" + a.TypicalNew + ")");
            t.Check(a.Timeline.Count >= 36, "timeline kept for the chart");
            t.Check(NetActivity.Describe(a).StartsWith("after heavy activity: Jancy made"), "described");

            var quiet = NetActivity.Before(at.AddMinutes(-20), at.AddMinutes(-20).AddSeconds(10), history);
            t.Check(!quiet.Spike && NetActivity.Describe(quiet) == "", "quiet time is not a spike");
            t.Check(!NetActivity.Before(at, at, new List<ActivitySample>()).Spike, "no history: no spike");

            var drops = new List<NetDrop>
            {
                new NetDrop { Start = at, End = at.AddSeconds(5), Activity = a },
                new NetDrop { Start = at.AddHours(1), End = at.AddHours(1).AddSeconds(5), Activity = a },
                new NetDrop { Start = at.AddHours(2), End = at.AddHours(2).AddSeconds(5), Activity = quiet },
            };
            var suspects = NetActivity.Suspects(drops);
            t.Check(suspects.Count == 1 && suspects[0].Item1 == "Jancy" && suspects[0].Item2 == 2, "Jancy before two drops");

            t.Equal("Edge", NetActivity.FriendlyName("msedge"), "friendly name");
            t.Equal("myapp", NetActivity.FriendlyName("myapp"), "unknown name kept");

            var minutes = ChartData.MinutesFromSamples(history);
            var spikeMinute = minutes.OrderByDescending(m => m.NewConns).First();
            t.Check(spikeMinute.NewConns > 150 && spikeMinute.Apps[0].Name == "Jancy" && spikeMinute.RxBytes > 0, "minute summary");
            var buckets = ChartData.FromMinutes(minutes, at.AddMinutes(-60), at, 30);
            t.Equal(30, buckets.Count, "30 bars of 2 minutes");
            t.Check(buckets.All(b => b.HasData), "every bar has data");
            t.Equal(minutes.Where(m => m.Time >= at.AddMinutes(-60) && m.Time < at).Sum(m => m.NewConns), buckets.Sum(b => b.New), "no connection lost or counted twice");
            t.Equal("Jancy", ChartData.TopApps(buckets, 5)[0], "top app first");
            t.Equal(5, ChartData.FromMinutes(minutes, at.AddMinutes(-5), at, 240).Count, "short range: one bar a minute");
            t.Equal(history.Count, ChartData.FromSamples(history).Count, "one bar per sample");
        }

        static void Probes(T t)
        {
            byte[] q = NetProbe.DnsQuery(0x1234, "www.msftconnecttest.com");
            t.Equal((byte)0x12, q[0], "query id high byte");
            t.Equal((byte)0x01, q[2], "recursion desired");
            t.Equal((byte)3, q[12], "first label length");
            t.Equal((byte)1, q[q.Length - 1], "class IN");
            var reply = new byte[] { 0x12, 0x34, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0 };
            t.Equal(0, NetProbe.DnsRcode(reply, reply.Length, 0x1234), "answer found");
            reply[3] = 0x83;
            t.Equal(3, NetProbe.DnsRcode(reply, reply.Length, 0x1234), "no such name still answers");
            t.Equal(-1, NetProbe.DnsRcode(reply, reply.Length, 0x9999), "other id ignored");
            reply[2] = 0x01;
            t.Equal(-1, NetProbe.DnsRcode(reply, reply.Length, 0x1234), "a question is not an answer");
            t.Throws<ArgumentException>(() => NetProbe.DnsQuery(1, "a..b"), "empty label refused");

            var s = new PingStats { Sent = 10, Lost = 1, Times = { 10, 12, 10, 11, 10, 200, 10, 11, 10 } };
            t.Equal(10.0, s.Median, "median");
            t.Equal(1, s.Spikes, "one spike");
            t.Check(Math.Abs(s.LossPct - 10) < 0.001, "loss percent");
            t.Check(s.Jitter > 40, "a spike raises jitter");
            t.Equal("1 Gbps", NetProbe.Speed(1000000000), "speed text");
            t.Equal("100 Mbps", NetProbe.Speed(100000000), "speed text Mbps");
            t.Check(NetProbe.IsVpnName("WireGuard Tunnel") && !NetProbe.IsVpnName("Intel(R) Ethernet Controller I225-V"), "VPN names");

            var w = new WifiInfo { Ssid = "Home", Bssid = "aa:aa:aa:aa:aa:01", FrequencyMhz = 2437 };
            NetProbe.ApplyScan(w, new List<Tuple<string, string, int>>
            {
                Tuple.Create("Home", "aa:aa:aa:aa:aa:01", 2437), Tuple.Create("Home", "aa:aa:aa:aa:aa:02", 5180),
                Tuple.Create("Next door", "bb:bb:bb:bb:bb:01", 2437), Tuple.Create("Other", "cc:cc:cc:cc:cc:01", 2462),
            });
            t.Equal(1, w.SameChannel, "one neighbour on the channel");
            t.Check(w.OtherBandAvailable, "5 GHz twin found");
            t.Equal("2.4 GHz", w.Band, "band from frequency");
            t.Equal("6 GHz", new WifiInfo { FrequencyMhz = 5975, Channel = 5 }.Band, "6 GHz is not mistaken for 2.4 GHz channel 5");
            t.Equal("5 GHz", new WifiInfo { Channel = 36 }.Band, "band from channel");
            t.Equal(-76, new WifiInfo { Quality = 48 }.Dbm, "dBm estimated from quality");
        }

        static PingStats Good(double ms) { var s = new PingStats { Label = "x", Sent = 40 }; for (int i = 0; i < 40; i++) s.Times.Add(ms); return s; }
        static PingStats Dead() { return new PingStats { Label = "x", Sent = 40, Lost = 40 }; }

        static NetMeasurements Healthy(bool wifi)
        {
            return new NetMeasurements
            {
                Path = new NetPath { Name = "Net", Description = "Adapter", Up = true, Wireless = wifi, Ethernet = !wifi, SpeedBps = 1000000000, Gateway = IPAddress.Parse("192.168.1.1"), Dns = { IPAddress.Parse("192.168.1.1") } },
                Wifi = wifi ? new WifiInfo { Connected = true, Ssid = "Home", Quality = 90, Rssi = -55, Channel = 36, FrequencyMhz = 5180, RxMbps = 866, TxMbps = 866, SameChannel = 1 } : null,
                Router = Good(wifi ? 3 : 0.5), Cloudflare = Good(15), Google = Good(18),
                Dns = { new DnsResult { Server = "192.168.1.1", Answered = true, Rcode = 0, Ms = 12 } },
                Web = "ok", WebMs = 40, NewErrors = 0,
            };
        }

        static void PlainLanguage(T t)
        {
            t.Check(NetProbe.ExpectedTestPage(new StringReader(NetProbe.NcsiText + "\r\n")), "normal Windows connectivity test page");
            var portal = new StringReader(new string('x', 8000));
            t.Check(!NetProbe.ExpectedTestPage(portal) && portal.Peek() == 'x', "unexpected page is read only up to a small limit");
            var r = new DiagReport();
            var m = Healthy(true);
            m.Path.Name = m.Wifi.Ssid = "private example";
            m.WebError = "private message";
            r.Checks.Add(new DiagCheck("private", "private").Set(CheckStatus.Info, "private"));
            var summary = NetworkSummary.Check(m, r);
            t.Equal(CheckStatus.Good, summary.Status, "good check");
            t.Equal(3, summary.Readings.Count, "three short readings");
            t.Check(!summary.ForSharing().Contains("private") && !summary.ForSharing().Contains("192.168."), "summary excludes raw names, notes and addresses");
            m.Wifi.Rssi = -81;
            t.Check(NetworkSummary.Check(m, r).Next.Contains("closer"), "one action for weak signal");
            m.Wifi.NeedsLocation = true;
            t.Equal("Not measured", NetworkSummary.Check(m, r).Readings[0].Value, "hidden Wi-Fi is unknown");
            m.Wifi = new WifiInfo { Connected = false };
            t.Check(NetworkSummary.Check(m, r).OfferSettings, "lost Wi-Fi after web success points to settings");
            m.Wifi = new WifiInfo { Connected = true };
            t.Equal(CheckStatus.Skipped, NetworkCheck.WifiCheck(m.Wifi, m.Path).Status, "missing signal is not strong");
            m.Router = Dead();
            t.Equal(CheckStatus.Good, NetworkSummary.Check(m, r).Status, "silent router can still pass web traffic");
            m.Cloudflare = m.Google = Dead();
            t.Equal(CheckStatus.Info, NetworkCheck.Judge(m)[0].Status, "blocked timing checks with web working do not throw or claim timing");
            t.Equal(CheckStatus.Info, NetworkSummary.Check(m, r).Status, "page loaded, timing unknown");
            m.Web = "portal";
            t.Check(NetworkSummary.Check(m, r).Headline.Contains("sign-in") && NetworkCheck.Judge(m)[0].Status == CheckStatus.Warning, "unexpected page even without ping answers");
            m.Web = "fail";
            t.Equal(CheckStatus.Problem, NetworkSummary.Check(m, r).Status, "failed page and both probes");
            t.Equal(CheckStatus.Problem, NetworkSummary.Check(new NetMeasurements(), r).Status, "no active path");
            m = Healthy(false);
            m.Dns[0].Answered = false;
            t.Check(NetworkSummary.Check(m, r).Meaning.Contains("page opened"), "web success despite failed direct DNS");
            m.Web = "fail";
            t.Check(NetworkSummary.Check(m, r).Meaning.Contains("by name"), "DNS in everyday words");
            m = Healthy(false);
            m.Google = m.Cloudflare = Good(180);
            t.Check(NetworkSummary.Check(m, r).Headline.Contains("slow"), "slow response");
            m = Healthy(false);
            m.NewErrors = 5;
            t.Check(NetworkSummary.Check(m, r).Next.Contains("cable"), "wired adapter errors");
            r.Checks.Add(new DiagCheck(NetworkCheck.History, "private").Set(CheckStatus.Warning, "private"));
            t.Check(NetworkSummary.Check(Healthy(false), r).Meaning.Contains("Earlier"), "past trouble separate from current");
            r.Cancelled = true;
            t.Equal("Check stopped", NetworkSummary.Check(Healthy(true), r).Headline, "stopping suppresses partial verdict");
            var minutes = new List<NetMinute>();
            var drops = new List<NetDrop>();
            t.Equal(CheckStatus.Info, NetworkSummary.History(drops, minutes).Status, "empty monitoring does not imply healthy");
            minutes.Add(new NetMinute { Samples = 60, InternetOk = 60 });
            t.Equal(CheckStatus.Good, NetworkSummary.History(drops, minutes).Status, "monitored time with no events");
            minutes[0].InternetOk = 0;
            t.Equal(CheckStatus.Info, NetworkSummary.History(drops, minutes).Status, "a missing drop record cannot hide failed readings");
            minutes[0].InternetOk = 60;
            drops.Add(new NetDrop { Kind = NetDrop.KindSlow, Note = "private" });
            t.Equal(CheckStatus.Info, NetworkSummary.History(drops, minutes).Status, "slow is not a full drop");
            drops.Add(new NetDrop { Note = "private", Ssid = "private" });
            var history = NetworkSummary.History(drops, minutes);
            t.Check(history.Headline.StartsWith("1 ") && !history.ForSharing().Contains("private"), "count only drops and omit notes");
            t.Equal("Unknown", history.Readings[0].Value, "no invented duration");
            var sampleDrops = NetMonitorReport.SampleDrops(T0);
            history = NetworkSummary.History(sampleDrops, minutes);
            t.Equal("2 min 56 sec", history.Readings[0].Value, "durations add only connection losses");
            t.Equal("1 min 35 sec", history.Readings[1].Value, "longest interruption");
            t.Equal("1", history.Readings[2].Value, "slow periods counted separately");
            t.Check(history.Next.Contains("closer"), "majority Wi-Fi trouble has a specific next step");
            sampleDrops.ForEach(d => d.Cause = NetDrop.CauseProvider);
            t.Check(NetworkSummary.History(sampleDrops, minutes).Next.Contains("provider"), "provider advice includes a second device check");
            t.Check(!NetworkCheck.Sample(T0).Network.ForSharing().Contains("Home"), "sample share excludes SSID");
        }

        static void Verdicts(T t)
        {
            var none = NetworkCheck.Judge(new NetMeasurements());
            t.Equal(CheckStatus.Problem, none[0].Status, "no network is a problem");

            var ok = NetworkCheck.Judge(Healthy(true));
            t.Equal(CheckStatus.Good, ok[0].Status, "healthy Wi-Fi: no trouble");
            t.Check(ok.All(c => c.Status >= CheckStatus.Good), "healthy: nothing flagged");

            var m = Healthy(true); m.Cloudflare = Dead(); m.Google = Dead(); m.Web = "fail";
            var down = NetworkCheck.Judge(m);
            t.Check(down[0].Status == CheckStatus.Problem && down[0].Summary.Contains("provider"), "router answers, internet does not: provider");

            m = Healthy(true); m.Router = Dead(); m.Cloudflare = Dead(); m.Google = Dead(); m.Web = "fail";
            t.Check(NetworkCheck.Judge(m)[0].Summary.Contains("cannot reach the router"), "router silent and nothing works: local");

            m = Healthy(false); m.Router = Dead();
            var silent = NetworkCheck.Judge(m);
            t.Equal(CheckStatus.Good, silent[0].Status, "a router that ignores pings is not a fault when the internet works");
            t.Equal(CheckStatus.Info, silent.First(c => c.Area == NetworkCheck.RouterArea).Status, "router check says it ignores pings");

            m = Healthy(true); m.Router = new PingStats { Label = "Router", Sent = 40, Lost = 6 }; for (int i = 0; i < 34; i++) m.Router.Times.Add(4);
            var lossy = NetworkCheck.Judge(m);
            t.Equal(CheckStatus.Problem, lossy.First(c => c.Area == NetworkCheck.RouterArea).Status, "15% loss to the router on Wi-Fi is a problem");
            t.Check(lossy[0].Summary.Contains("Wi-Fi"), "verdict names the Wi-Fi link");

            m = Healthy(false); m.Cloudflare = Good(180); m.Google = Good(190);
            var slow = NetworkCheck.Judge(m);
            t.Check(slow[0].Summary.Contains("beyond the router"), "slow internet with a fast router points beyond it");

            m = Healthy(false); m.Dns = new List<DnsResult> { new DnsResult { Server = "192.168.1.1", Error = "no answer" } };
            var dns = NetworkCheck.Judge(m);
            t.Equal(CheckStatus.Problem, dns.First(c => c.Area == NetworkCheck.DnsArea).Status, "no DNS answers while the internet works is a problem");
            t.Check(dns[0].Summary.Contains("DNS"), "verdict names DNS");

            m = Healthy(false); m.Path.SpeedBps = 100000000;
            t.Equal(CheckStatus.Warning, NetworkCheck.Judge(m).First(c => c.Area == NetworkCheck.Connection).Status, "100 Mbps cable link is worth a look");

            m = Healthy(true); m.Web = "portal"; m.WebError = "answered with HTTP 302";
            t.Check(NetworkCheck.Judge(m)[0].Summary.Contains("sign-in page"), "captive portal named");

            var weak = NetworkCheck.WifiCheck(new WifiInfo { Connected = true, Ssid = "Home", Quality = 30, Rssi = -82, Channel = 6, FrequencyMhz = 2437, SameChannel = 8, OtherBandAvailable = true }, null);
            t.Equal(CheckStatus.Problem, weak.Status, "-82 dBm is a problem");
            t.Check(weak.Advice.Any(a => a.Contains("5 GHz")), "5 GHz twin suggested");
            t.Check(weak.Advice.Any(a => a.Contains("channel 1, 6 or 11")), "crowded channel advice");
            t.Equal(CheckStatus.Skipped, NetworkCheck.WifiCheck(new WifiInfo { NeedsLocation = true }, null).Status, "location off: skipped with a hint");

            var sample = NetworkCheck.Sample(DateTime.Now);
            t.Check(sample.Checks.Count > 5 && sample.Count(CheckStatus.Problem) + sample.Count(CheckStatus.Warning) > 0, "sample report has findings");
        }

        static readonly DateTime T0 = new DateTime(2026, 11, 30, 20, 0, 0);

        static NetSample S(int second, double internet, double router = 3, bool adapter = true, bool wifi = true, bool wifiConnected = true, int signal = -60, bool? dns = null, string bssid = "ap1")
        {
            return new NetSample
            {
                Time = T0.AddSeconds(second), AdapterUp = adapter, Wireless = wifi, WifiConnected = wifiConnected, Signal = signal, Bssid = bssid,
                RouterTested = adapter, RouterMs = adapter ? router : double.NaN, InternetMs = internet, DnsOk = dns,
            };
        }

        const double X = double.NaN;

        static DropDetector Warm(out int second)
        {
            var d = new DropDetector();
            for (second = 0; second < 60; second++) d.Feed(S(second, 20));
            return d;
        }

        static void Detector(T t)
        {
            int s;
            var d = Warm(out s);
            for (int i = 0; i < 10; i++) d.Feed(S(s++, X));
            t.Equal("drop", d.State, "ten seconds without answers is a drop");
            for (int i = 0; i < 3; i++) d.Feed(S(s++, 20));
            var drop = d.Finished.Single();
            t.Equal(NetDrop.CauseProvider, drop.Cause, "router answered: provider");
            t.Equal(10.0, drop.Seconds, "lasted ten seconds");
            t.Equal(-60, drop.SignalBefore, "signal before kept");
            t.Equal("online", d.State, "back online");

            d = Warm(out s);
            d.Feed(S(s++, X)); d.Feed(S(s++, X)); d.Feed(S(s++, 20)); d.Feed(S(s++, 20));
            t.Equal(0, d.Finished.Count, "a two-second loss is not a drop");
            d.Stop(T0.AddSeconds(s));
            t.Check(d.FinishedMinutes.Sum(m => m.Blips) == 1, "it is counted as a blip");

            d = Warm(out s);
            for (int i = 0; i < 6; i++) d.Feed(S(s++, X, X, wifiConnected: false));
            for (int i = 0; i < 2; i++) d.Feed(S(s++, 20, bssid: "ap2"));
            t.Equal(NetDrop.CausePc, d.Finished.Single().Cause, "Wi-Fi disconnected: this PC");
            t.Check(d.Finished.Single().Roamed, "came back on another access point");

            d = Warm(out s);
            for (int i = 0; i < 6; i++) d.Feed(S(s++, X, X, adapter: false, wifi: false));
            for (int i = 0; i < 2; i++) d.Feed(S(s++, 20, wifi: false));
            t.Equal(NetDrop.CausePc, d.Finished.Single().Cause, "adapter down: this PC");

            d = Warm(out s);
            for (int i = 0; i < 6; i++) d.Feed(S(s++, X, X));
            for (int i = 0; i < 2; i++) d.Feed(S(s++, 20));
            t.Equal(NetDrop.CauseWifiLink, d.Finished.Single().Cause, "Wi-Fi up, router silent: the Wi-Fi link");

            d = new DropDetector();
            for (s = 0; s < 60; s++) d.Feed(S(s, 20, wifi: false));
            for (int i = 0; i < 6; i++) d.Feed(S(s++, X, X, wifi: false));
            for (int i = 0; i < 2; i++) d.Feed(S(s++, 20, wifi: false));
            t.Equal(NetDrop.CauseRouter, d.Finished.Single().Cause, "cable up, router silent: the router");

            d = new DropDetector();
            for (s = 0; s < 60; s++) d.Feed(S(s, 20, X));
            for (int i = 0; i < 6; i++) d.Feed(S(s++, X, X));
            for (int i = 0; i < 2; i++) d.Feed(S(s++, 20, X));
            t.Equal(NetDrop.CauseBeyond, d.Finished.Single().Cause, "router never answers pings: router or provider");

            d = Warm(out s);
            d.Feed(S(s++, X)); d.Feed(S(s++, X));
            s += 600;                                           // asleep for ten minutes
            for (int i = 0; i < 10; i++) d.Feed(S(s++, X));    // reconnecting after waking
            for (int i = 0; i < 3; i++) d.Feed(S(s++, 20));
            t.Equal(0, d.Finished.Count, "sleep and the reconnect after it are not drops");

            d = new DropDetector();
            d.StartGrace(T0);
            for (s = 0; s < 10; s++) d.Feed(S(s, X));
            for (; s < 70; s++) d.Feed(S(s, 20));
            t.Equal(0, d.Finished.Count, "no drop while the monitor starts");

            d = Warm(out s);
            for (int i = 0; i < 8; i++) d.Feed(S(s++, 400));
            t.Equal("slow", d.State, "eight seconds at 400 ms is a slow spell");
            for (int i = 0; i < 5; i++) d.Feed(S(s++, 20));
            var spell = d.Finished.Single();
            t.Equal(NetDrop.KindSlow, spell.Kind, "slow spell recorded");
            t.Equal(NetDrop.CauseUpstreamSlow, spell.Cause, "fast router: slow beyond it");
            t.Equal(400.0, spell.WorstMs, "worst time kept");

            d = Warm(out s);
            for (int i = 0; i < 8; i++) d.Feed(S(s++, 400, 300));
            for (int i = 0; i < 5; i++) d.Feed(S(s++, 20));
            t.Equal(NetDrop.CauseLocalSlow, d.Finished.Single().Cause, "slow router: local link");

            d = Warm(out s);
            d.Feed(S(s++, 20, dns: false)); d.Feed(S(s++, 20)); d.Feed(S(s++, 20, dns: false));
            t.Equal("dns", d.State, "two failed DNS tests in a row");
            d.Feed(S(s++, 20, dns: true));
            t.Equal(NetDrop.KindDns, d.Finished.Single().Kind, "DNS failure recorded");

            d = Warm(out s);
            for (int i = 0; i < 5; i++) d.Feed(S(s++, X));
            d.Stop(T0.AddSeconds(s));
            t.Check(d.Finished.Single().Note.Contains("monitoring stopped"), "open drop closed when stopping");
        }

        static LogEvent E(string log, string provider, int id, DateTime time, int level = 4, string message = "", string reason = null)
        {
            var e = new LogEvent { Log = log, Provider = provider, Id = id, Time = time, Level = level, Message = message };
            if (reason != null) e.Data["Reason"] = reason;
            return e;
        }

        static void Events(T t)
        {
            DateTime now = T0, from = now.AddDays(-7);
            var events = new List<LogEvent>();
            for (int i = 0; i < 6; i++) events.Add(E(NetEvents.WlanLog, NetEvents.WlanProvider, 8003, now.AddHours(-i * 5 - 1), reason: "The network is disconnected because the access point disconnected the PC."));
            events.Add(E(NetEvents.WlanLog, NetEvents.WlanProvider, 8003, now.AddHours(-50), reason: "The network is disconnected by the user."));
            events.Add(E("System", EventKnowledge.KernelPower, 42, now.AddHours(-60).AddSeconds(30)));
            events.Add(E(NetEvents.WlanLog, NetEvents.WlanProvider, 8003, now.AddHours(-60), reason: "The network is disconnected because the PC is going to sleep."));
            events.Add(E("System", "e2fnexpress", 27, now.AddHours(-2), 3, "Intel(R) Ethernet Controller I225-V\r\n Network link is disconnected."));
            events.Add(E("System", NetEvents.DnsClient, 1014, now.AddHours(-3), 3));
            events.Add(E("System", NetEvents.Tcpip, 4199, now.AddHours(-4), 2, "The system detected an address conflict for IP address 192.168.1.20"));
            var checks = NetEvents.Analyze(events.OrderBy(e => e.Time).ToList(), from, now, 7);
            var wifi = checks.First(c => c.Name == "Wi-Fi disconnects");
            t.Check(wifi.Summary.Contains("6 times"), "sleep and user disconnects left out (" + wifi.Summary + ")");
            t.Equal(CheckStatus.Warning, wifi.Status, "six drops in a week is worth a look");
            t.Check(wifi.Details.Any(x => x.Contains("access point disconnected")), "reason grouped");
            t.Check(checks.Any(c => c.Name == "Cable link lost"), "cable link loss found");
            t.Check(checks.Any(c => c.Name == "Address conflicts" && c.Status == CheckStatus.Warning), "IP conflict found");
            t.Equal(CheckStatus.Info, checks.First(c => c.Name == "Name lookup timeouts").Status, "a single DNS timeout is only information");
            t.Equal(CheckStatus.Good, NetEvents.Analyze(new List<LogEvent>(), from, now, 7).First(c => c.Name == "Name lookup timeouts").Status, "no events: good");
        }

        static void LogFiles(T t)
        {
            var now = DateTime.Now;
            var parsed = NetMonitorLog.ParseTime(NetMonitorLog.Stamp(new DateTime(2026, 11, 30, 21, 15, 7, 250)));
            t.Equal(new DateTime(2026, 11, 30, 21, 15, 7, 250), parsed, "time stamp round trip");

            string old = Environment.GetEnvironmentVariable("TWEAKBENCH_DATA");
            try
            {
                Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", Path.Combine(t.TempFolder(), "data"));
                var drops = NetMonitorReport.SampleDrops(now);
                NetMonitorLog.Append(NetMonitorLog.DropsFile, drops.Cast<object>());
                File.AppendAllText(NetMonitorLog.DropsFile, "{\"Kind\":\"dro");   // a half-written line
                var back = NetMonitorLog.ReadDrops(now.AddDays(-7));
                t.Equal(drops.Count, back.Count, "drops read back");
                t.Equal(drops[0].Start.ToString("o"), back[0].Start.ToString("o"), "start time kept");
                t.Equal(NetDrop.CausePc, back[0].Cause, "cause kept");
                t.Equal(2, NetMonitorLog.ReadDrops(now.AddHours(-4)).Count, "range filter");

                var minute = new NetMinute { Time = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0), Samples = 60, InternetOk = 58, InternetAvg = 21.5 };
                NetMonitorLog.Append(NetMonitorLog.MinutesFile(now), new object[] { minute });
                t.Equal(1, NetMonitorLog.ReadMinutes(now.AddHours(-1)).Count, "minutes read back");

                var report = NetMonitorReport.Build(back, NetMonitorLog.ReadMinutes(now.AddDays(-7)), now.AddDays(-7), now);
                t.Equal(CheckStatus.Problem, report.Checks[0].Status, "four drops is a problem");
                t.Check(back.Last().Activity != null && back.Last().Activity.Spike && back.Last().Activity.TopApps[0].Name == "Jancy", "activity before a drop survives the file");
                t.Check(report.Checks.Any(c => c.Name == "Drops after heavy network activity" && c.Advice.Any(a => a.Contains("tabs"))), "browser spike advice");
                t.Check(report.Checks.Any(c => c.Name == "This PC's Wi-Fi disconnected" && c.Advice.Any(a => a.Contains("Power Management"))), "Wi-Fi drop advice");
                t.Check(report.Checks.Any(c => c.Name == "Slow spells"), "slow spells reported");
                t.Check(report.Text("test").Contains("down for 1 minute"), "report text lists the drop");
                t.Equal(CheckStatus.Good, NetMonitorReport.Overview(new List<NetDrop>(), new List<NetMinute> { minute }, now.AddDays(-1), now).Status, "no drops: good");
            }
            finally { Environment.SetEnvironmentVariable("TWEAKBENCH_DATA", old); }
        }
    }
}
