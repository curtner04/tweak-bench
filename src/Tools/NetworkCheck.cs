using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace TweakBench.Tools
{
    /// <summary>Everything the network check measured, kept apart from the verdicts so the verdicts can be unit-tested.</summary>
    public sealed class NetMeasurements
    {
        public NetPath Path;
        public WifiInfo Wifi;
        public PingStats Router, Cloudflare, Google;
        public List<DnsResult> Dns = new List<DnsResult>();
        public string Web = "";            // ok, portal, fail ("" = not tested)
        public double WebMs = double.NaN;
        public string WebError;
        /// <summary>Adapter errors counted during the check (-1 = unknown).</summary>
        public long NewErrors = -1;
        /// <summary>The first routers on the way to the internet (null = not traced).</summary>
        public List<NetHop> Hops;
        /// <summary>The internet (WAN) address the first router says it holds (UPnP); null = unknown, with the reason in RouterWanError.</summary>
        public IPAddress RouterWan;
        public string RouterWanError;
        /// <summary>What the router and a provider gateway behind it said on their status pages (null = not read).</summary>
        public List<GatewayInfo> Gateways;
        /// <summary>The adapter's driver and power-saving settings (null = not read).</summary>
        public AdapterSettings Adapter;
    }

    /// <summary>
    /// "Check my network": tests each step of the way to the internet separately (this PC's adapter and Wi-Fi, the router, the internet,
    /// DNS and the web) so a problem can be pinned to one of them, reads Windows' network events, and says what to do. Read-only.
    /// </summary>
    public static class NetworkCheck
    {
        public const string Verdict = "Summary", Connection = "This PC's connection", WifiArea = "Wi-Fi", RouterArea = "Router",
            Internet = "Internet", DnsArea = "DNS", History = "Recent drops";

        public const int PingCount = 40, PingIntervalMs = 250;

        public static DiagReport Run(int logDays, Action<string, int> progress, CancellationToken ct, bool detailed = true)
        {
            var r = new DiagReport { Started = DateTime.Now };
            var watch = Stopwatch.StartNew();
            progress = progress ?? ((s, p) => { });
            var m = new NetMeasurements();

            progress("Finding the active connection", 2);
            m.Path = NetProbe.ActivePath();
            if (m.Path != null && m.Path.Wireless) m.Wifi = NetProbe.Wifi(m.Path.AdapterId, detailed);
            long errorsBefore = m.Path == null ? -1 : NetProbe.ErrorCount(m.Path.AdapterId);
            if (m.Path != null) m.Adapter = AdapterSettings.Read(m.Path.AdapterId);

            if (m.Path != null && !ct.IsCancellationRequested)
            {
                progress("Checking your connection and opening a test page…", 10);
                var router = Task.Run(() => NetProbe.PingSeries(m.Path.Gateway, "Router", PingCount, PingIntervalMs, 1000, ct));
                var cf = Task.Run(() => NetProbe.PingSeries(NetProbe.Cloudflare, "Cloudflare (1.1.1.1)", PingCount, PingIntervalMs, 1000, ct));
                var gg = Task.Run(() => NetProbe.PingSeries(NetProbe.Google, "Google (8.8.8.8)", PingCount, PingIntervalMs, 1000, ct));
                var dns = Task.Run(() => m.Path.Dns.Take(4).Select(s => NetProbe.QueryDns(s, NetProbe.DnsTestName, 3000)).ToList());
                var web = Task.Run(() => { double ms; string err; string res = NetProbe.WebTest(8000, out ms, out err, ct); m.WebMs = ms; m.WebError = err; return res; });
                var hops = Task.Run(() => detailed ? NetProbe.TraceHops(NetProbe.Cloudflare, 5, 3, ct) : null);
                var wan = Task.Run(() => { if (!detailed) return null; string err; var addr = NetProbe.RouterWanAddress(m.Path.Gateway, 2500, out err); m.RouterWanError = err; return addr; });
                Task.WaitAll(new Task[] { router, cf, gg, dns, web, hops, wan });
                m.Hops = hops.Result;
                m.RouterWan = wan.Result;
                if (detailed && !ct.IsCancellationRequested)
                {
                    progress("Reading the router's status pages", 70);
                    var targets = GatewayReader.Targets(m.Path, m.Hops);
                    var reads = targets.Select(t => Task.Run(() => GatewayReader.Read(t))).ToArray();
                    try { Task.WaitAll(reads, 20000); } catch (Exception) { }
                    m.Gateways = reads.Where(t => t.Status == TaskStatus.RanToCompletion).Select(t => t.Result).ToList();
                }
                m.Router = router.Result; m.Cloudflare = cf.Result; m.Google = gg.Result; m.Dns = dns.Result; m.Web = web.Result;
                if (m.Path.Wireless) m.Wifi = NetProbe.Wifi(m.Path.AdapterId, detailed) ?? m.Wifi;   // fresh signal after the pings
                long errorsAfter = NetProbe.ErrorCount(m.Path.AdapterId);
                if (errorsBefore >= 0 && errorsAfter >= 0) m.NewErrors = errorsAfter - errorsBefore;
            }
            r.Checks.AddRange(Judge(m));

            if (!ct.IsCancellationRequested)
            {
                progress("Looking for recent interruptions…", 80);
                DateTime now = DateTime.Now, from = now.AddDays(-logDays);
                try
                {
                    var events = NetEvents.Read(from, ct);
                    r.Checks.AddRange(NetEvents.Analyze(events, from, now, logDays));
                }
                catch (Exception ex) { r.Checks.Add(new DiagCheck(History, "Windows network events").Set(CheckStatus.Skipped, "Could not read them: " + ex.Message)); }
                NetMark fresh = null;
                try { fresh = NetFresh.Latest(NetMarks.Read(), now); } catch (Exception) { }
                DateTime start = NetFresh.Start(fresh, from);
                var drops = NetFresh.Drops(NetMonitorLog.ReadDrops(start), start);
                if (drops.Count > 0 || NetMonitorControl.IsRunning())
                {
                    var overview = NetMonitorReport.Overview(drops, NetFresh.Minutes(NetMonitorLog.ReadMinutes(start), start), start, now);
                    if (start > from) overview.Details.Insert(0, "Counting from your fresh start " + NetFresh.When(start) + ". Earlier drops are in the drop report (Show earlier drops).");
                    r.Checks.Add(overview);
                }
            }
            if (ct.IsCancellationRequested) r.Cancelled = true;
            progress("Done", 100);
            r.Took = watch.Elapsed;
            var order = r.Checks.Select(c => c.Area).Distinct().ToList();
            r.Checks = r.Checks.OrderBy(c => order.IndexOf(c.Area)).ThenBy(c => c.Status).ToList();
            if (!r.Cancelled) r.Guides = NetFixes.Suggest(r.Checks, m, m.Adapter, DateTime.Now);
            r.Network = NetworkSummary.Check(m, r);
            return r;
        }

        // ------------------------------------------------------------------ verdicts (pure)

        /// <summary>Turns measurements into checks. The first check is the overall verdict: where the trouble is, if anywhere.</summary>
        public static List<DiagCheck> Judge(NetMeasurements m)
        {
            var list = new List<DiagCheck>();
            if (m.Path == null)
            {
                list.Add(new DiagCheck(Verdict, "Where the trouble is").Set(CheckStatus.Problem, "This PC is not connected to any network."));
                list[0].Advice.Add("Check that Wi-Fi is on (and Airplane mode off) or that the network cable is plugged in at both ends, then run the check again.");
                return list;
            }

            var conn = ConnectionCheck(m);
            list.Add(conn);
            DiagCheck wifi = m.Path.Wireless ? WifiCheck(m.Wifi, m.Path) : null;
            if (wifi != null) list.Add(wifi);

            bool routerKnown = m.Router != null && m.Path.Gateway != null;
            bool routerSilent = routerKnown && m.Router.AllLost;
            bool internetUp = AnyAnswered(m.Cloudflare) || AnyAnswered(m.Google) || m.Web == "ok";
            var router = RouterCheck(m, internetUp);
            if (router != null) list.Add(router);
            var nat = NatCheck(m);
            if (nat != null) list.Add(nat);
            if (m.Gateways != null) list.AddRange(GatewayReader.Judge(m.Gateways, DateTime.Now));
            var internet = InternetCheck(m, internetUp);
            list.Add(internet);
            var dns = DnsCheck(m, internetUp);
            list.Add(dns);
            var web = WebCheck(m);
            if (web != null) list.Add(web);

            list.Insert(0, Overall(m, wifi, router, internet, dns, web, routerSilent, internetUp));
            return list;
        }

        static bool AnyAnswered(PingStats s) { return s != null && s.Sent > 0 && !s.AllLost; }

        static DiagCheck Overall(NetMeasurements m, DiagCheck wifi, DiagCheck router, DiagCheck internet, DiagCheck dns, DiagCheck web, bool routerSilent, bool internetUp)
        {
            var c = new DiagCheck(Verdict, "Where the trouble is");
            bool wifiBad = wifi != null && wifi.Status <= CheckStatus.Warning;
            bool routerBad = router != null && router.Status <= CheckStatus.Warning;
            bool netBad = internet.Status <= CheckStatus.Warning;
            bool dnsBad = dns.Status <= CheckStatus.Warning;

            if (m.Web == "portal" && web != null) return c.Set(web.Status, web.Summary);
            if (!internetUp && routerSilent)
            {
                c.Set(CheckStatus.Problem, m.Path.Wireless ? "This PC is on Wi-Fi but cannot reach the router or test sites in this check." : "This PC cannot reach the router or test sites in this check.");
                c.Advice.Add("Check another device on the same network before changing settings. Some networks block these tests.");
                return c;
            }
            if (!internetUp)
            {
                c.Set(CheckStatus.Problem, m.Path.Gateway != null && AnyAnswered(m.Router)
                    ? "The router answered. The test sites did not respond. A modem or provider problem is possible."
                    : "The internet tests did not get a response.");
                c.Advice.Add("Look at the modem's lights, restart the modem and router, and check your provider's status page. If it keeps happening, turn on the drop monitor so you have times to give the provider.");
                return c;
            }
            if (routerBad && router.Status == CheckStatus.Problem)
            {
                c.Set(CheckStatus.Problem, m.Path.Wireless ? "The link between this PC and the router is unreliable (Wi-Fi), which affects everything beyond it." : "The link between this PC and the router is unreliable.");
                c.Advice.AddRange(router.Advice.Take(1));
                return c;
            }
            if (netBad && !routerBad)
            {
                c.Set(internet.Status, "The internet tests showed delays or losses. The trouble may be beyond the router.");
                c.Advice.Add("This is usually busy or failing equipment at the provider, or other devices filling your connection (uploads, cloud backup, game downloads). Check at a quiet time, and turn on the drop monitor to record when it happens.");
                return c;
            }
            if (wifiBad || routerBad)
            {
                c.Set(CheckStatus.Warning, "The internet works, but the " + (m.Path.Wireless ? "Wi-Fi link" : "link to the router") + " is the weakest part of the connection.");
                return c;
            }
            if (dnsBad)
            {
                c.Set(dns.Status, "Direct name lookups (DNS) were slow or incomplete. Browsers can use a different service.");
                c.Advice.Add("Switch DNS to Cloudflare or Google on the Network page (it can be undone).");
                return c;
            }
            if (web != null && web.Status <= CheckStatus.Warning)
            {
                c.Set(web.Status, web.Summary);
                return c;
            }
            if (internet.Status == CheckStatus.Skipped || web == null)
                return c.Set(CheckStatus.Info, "Only part of the connection could be tested.");
            c.Set(CheckStatus.Good, "The internet responded during this check.");
            c.Details.Add("Short drops can still happen between checks. If you notice them, turn on the drop monitor below.");
            return c;
        }

        static DiagCheck ConnectionCheck(NetMeasurements m)
        {
            var p = m.Path;
            var c = new DiagCheck(Connection, p.Kind + ": " + p.Name).Set(CheckStatus.Good, "Connected at " + p.SpeedText + ".");
            c.Details.Add(p.Description);
            if (p.Gateway != null) c.Details.Add("Router: " + p.Gateway);
            if (p.Dns.Count > 0) c.Details.Add("DNS servers: " + string.Join(", ", p.Dns.Select(d => d.ToString())));
            if (p.LooksLikeVpn)
            {
                c.Set(CheckStatus.Info, "Connected through a VPN (" + p.SpeedText + "). The results below measure the path through the VPN.");
                c.Advice.Add("To test your own connection, disconnect the VPN and run the check again.");
            }
            else if (p.OtherAdapters.Any(a => NetProbe.IsVpnName(a)))
                c.Details.Add("A VPN adapter is also connected: " + string.Join("; ", p.OtherAdapters.Where(NetProbe.IsVpnName)));
            if (p.OtherAdapters.Count > 0 && !p.OtherAdapters.All(NetProbe.IsVpnName))
                c.Details.Add("Also connected: " + string.Join("; ", p.OtherAdapters.Where(a => !NetProbe.IsVpnName(a))) + ". Windows uses " + p.Name + " for the internet.");
            if (p.Ethernet && p.SpeedBps > 0 && p.SpeedBps <= 100000000)
            {
                c.Set(CheckStatus.Warning, "The cable connection runs at only " + p.SpeedText + ".");
                c.Advice.Add("Almost every network port today runs at 1 Gbps or more. 100 Mbps usually means a damaged or old cable (or one with only 4 of its 8 wires), a loose plug, or an old switch. Try another cable (Cat 5e or better) and another router port.");
            }
            if (m.NewErrors > 0)
            {
                c.Set(CheckStatus.Warning, c.Status == CheckStatus.Warning ? c.Summary : "The adapter counted " + m.NewErrors + " damaged or dropped packets during the test.");
                c.Details.Add(m.NewErrors + " packet errors or discards during the test");
                c.Advice.Add(p.Wireless ? "Errors on Wi-Fi usually come from interference or a weak signal." : "Errors on a cable connection usually mean a bad cable or port. Try another cable and another router port.");
            }
            return c;
        }

        public static DiagCheck WifiCheck(WifiInfo w, NetPath p)
        {
            var c = new DiagCheck(WifiArea, "Wi-Fi signal");
            if (w == null) return c.Set(CheckStatus.Skipped, "Windows did not report Wi-Fi details for this adapter.");
            if (w.NeedsLocation)
            {
                c.Set(CheckStatus.Skipped, "Windows only shares Wi-Fi signal details with apps allowed to use your location.");
                c.Advice.Add("To include them: Settings > Privacy & security > Location: turn on Location services and \"Let desktop apps access your location\". Tweak Bench does not use your location.");
                return c;
            }
            if (!w.Connected) return c.Set(CheckStatus.Warning, "The Wi-Fi adapter reports no connection at the moment.");

            string band = w.Band;
            c.Name = "Wi-Fi: " + (w.Ssid.Length > 0 ? w.Ssid : w.Profile);
            int dbm = w.Dbm;
            if (dbm == 0) return c.Set(CheckStatus.Skipped, "Windows did not report the Wi-Fi signal strength.");
            string strength = dbm >= -60 ? "strong" : dbm >= -67 ? "good" : dbm >= -75 ? "fair" : "weak";
            c.Set(dbm >= -67 ? CheckStatus.Good : dbm >= -75 ? CheckStatus.Warning : CheckStatus.Problem,
                "Signal " + strength + " (" + w.Quality + "%, " + dbm + " dBm)" + (band.Length > 0 ? " on " + band : "") + (w.Channel > 0 ? ", channel " + w.Channel : "") + ".");
            if (w.Phy.Length > 0) c.Details.Add("Standard: " + w.Phy);
            if (w.RxMbps > 0) c.Details.Add("Link rate: " + w.RxMbps.ToString("0", CultureInfo.InvariantCulture) + " Mbps down / " + w.TxMbps.ToString("0", CultureInfo.InvariantCulture) + " Mbps up");
            if (w.SameChannel >= 0) c.Details.Add(w.SameChannel + " other access point(s) heard on the same channel");
            if (dbm < -67)
            {
                c.Advice.Add("Move closer to the router or remove what is in between (walls, floors, metal, aquariums). A mesh point or a cable gives the biggest improvement for a desktop PC.");
                if (dbm < -75) c.Advice.Add("At this strength Wi-Fi drops and slow spells are expected. Check the signal again from where the PC normally sits.");
            }
            if (band == "2.4 GHz")
            {
                if (w.OtherBandAvailable)
                    c.Advice.Add("Your router also offers this network on 5 GHz. 5 GHz is faster and much less crowded; it reaches less far, so it suits a PC in the same or next room.");
                else if (w.Phy.Contains("ac") || w.Phy.Contains("ax") || w.Phy.Contains("be") || (w.SameChannel >= 0 && w.SameChannel >= 4))
                    c.Advice.Add("2.4 GHz is the crowded, slower band. If your router has 5 GHz, connect to that network instead (often the same name with \"5G\" added).");
            }
            if (w.SameChannel >= 6 && band == "2.4 GHz")
            {
                if (c.Status == CheckStatus.Good) c.Set(CheckStatus.Warning, c.Summary);
                c.Advice.Add("Many networks share your channel. In the router's settings choose channel 1, 6 or 11 (whichever neighbours use least), or use 5 GHz.");
            }
            if (w.RxMbps > 0 && w.RxMbps < 30 && dbm >= -67)
            {
                if (c.Status == CheckStatus.Good) c.Set(CheckStatus.Warning, c.Summary);
                c.Advice.Add("The link rate is low for this signal strength, which points to interference or an old Wi-Fi standard. Updating the Wi-Fi driver from the PC or adapter maker can help.");
            }
            return c;
        }

        internal static DiagCheck RouterCheck(NetMeasurements m, bool internetUp)
        {
            var s = m.Router;
            if (s == null || s.Sent == 0 || m.Path.Gateway == null) return null;
            var c = new DiagCheck(RouterArea, "Router (" + m.Path.Gateway + ")");
            Describe(c, s);
            if (s.AllLost)
            {
                if (internetUp) return c.Set(CheckStatus.Info, "The router does not answer pings, but the internet works through it. Some routers ignore pings, so this is not a fault.");
                c.Set(CheckStatus.Problem, "The router did not answer.");
                return c;
            }
            bool wifi = m.Path.Wireless;
            double lossWarn = wifi ? 2 : 0.1, lossBad = wifi ? 10 : 3, medianWarn = wifi ? 15 : 3, p95Warn = wifi ? 60 : 15;
            if (s.LossPct >= lossBad) c.Set(CheckStatus.Problem, Pct(s.LossPct) + " of pings to the router were lost.");
            else if (s.LossPct >= lossWarn) c.Set(CheckStatus.Warning, Pct(s.LossPct) + " of pings to the router were lost.");
            else if (s.Median > medianWarn) c.Set(CheckStatus.Warning, "The router answers slowly (" + NetProbe.Ms(s.Median) + " typical; under " + (wifi ? "5" : "1") + " ms is normal).");
            else if (s.P95 > p95Warn || s.Spikes >= 3) c.Set(CheckStatus.Warning, "The router answers quickly most of the time, with slow spikes up to " + NetProbe.Ms(s.Max) + ".");
            else c.Set(CheckStatus.Good, "Answers reliably in " + NetProbe.Ms(s.Median) + ".");
            if (c.Status <= CheckStatus.Warning)
            {
                if (wifi) c.Advice.Add("Losses and spikes this close to home are almost always Wi-Fi: signal strength, interference or the Wi-Fi adapter's power saving. Try closer to the router, on 5 GHz, or with a cable to confirm.");
                else c.Advice.Add("A cable link to the router should never lose packets. Try another cable and router port, and restart the router.");
            }
            return c;
        }

        /// <summary>
        /// Double NAT: two routers in the home that both translate addresses (typically the provider's modem-router plus your own router).
        /// Seen as two or more private-address hops (10/8, 172.16/12, 192.168/16) that answer as fast as a device in the home.
        /// </summary>
        public static DiagCheck NatCheck(NetMeasurements m)
        {
            var hops = m.Hops;
            if (hops == null || hops.Count == 0 || m.Path == null) return null;
            var c = new DiagCheck(RouterArea, "Routers between this PC and the internet");
            foreach (var h in hops)
                c.Details.Add("Hop " + h.Ttl + ": " + (h.Address == null ? "no answer" : h.Address + " (" + AddressKind(h.Address) + "), " + NetProbe.Ms(h.Median)));
            if (m.RouterWan != null) c.Details.Add("Your router's internet address (it says so over UPnP): " + m.RouterWan + " (" + AddressKind(m.RouterWan) + ")");
            else if (!string.IsNullOrEmpty(m.RouterWanError)) c.Details.Add("Your router did not say which internet address it holds: " + m.RouterWanError + ".");
            bool wanPrivate = m.RouterWan != null && NetProbe.IsPrivate(m.RouterWan);
            bool wanPublic = m.RouterWan != null && !NetProbe.IsPrivate(m.RouterWan) && !NetProbe.IsCarrierNat(m.RouterWan);
            if (hops.All(h => h.Address == null) && !wanPrivate) return c.Set(CheckStatus.Skipped, "The routers on the way did not answer, so double NAT could not be checked.");

            var first = hops[0];
            if (first.Address != null && !NetProbe.IsPrivate(first.Address) && !NetProbe.IsCarrierNat(first.Address))
                return c.Set(CheckStatus.Good, "No router in your home translates addresses for this PC: the first router has a public address.");

            // A device in the home answers within a few ms of the first router; the provider's network is further away.
            double near = first.Address != null && !double.IsNaN(first.Median) ? first.Median : 2;
            double limit = Math.Max(m.Path.Wireless ? 15 : 6, near + (m.Path.Wireless ? 10 : 4));
            var local = new List<NetHop>();
            foreach (var h in hops)
            {
                if (h.Address == null || !NetProbe.IsPrivate(h.Address) || h.Median > limit) break;
                bool homeLike = h.Ttl == 1 || h.Address.ToString().StartsWith("192.168.") || h.Median <= near + 2;
                if (!homeLike) break;
                local.Add(h);
            }
            if (wanPublic && local.Count >= 2)
            {
                // A provider's gateway in IP passthrough still forwards (and shows up as a hop), but no longer translates addresses.
                return c.Set(CheckStatus.Good, "No double NAT: your router holds the public address " + m.RouterWan + ". " + local[1].Address + " is the provider's gateway passing traffic through (IP passthrough or bridge mode).");
            }
            if (local.Count >= 2 || wanPrivate)
            {
                if (wanPrivate)
                    c.Set(CheckStatus.Warning, "Double NAT: your router's own internet address is private (" + m.RouterWan + "), so another router in front of it translates addresses too.");
                else
                {
                    c.Set(CheckStatus.Warning, "Probably double NAT: " + local.Count + " routers in your home answer like local devices (" + string.Join(", then ", local.Select(h => h.Address.ToString())) + ").");
                    c.Advice.Add("If the provider's gateway is already in IP passthrough or bridge mode, it can still show up as a hop. Look at your router's internet (WAN) address in its app or settings: a public address means there is no double NAT. Turning on UPnP in the router lets this check read it.");
                }
                c.Advice.Add("Each router keeps its own table of open connections, so every connection is tracked twice and either table can overflow when many open at once (lots of browser tabs, downloads, games), which drops connections. Double NAT also breaks port forwarding and UPnP, and games report a strict or moderate NAT.");
                c.Advice.Add("Fix it by letting only one device route: put the provider's modem or gateway in bridge mode (some gateways call it IP passthrough), so your own router gets the public address. Or, to keep the provider's gateway as the router, switch your own router to access point mode.");
                c.Advice.Add("Afterwards, run this check again. Your router's internet address should then be public; the provider's gateway may still show up as hop 2 in passthrough mode, which is fine.");
                return c;
            }
            var cgnat = hops.FirstOrDefault(h => h.Address != null && NetProbe.IsCarrierNat(h.Address));
            if (cgnat != null)
            {
                c.Set(CheckStatus.Info, "One router in your home. Your provider shares one public address among many customers (carrier-grade NAT, " + cgnat.Address + ").");
                c.Advice.Add("Carrier-grade NAT does not cause drops by itself, but port forwarding and hosting game servers will not work. Providers can often give you a public address on request.");
                return c;
            }
            var second = hops.Count > 1 ? hops[1] : null;
            if (second == null || second.Address == null)
            {
                c.Set(CheckStatus.Good, "One router found in your home. The next hop did not answer, so a second router cannot be ruled out completely.");
                return c;
            }
            c.Set(CheckStatus.Good, "One router in your home translates addresses (no double NAT).");
            if (NetProbe.IsPrivate(second.Address)) c.Details.Add("Hop 2 has a private address but answers like the provider's network, not like a device in your home.");
            return c;
        }

        static string AddressKind(IPAddress a)
        {
            return NetProbe.IsPrivate(a) ? "private" : NetProbe.IsCarrierNat(a) ? "provider's shared address" : "public";
        }

        internal static DiagCheck InternetCheck(NetMeasurements m, bool internetUp)
        {
            var c = new DiagCheck(Internet, "Internet");
            var both = new[] { m.Cloudflare, m.Google }.Where(x => x != null && x.Sent > 0).ToList();
            foreach (var s in both)
                c.Details.Add(s.Label + ": " + (s.AllLost ? "no answer" : NetProbe.Ms(s.Median) + " typical, " + NetProbe.Ms(s.P95) + " slowest 5%, jitter " + NetProbe.Ms(s.Jitter) + ", " + Pct(s.LossPct) + " lost"));
            if (both.Count == 0) return c.Set(CheckStatus.Skipped, "Not tested.");
            if (!internetUp) return c.Set(CheckStatus.Problem, "Nothing on the internet answered.");
            // The better of the two: one service can be slow or filter pings without it being your connection's fault.
            var best = both.Where(s => !s.AllLost).OrderBy(s => s.LossPct).ThenBy(s => s.Median).FirstOrDefault();
            if (best == null) return c.Set(CheckStatus.Skipped, "The web test worked, but neither timing service answered. This network may filter pings.");
            double routerMedian = m.Router != null && !m.Router.AllLost ? m.Router.Median : 0;
            if (best.LossPct >= 5) c.Set(CheckStatus.Problem, Pct(best.LossPct) + " of pings to the internet were lost.");
            else if (best.LossPct >= 1) c.Set(CheckStatus.Warning, Pct(best.LossPct) + " of pings to the internet were lost.");
            else if (best.Median >= 150) c.Set(CheckStatus.Problem, "The internet answers very slowly (" + NetProbe.Ms(best.Median) + " typical).");
            else if (best.Median >= 80) c.Set(CheckStatus.Warning, "The internet answers slowly (" + NetProbe.Ms(best.Median) + " typical; 10-40 ms is usual on cable or fibre).");
            else if (best.Jitter >= 20 || best.P95 - best.Median >= 100) c.Set(CheckStatus.Warning, "Response times jump around (jitter " + NetProbe.Ms(best.Jitter) + ", slowest " + NetProbe.Ms(best.Max) + "), which shows as lag in games and calls.");
            else c.Set(CheckStatus.Good, "Answers reliably in " + NetProbe.Ms(best.Median) + ".");
            if (routerMedian > 0 && c.Status <= CheckStatus.Warning)
                c.Details.Add("Of the typical " + NetProbe.Ms(best.Median) + ", about " + NetProbe.Ms(routerMedian) + " is the link to the router.");
            if (c.Status <= CheckStatus.Warning && best.Jitter >= 20)
                c.Advice.Add("Jitter that appears only while something downloads or uploads is \"bufferbloat\". Many routers fix it with a setting called SQM, Smart Queue or QoS.");
            return c;
        }

        internal static DiagCheck DnsCheck(NetMeasurements m, bool internetUp)
        {
            var c = new DiagCheck(DnsArea, "Name lookups (DNS)");
            if (m.Dns.Count == 0) return c.Set(CheckStatus.Warning, "No DNS servers are set for this connection.");
            foreach (var d in m.Dns) c.Details.Add(d.Server + ": " + (d.Answered ? NetProbe.Ms(d.Ms) : "failed (" + d.Error + ")") + Owner(d.Server, m.Path));
            var ok = m.Dns.Where(d => d.Answered).ToList();
            if (ok.Count == 0)
            {
                c.Set(internetUp ? CheckStatus.Problem : CheckStatus.Warning, internetUp ? "No DNS server answered the direct test. Browsers may use another service." : "None of the DNS servers answered (expected while the internet is down).");
                if (internetUp) c.Advice.Add("Switch DNS to Cloudflare or Google on the Network page (it can be undone). If the DNS server is your router, restarting the router often fixes it.");
                return c;
            }
            double fastest = ok.Min(d => d.Ms);
            if (ok.Count < m.Dns.Count) c.Set(CheckStatus.Warning, "One of your DNS servers did not answer; Windows falls back to the next one after a delay.");
            else if (fastest >= 150) c.Set(CheckStatus.Warning, "Name lookups are slow (" + NetProbe.Ms(fastest) + "). Every new website waits this long before it starts loading.");
            else c.Set(CheckStatus.Good, "Answers in " + NetProbe.Ms(fastest) + ".");
            if (c.Status == CheckStatus.Warning) c.Advice.Add("A faster public DNS (Cloudflare, Google or Quad9) can be chosen on the Network page, with undo.");
            return c;
        }

        static string Owner(string server, NetPath p)
        {
            if (p != null && p.Gateway != null && server == p.Gateway.ToString()) return " (your router)";
            switch (server)
            {
                case "1.1.1.1": case "1.0.0.1": case "1.1.1.2": case "1.0.0.2": return " (Cloudflare)";
                case "8.8.8.8": case "8.8.4.4": return " (Google)";
                case "9.9.9.9": case "149.112.112.112": return " (Quad9)";
                default: return "";
            }
        }

        static DiagCheck WebCheck(NetMeasurements m)
        {
            if (string.IsNullOrEmpty(m.Web)) return null;
            var c = new DiagCheck(Internet, "Windows' connection test page");
            if (m.Web == "ok") return c.Set(CheckStatus.Good, "Loaded normally in " + NetProbe.Ms(m.WebMs) + ".");
            if (m.Web == "portal")
            {
                c.Set(CheckStatus.Warning, "Something other than the real test page answered (" + m.WebError + "): a sign-in page (hotel, café, guest Wi-Fi), a filtering proxy or security software.");
                c.Advice.Add("Open a browser and look for a sign-in page. On a home network, check the router's parental controls or security software that filters web traffic.");
                return c;
            }
            return c.Set(CheckStatus.Warning, "The test page did not load (" + m.WebError + ").");
        }

        static void Describe(DiagCheck c, PingStats s)
        {
            if (s.Sent == 0) return;
            c.Details.Add(s.Sent + " pings: " + (s.AllLost ? "no answer" : NetProbe.Ms(s.Median) + " typical, " + NetProbe.Ms(s.P95) + " slowest 5%, " + NetProbe.Ms(s.Max) + " worst, jitter " + NetProbe.Ms(s.Jitter) + ", " + Pct(s.LossPct) + " lost"));
        }

        static string Pct(double v) { return v.ToString(v > 0 && v < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%"; }

        /// <summary>A realistic report for screenshots and the demo.</summary>
        public static DiagReport Sample(DateTime now)
        {
            var m = new NetMeasurements
            {
                Path = new NetPath { Name = "Wi-Fi", Description = "Intel(R) Wi-Fi 6E AX211 160MHz", Up = true, Wireless = true, SpeedBps = 286800000, Gateway = IPAddress.Parse("192.168.1.1"), Dns = { IPAddress.Parse("192.168.1.1") } },
                Wifi = new WifiInfo { Connected = true, Ssid = "Home", Quality = 48, Rssi = -76, Channel = 6, FrequencyMhz = 2437, Phy = "Wi-Fi 6 (802.11ax)", RxMbps = 72, TxMbps = 58, SameChannel = 7, OtherBandAvailable = true },
                Router = Series("Router", 40, 3, new double[] { 3, 4, 2, 41, 3, 5, 120, 3, 4, 3, 6, 3, 2, 3, 88, 4, 3, 3, 5, 3 }),
                Cloudflare = Series("Cloudflare (1.1.1.1)", 40, 3, new double[] { 18, 19, 22, 61, 18, 20, 140, 19, 18, 21, 22, 18, 19, 18, 104, 20, 19, 18, 21, 19 }),
                Google = Series("Google (8.8.8.8)", 40, 3, new double[] { 21, 22, 23, 66, 21, 22, 151, 21, 22, 24, 22, 21, 22, 21, 99, 22, 21, 21, 23, 22 }),
                Dns = { new DnsResult { Server = "192.168.1.1", Answered = true, Rcode = 0, Ms = 24 } },
                Web = "ok", WebMs = 64, NewErrors = 0,
                Hops = new List<NetHop>
                {
                    new NetHop { Ttl = 1, Address = IPAddress.Parse("192.168.1.1"), Times = { 3, 4, 3 } },
                    new NetHop { Ttl = 2, Address = IPAddress.Parse("192.168.0.1"), Times = { 4, 5, 4 } },
                    new NetHop { Ttl = 3, Address = IPAddress.Parse("203.0.113.1"), Times = { 15, 16, 15 } },
                },
                RouterWan = IPAddress.Parse("192.168.0.23"),
                Gateways = new List<GatewayInfo>
                {
                    new GatewayInfo { Address = IPAddress.Parse("192.168.1.1"), Title = "Deco", PagesRead = { "/" } },
                    new GatewayInfo
                    {
                        Address = IPAddress.Parse("192.168.0.1"), Reader = "att", Manufacturer = "HUMAX", Model = "BGW320-505", Firmware = "6.30.5", Uptime = "0 days 03:12:40",
                        NatUsed = 7311, NatMax = 8192, NatByHost = { new KeyValuePair<string, int>("192.168.0.23", 7280) }, PagesRead = { "/", "/cgi-bin/sysinfo.ha", "/cgi-bin/nattable.ha", "/cgi-bin/logs.ha" },
                        Events =
                        {
                            new GatewayEvent { When = "2026-11-30 21:04:11", Text = "Broadband link down", Kind = "line" },
                            new GatewayEvent { When = "2026-11-30 21:04:52", Text = "Broadband link up", Kind = "line" },
                            new GatewayEvent { When = "2026-12-01 08:15:02", Text = "System reboot (power on)", Kind = "restart" },
                        },
                    },
                },
            };
            var r = new DiagReport { Started = now.AddMinutes(-1), Took = TimeSpan.FromSeconds(14) };
            r.Checks.AddRange(Judge(m));
            var drops = new DiagCheck(History, "Wi-Fi disconnects").Set(CheckStatus.Warning, "Windows lost the Wi-Fi connection 9 times in the last 7 days (not counting sleep and shutdown).");
            drops.Details.Add("Most recent: " + now.AddHours(-3).ToString("g", CultureInfo.CurrentCulture) + " (the access point disconnected the PC)");
            drops.Advice.Add("With a weak signal, drops are expected. Otherwise update the Wi-Fi driver and, in Device Manager, untick \"Allow the computer to turn off this device to save power\" for the Wi-Fi adapter.");
            r.Checks.Add(drops);
            r.Checks.Add(new DiagCheck(History, "Name lookup timeouts").Set(CheckStatus.Good, "None in the last 7 days."));
            r.Checks.Add(NetMonitorReport.Overview(NetMonitorReport.SampleDrops(now), new List<NetMinute>(), now.AddDays(-7), now));
            var order = r.Checks.Select(c => c.Area).Distinct().ToList();
            r.Checks = r.Checks.OrderBy(c => order.IndexOf(c.Area)).ThenBy(c => c.Status).ToList();
            m.Adapter = new AdapterSettings { Description = "Intel(R) Wi-Fi 6E AX211 160MHz", DriverVersion = "22.110.1.1", DriverProvider = "Intel", DriverDate = now.AddYears(-3), WindowsMayTurnOff = true };
            r.Guides = NetFixes.Suggest(r.Checks, m, m.Adapter, now);
            r.Network = NetworkSummary.Check(m, r);
            return r;
        }

        static PingStats Series(string label, int sent, int lost, double[] times)
        {
            var s = new PingStats { Label = label, Sent = sent, Lost = lost };
            for (int i = 0; s.Times.Count < sent - lost; i++) s.Times.Add(times[i % times.Length]);
            return s;
        }
    }

    /// <summary>Windows' own record of network trouble: Wi-Fi and network disconnects, DHCP and DNS failures, IP conflicts, cable link loss.</summary>
    public static class NetEvents
    {
        public const string WlanLog = "Microsoft-Windows-WLAN-AutoConfig/Operational", ProfileLog = "Microsoft-Windows-NetworkProfile/Operational";
        public const string WlanProvider = "Microsoft-Windows-WLAN-AutoConfig", ProfileProvider = "Microsoft-Windows-NetworkProfile",
            DnsClient = "Microsoft-Windows-DNS-Client", Tcpip = "Tcpip", Dhcp = "Microsoft-Windows-Dhcp-Client", Ndis = "NDIS";

        /// <summary>Reads the network events and the sleep/shutdown markers needed to leave out expected disconnects.</summary>
        public static List<LogEvent> Read(DateTime sinceLocal, CancellationToken ct)
        {
            var list = new List<LogEvent>();
            string time = "TimeCreated[@SystemTime>='" + sinceLocal.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + "']";
            ReadLog(list, WlanLog, "*[System[" + time + " and (EventID=8001 or EventID=8003)]]", 4000, ct);
            ReadLog(list, ProfileLog, "*[System[" + time + " and (EventID=10000 or EventID=10001)]]", 4000, ct);
            ReadLog(list, "System", "*[System[" + time + " and ("
                + "(Provider[@Name='" + EventKnowledge.KernelPower + "'] and (EventID=42 or EventID=107))"
                + " or (Provider[@Name='" + EventKnowledge.KernelGeneral + "'] and (EventID=12 or EventID=13))"
                + " or (Provider[@Name='" + DnsClient + "'] and EventID=1014)"
                + " or (Provider[@Name='" + Tcpip + "'] and EventID=4199)"
                + " or (Provider[@Name='" + Dhcp + "'] and EventID=1001)"
                + " or (Provider[@Name='" + Ndis + "'] and EventID=10400)"
                + " or ((Level=2 or Level=3) and EventID=27)"
                + ")]]", 6000, ct);
            return list.OrderBy(e => e.Time).ToList();
        }

        static void ReadLog(List<LogEvent> into, string log, string query, int max, CancellationToken ct)
        {
            try
            {
                using (var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true }))
                {
                    EventRecord record;
                    int n = 0;
                    while (n < max && !ct.IsCancellationRequested && (record = reader.ReadEvent()) != null)
                        using (record)
                        {
                            var e = EventLogSource.Copy(record, log, true);
                            if (e != null) { into.Add(e); n++; }
                        }
                }
            }
            catch (Exception) { /* a missing or unreadable log just adds nothing */ }
        }

        static bool IsSleepOrShutdown(LogEvent e) { return e.Is(EventKnowledge.KernelPower, 42) || e.Is(EventKnowledge.KernelGeneral, 13); }
        static bool IsWakeOrStart(LogEvent e) { return e.Is(EventKnowledge.KernelPower, 107) || e.Is(EventKnowledge.KernelGeneral, 12); }

        /// <summary>True when a disconnect is explained by the PC going to sleep, shutting down or just starting.</summary>
        public static bool Expected(LogEvent d, List<LogEvent> markers)
        {
            return markers.Any(mk => (IsSleepOrShutdown(mk) && mk.Time >= d.Time.AddSeconds(-10) && mk.Time <= d.Time.AddMinutes(2))
                || (IsWakeOrStart(mk) && d.Time >= mk.Time && d.Time <= mk.Time.AddMinutes(2)));
        }

        /// <summary>A cable connection that lost its link (network drivers write event 27 "Network link is disconnected").</summary>
        public static bool IsLinkDown(LogEvent e)
        {
            if (e.Id != 27 || e.Log != "System") return false;
            string m = (e.Message ?? "").ToLowerInvariant();
            return m.Contains("link is disconnected") || m.Contains("link has been lost") || m.Contains("link down") || m.Contains("network link");
        }

        public static List<DiagCheck> Analyze(List<LogEvent> events, DateTime from, DateTime to, int days)
        {
            var list = new List<DiagCheck>();
            string span = "in the last " + (days == 1 ? "24 hours" : days + " days");
            var markers = events.Where(e => IsSleepOrShutdown(e) || IsWakeOrStart(e)).ToList();
            var inRange = events.Where(e => e.Time >= from && e.Time <= to).ToList();

            var wifiDrops = inRange.Where(e => e.Is(WlanProvider, 8003) && !Expected(e, markers) && !ByUser(e)).ToList();
            var netDrops = inRange.Where(e => e.Is(ProfileProvider, 10001) && !Expected(e, markers)).ToList();
            var linkDown = inRange.Where(e => IsLinkDown(e) && !Expected(e, markers)).ToList();
            var resets = inRange.Where(e => e.Is(Ndis, 10400)).ToList();
            var dnsTimeouts = inRange.Where(e => e.Is(DnsClient, 1014)).ToList();
            var conflicts = inRange.Where(e => e.Is(Tcpip, 4199)).ToList();
            var dhcp = inRange.Where(e => e.Is(Dhcp, 1001)).ToList();

            if (wifiDrops.Count > 0 || inRange.Any(e => e.Is(WlanProvider)))
            {
                var c = new DiagCheck(NetworkCheck.History, "Wi-Fi disconnects");
                if (wifiDrops.Count == 0) c.Set(CheckStatus.Good, "None " + span + " apart from sleep, shutdown and your own disconnects.");
                else
                {
                    c.Set(wifiDrops.Count >= 5 ? CheckStatus.Warning : CheckStatus.Info, "Windows lost the Wi-Fi connection " + Times(wifiDrops.Count) + " " + span + " (not counting sleep and shutdown).");
                    foreach (var g in wifiDrops.GroupBy(Reason).OrderByDescending(g => g.Count()).Take(4))
                        c.Details.Add(Times(g.Count()) + ": " + g.Key);
                    c.Details.Add("Most recent: " + wifiDrops.Last().Time.ToString("g", CultureInfo.CurrentCulture));
                    c.Advice.Add("With a weak signal, drops are expected. Otherwise update the Wi-Fi driver from the PC or adapter maker and, in Device Manager, untick \"Allow the computer to turn off this device to save power\" for the Wi-Fi adapter.");
                }
                list.Add(c);
            }
            if (linkDown.Count > 0)
            {
                var c = new DiagCheck(NetworkCheck.History, "Cable link lost").Set(linkDown.Count >= 3 ? CheckStatus.Warning : CheckStatus.Info,
                    "The network adapter reported its cable link going down " + Times(linkDown.Count) + " " + span + ".");
                c.Details.Add("Most recent: " + linkDown.Last().Time.ToString("g", CultureInfo.CurrentCulture) + " (" + linkDown.Last().Provider + ")");
                c.Advice.Add("A link that drops while the PC is in use is a cable, plug, port or driver problem. Try another cable and router port, and install the latest network driver from the motherboard or PC maker.");
                if (linkDown.Any(e => e.Provider.StartsWith("e2f", StringComparison.OrdinalIgnoreCase)))
                    c.Advice.Add("Intel 2.5 Gbps adapters (I225-V, I226-V) are known for link drops. Install Intel's latest driver and, if it continues, try turning off Energy-Efficient Ethernet in the adapter's Advanced properties.");
                list.Add(c);
            }
            if (resets.Count > 0)
            {
                var c = new DiagCheck(NetworkCheck.History, "Network adapter resets").Set(CheckStatus.Warning, "Windows had to reset a network adapter that stopped responding " + Times(resets.Count) + " " + span + ".");
                c.Advice.Add("This points to the adapter's driver. Install the latest one from the PC or motherboard maker's website (not only Windows Update).");
                list.Add(c);
            }
            if (wifiDrops.Count == 0 && linkDown.Count == 0 && netDrops.Count >= 3)
            {
                var c = new DiagCheck(NetworkCheck.History, "Network disconnects").Set(netDrops.Count >= 5 ? CheckStatus.Warning : CheckStatus.Info,
                    "Windows saw the network disconnect " + Times(netDrops.Count) + " " + span + " (not counting sleep and shutdown).");
                c.Details.Add("Most recent: " + netDrops.Last().Time.ToString("g", CultureInfo.CurrentCulture));
                list.Add(c);
            }
            var dnsCheck = new DiagCheck(NetworkCheck.History, "Name lookup timeouts");
            if (dnsTimeouts.Count == 0) dnsCheck.Set(CheckStatus.Good, "None " + span + ".");
            else
            {
                // Timeouts cluster around drops; spread over many hours they point at the DNS server itself.
                int hours = dnsTimeouts.Select(e => e.Time.ToString("yyyyMMddHH", CultureInfo.InvariantCulture)).Distinct().Count();
                dnsCheck.Set(hours >= 5 ? CheckStatus.Warning : CheckStatus.Info, "Name lookups timed out " + Times(dnsTimeouts.Count) + " " + span + " because no DNS server answered in time" + (hours > 1 ? " (in " + hours + " different hours)." : "."));
                dnsCheck.Details.Add("Most recent: " + dnsTimeouts.Last().Time.ToString("g", CultureInfo.CurrentCulture));
                if (hours >= 5) dnsCheck.Advice.Add("If these happen while the connection otherwise works, switch to a public DNS on the Network page. If they come with drops, fix the drops first.");
            }
            list.Add(dnsCheck);
            if (conflicts.Count > 0)
            {
                var c = new DiagCheck(NetworkCheck.History, "Address conflicts").Set(CheckStatus.Warning, "Another device used this PC's IP address " + Times(conflicts.Count) + " " + span + ", which cuts the connection.");
                c.Details.Add(conflicts.Last().FirstLine());
                c.Advice.Add("This happens when an address is set by hand on some device. Let every device get its address automatically (DHCP), or reserve addresses in the router instead.");
                list.Add(c);
            }
            if (dhcp.Count > 0)
            {
                var c = new DiagCheck(NetworkCheck.History, "No address from the router").Set(dhcp.Count >= 3 ? CheckStatus.Warning : CheckStatus.Info,
                    "The router did not give this PC an address " + Times(dhcp.Count) + " " + span + ".");
                c.Advice.Add("Restart the router. If it keeps happening the router may be failing or have too many devices; its firmware may need an update.");
                list.Add(c);
            }
            return list;
        }

        static bool ByUser(LogEvent e)
        {
            string code = e.Get("ReasonCode");
            if (code == "1") return true;     // "The network is disconnected by the user."
            string r = (e.Get("Reason") ?? "").ToLowerInvariant();
            return r.Contains("by the user");
        }

        /// <summary>Windows' reason for a Wi-Fi disconnect, in its own words.</summary>
        public static string Reason(LogEvent e)
        {
            string r = e.Get("Reason");
            if (string.IsNullOrWhiteSpace(r)) return "no reason given";
            r = r.Trim().TrimEnd('.');
            return r.Length > 120 ? r.Substring(0, 119) + "…" : r;
        }

        static string Times(int n) { return n == 1 ? "once" : n == 2 ? "twice" : n + " times"; }
    }
}
