using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TweakBench.Tools
{
    /// <summary>Pings a target every <c>intervalMs</c> on its own thread until stopped (for measuring latency while something else runs).</summary>
    public sealed class BackgroundPinger
    {
        readonly PingStats stats;
        readonly Thread thread;
        volatile bool stop;

        public BackgroundPinger(IPAddress target, string label, int intervalMs)
        {
            stats = new PingStats { Target = target == null ? "" : target.ToString(), Label = label };
            if (target == null) { stats.Error = "no address"; return; }
            thread = new Thread(() =>
            {
                using (var ping = new Ping())
                {
                    var clock = Stopwatch.StartNew();
                    for (long i = 0; !stop; i++)
                    {
                        double ms = NetProbe.PingOnce(ping, target, 1000);
                        lock (stats) { stats.Sent++; if (double.IsNaN(ms)) stats.Lost++; else stats.Times.Add(ms); }
                        long wait = (i + 1) * intervalMs - clock.ElapsedMilliseconds;
                        if (wait > 0) Thread.Sleep((int)wait);
                    }
                }
            }) { IsBackground = true, Name = "pinger " + label };
            thread.Start();
        }

        public PingStats Stop()
        {
            stop = true;
            if (thread != null) thread.Join(2500);
            lock (stats) return new PingStats { Target = stats.Target, Label = stats.Label, Sent = stats.Sent, Lost = stats.Lost, Times = stats.Times.ToList(), Error = stats.Error };
        }
    }

    /// <summary>What the bufferbloat test measured: answer times idle, while downloading and while uploading at full speed.</summary>
    public sealed class BloatResult
    {
        public PingStats Idle, Download, Upload;
        public double DownMbps = double.NaN, UpMbps = double.NaN;
        public long BytesDown, BytesUp;
        public string DownError, UpError;
        public bool Cancelled;
    }

    /// <summary>
    /// Bufferbloat: how much slower the connection answers while it is full. Pings 1.1.1.1 idle, then while downloading and while uploading
    /// as fast as possible from Cloudflare's speed test (speed.cloudflare.com, 4 streams, 10 seconds each). Uses up to a few hundred MB.
    /// </summary>
    public static class BloatTest
    {
        public const string Area = "Latency under load";
        public const int IdleSeconds = 5, LoadSeconds = 10, Streams = 4, PingMs = 200;
        const string DownUrl = "https://speed.cloudflare.com/__down?bytes=", UpUrl = "https://speed.cloudflare.com/__up";
        /// <summary>Bytes per download request: the server refuses (403) much more than about 25 MB, so each stream asks again until time is up.</summary>
        const int DownChunk = 25000000;

        public static BloatResult Run(Action<string, int> progress, CancellationToken ct)
        {
            progress = progress ?? ((s, p) => { });
            var r = new BloatResult();
            // .NET Framework apps without a newer target may still offer only old TLS versions, which Cloudflare refuses.
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
            ServicePointManager.FindServicePoint(new Uri(UpUrl)).ConnectionLimit = Streams * 2 + 2;

            progress("Measuring the connection at rest (" + IdleSeconds + " seconds)", 5);
            r.Idle = NetProbe.PingSeries(NetProbe.Cloudflare, "Idle", IdleSeconds * 1000 / PingMs, PingMs, 1000, ct);
            if (ct.IsCancellationRequested) { r.Cancelled = true; return r; }

            progress("Downloading as fast as possible (" + LoadSeconds + " seconds)", 30);
            string err;
            var pd = new BackgroundPinger(NetProbe.Cloudflare, "While downloading", PingMs);
            r.BytesDown = Transfer(false, ct, out err);
            r.Download = pd.Stop();
            r.DownError = err;
            r.DownMbps = r.BytesDown * 8 / 1e6 / LoadSeconds;
            if (ct.IsCancellationRequested) { r.Cancelled = true; return r; }

            progress("Uploading as fast as possible (" + LoadSeconds + " seconds)", 65);
            var pu = new BackgroundPinger(NetProbe.Cloudflare, "While uploading", PingMs);
            r.BytesUp = Transfer(true, ct, out err);
            r.Upload = pu.Stop();
            r.UpError = err;
            r.UpMbps = r.BytesUp * 8 / 1e6 / LoadSeconds;
            if (ct.IsCancellationRequested) r.Cancelled = true;
            progress("Done", 100);
            return r;
        }

        /// <summary>Runs <see cref="Streams"/> transfers for <see cref="LoadSeconds"/> and returns the bytes moved.</summary>
        static long Transfer(bool upload, CancellationToken ct, out string error)
        {
            long total = 0;
            string firstError = null;
            var until = DateTime.UtcNow.AddSeconds(LoadSeconds);
            var tasks = Enumerable.Range(0, Streams).Select(i => Task.Run(() =>
            {
                var buffer = new byte[64 * 1024];
                new Random(i).NextBytes(buffer);
                while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
                {
                    try
                    {
                        var req = (HttpWebRequest)WebRequest.Create(upload ? UpUrl : DownUrl + DownChunk);
                        req.Timeout = req.ReadWriteTimeout = 5000;
                        req.UserAgent = "TweakBench";
                        if (upload)
                        {
                            req.Method = "POST";
                            req.SendChunked = true;
                            req.AllowWriteStreamBuffering = false;
                            req.ContentType = "application/octet-stream";
                            using (var s = req.GetRequestStream())
                            {
                                long sent = 0;
                                while (DateTime.UtcNow < until && !ct.IsCancellationRequested && sent < 200000000)
                                {
                                    s.Write(buffer, 0, buffer.Length);
                                    sent += buffer.Length;
                                    Interlocked.Add(ref total, buffer.Length);
                                }
                            }
                            try { using (req.GetResponse()) { } } catch (WebException) { }
                        }
                        else
                        {
                            using (var resp = req.GetResponse())
                            using (var s = resp.GetResponseStream())
                            {
                                int n;
                                while (DateTime.UtcNow < until && !ct.IsCancellationRequested && (n = s.Read(buffer, 0, buffer.Length)) > 0) Interlocked.Add(ref total, n);
                                req.Abort();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (DateTime.UtcNow < until) { Interlocked.CompareExchange(ref firstError, ex.Message, null); Thread.Sleep(300); }
                    }
                }
            })).ToArray();
            try { Task.WaitAll(tasks, (LoadSeconds + 8) * 1000); } catch (Exception) { }
            error = total == 0 ? firstError ?? "nothing was transferred" : null;
            return Interlocked.Read(ref total);
        }

        /// <summary>The usual bufferbloat grades by how much the answer time grows under load (ms).</summary>
        public static string Grade(double addedMs)
        {
            if (double.IsNaN(addedMs)) return "?";
            return addedMs < 5 ? "A+" : addedMs < 30 ? "A" : addedMs < 60 ? "B" : addedMs < 200 ? "C" : addedMs < 400 ? "D" : "F";
        }

        static double Added(PingStats idle, PingStats load)
        {
            if (idle == null || load == null || idle.Times.Count == 0 || load.Times.Count == 0) return double.NaN;
            return Math.Max(0, load.Median - idle.Median);
        }

        public static string Mbps(double v) { return double.IsNaN(v) ? "–" : v.ToString(v < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + " Mbps"; }

        /// <summary>Turns a result into checks (pure; unit-tested).</summary>
        public static List<DiagCheck> Judge(BloatResult r)
        {
            var list = new List<DiagCheck>();
            var c = new DiagCheck(Area, "Bufferbloat");
            list.Add(c);
            if (r.Idle == null || r.Idle.Times.Count == 0) return list.Select(x => x.Set(CheckStatus.Skipped, "1.1.1.1 did not answer pings, so the test could not run.")).ToList();
            if (r.BytesDown == 0 && r.BytesUp == 0)
            {
                c.Set(CheckStatus.Skipped, "The speed test server could not be reached" + (r.DownError != null ? " (" + r.DownError + ")" : "") + ", so the connection was never loaded.");
                return list;
            }
            // A direction that moved nothing never loaded the line, so it is not graded.
            double down = r.BytesDown > 0 ? Added(r.Idle, r.Download) : double.NaN, up = r.BytesUp > 0 ? Added(r.Idle, r.Upload) : double.NaN;
            double worst = double.IsNaN(down) ? up : double.IsNaN(up) ? down : Math.Max(down, up);
            string grade = Grade(worst);
            var status = grade == "A+" || grade == "A" ? CheckStatus.Good : grade == "B" ? CheckStatus.Info : grade == "C" ? CheckStatus.Warning : CheckStatus.Problem;
            string which = !double.IsNaN(down) && !double.IsNaN(up) ? (down >= up ? "while downloading" : "while uploading") : !double.IsNaN(down) ? "while downloading" : "while uploading";
            if ((r.BytesDown == 0 || r.BytesUp == 0) && status == CheckStatus.Good) status = CheckStatus.Info;
            c.Set(status, (r.BytesDown == 0 ? "Uploads only. " : r.BytesUp == 0 ? "Downloads only. " : "") + "Grade " + grade + ": " + (worst < 5 ? "answers stay as fast under full load as at rest." : "answers slow down by " + NetProbe.Ms(worst) + " " + which + "."));
            c.Details.Add("At rest: " + NetProbe.Ms(r.Idle.Median) + " typical");
            if (r.BytesDown == 0) c.Details.Add("The download half could not run" + (r.DownError != null ? ": " + r.DownError : "") + ", so only uploads were graded.");
            else if (r.Download != null && r.Download.Sent > 0) c.Details.Add("While downloading at " + Mbps(r.DownMbps) + ": " + NetProbe.Ms(r.Download.Median) + " typical (+" + NetProbe.Ms(down) + "), " + NetProbe.Ms(r.Download.P95) + " slowest 5%, " + Pct(r.Download.LossPct) + " lost");
            if (r.BytesUp == 0) c.Details.Add("The upload half could not run" + (r.UpError != null ? ": " + r.UpError : "") + ", so only downloads were graded.");
            else if (r.Upload != null && r.Upload.Sent > 0) c.Details.Add("While uploading at " + Mbps(r.UpMbps) + ": " + NetProbe.Ms(r.Upload.Median) + " typical (+" + NetProbe.Ms(up) + "), " + NetProbe.Ms(r.Upload.P95) + " slowest 5%, " + Pct(r.Upload.LossPct) + " lost");
            c.Details.Add("About " + ((r.BytesDown + r.BytesUp) / 1e6).ToString("0", CultureInfo.InvariantCulture) + " MB used. Grades: A+ under 5 ms more, A under 30, B under 60, C under 200, D under 400, F above.");
            if (status <= CheckStatus.Warning)
            {
                c.Advice.Add("The router lets a full download or upload queue up in front of everything else, so calls, games and page loads wait behind it (\"bufferbloat\"). Turn on SQM or smart queueing in the router: it may be called Smart Queue, Adaptive QoS, QoS or bandwidth control.");
                c.Advice.Add("Set its limits to about 90% of the speeds measured here (download " + Mbps(r.DownMbps * 0.9) + ", upload " + Mbps(r.UpMbps * 0.9) + "), then run this test again.");
                if (!double.IsNaN(up) && up > down * 2 && up >= 60) c.Advice.Add("Uploads hurt most: a cloud backup, photo sync or game upload in the background will make everything else lag. Limit their upload speed.");
            }
            bool lossy = (r.Download != null && r.Download.LossPct >= 5) || (r.Upload != null && r.Upload.LossPct >= 5);
            if (lossy) c.Details.Add("Pings were lost while the connection was full: the queue overflowed.");
            if (r.Cancelled) c.Details.Add("Stopped early.");
            return list;
        }

        static string Pct(double v) { return v.ToString(v > 0 && v < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%"; }

        public static DiagReport Report(BloatResult r, DateTime started, TimeSpan took)
        {
            var rep = new DiagReport { Started = started, Took = took, Cancelled = r.Cancelled };
            rep.Checks.AddRange(Judge(r));
            if (rep.Checks.Any(c => c.Area == Area && c.Name == "Bufferbloat" && c.Status <= CheckStatus.Warning)) rep.Guides.Add(NetFixes.Sqm(r.DownMbps, r.UpMbps));
            rep.Network = NetworkSummary.Load(rep, false);
            return rep;
        }

        /// <summary>A realistic result for screenshots and the demo.</summary>
        public static BloatResult Sample()
        {
            return new BloatResult
            {
                Idle = Series("Idle", 14, 16, 15, 14, 15),
                Download = Series("While downloading", 61, 88, 72, 95, 70, 66, 102),
                Upload = Series("While uploading", 182, 240, 205, 260, 198, 221),
                DownMbps = 438, UpMbps = 41, BytesDown = 547000000, BytesUp = 51000000,
            };
        }

        internal static PingStats Series(string label, params double[] times)
        {
            var s = new PingStats { Label = label, Sent = times.Length };
            s.Times.AddRange(times);
            return s;
        }
    }

    /// <summary>What the connection burst test measured.</summary>
    public sealed class BurstTarget { public int Ok, Failed; }

    public sealed class BurstResult
    {
        public Dictionary<string, BurstTarget> ByTarget = new Dictionary<string, BurstTarget>();
        public Dictionary<string, int> FailReasons = new Dictionary<string, int>();
        public int Wanted, TcpOk, TcpFailed, UdpSent, UdpAnswered;
        public List<double> ConnectMs = new List<double>();
        public PingStats RouterBefore, InternetBefore, RouterDuring, InternetDuring, InternetAfter;
        public double OpenSeconds;
        public string Error;
        public bool Cancelled;
    }

    /// <summary>
    /// Connection burst: opens many connections at once, like a browser restoring hundreds of tabs, and watches whether the router and the
    /// internet keep answering. Each connection is a plain TCP connect to port 443 of a big site (no data sent), spread over a dozen sites, held 15 seconds;
    /// half as many single DNS questions from separate ports add UDP entries. Every one takes a slot in the router's connection (NAT) table.
    /// </summary>
    public static class BurstTest
    {
        public const string Area = "Connection burst";
        public const int BaselineSeconds = 5, RampSeconds = 5, HoldSeconds = 15, AfterSeconds = 5, PingMs = 250;
        public static readonly int[] Sizes = { 250, 500, 1000, 2000 };
        /// <summary>Big sites with many servers, so no single one sees many connections; looked up at test time. The DNS anycast addresses are a fallback.</summary>
        static readonly string[] Hosts = { "www.google.com", "www.cloudflare.com", "www.microsoft.com", "www.amazon.com", "www.wikipedia.org", "github.com", "www.apple.com", "www.youtube.com", "www.bing.com", "www.netflix.com", "www.reddit.com", "www.akamai.com" };
        static readonly IPAddress[] Fallback = { IPAddress.Parse("1.1.1.1"), IPAddress.Parse("1.0.0.1"), IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4"), IPAddress.Parse("9.9.9.9"), IPAddress.Parse("149.112.112.112") };

        static List<KeyValuePair<string, IPAddress>> Targets()
        {
            var list = new List<KeyValuePair<string, IPAddress>>();
            foreach (string h in Hosts)
            {
                try
                {
                    var a = Dns.GetHostAddresses(h).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork);
                    if (a != null && !list.Any(kv => kv.Value.Equals(a))) list.Add(new KeyValuePair<string, IPAddress>(h, a));
                }
                catch (Exception) { }
            }
            if (list.Count < 4) foreach (var a in Fallback) list.Add(new KeyValuePair<string, IPAddress>(a.ToString(), a));
            return list;
        }

        public static BurstResult Run(int connections, Action<string, int> progress, CancellationToken ct)
        {
            progress = progress ?? ((s, p) => { });
            var r = new BurstResult { Wanted = connections };
            var path = NetProbe.ActivePath();
            if (path == null) { r.Error = "This PC is not connected to a network."; return r; }
            IPAddress gw = path.Gateway;
            var targets = Targets();

            progress("Measuring the connection at rest (" + BaselineSeconds + " seconds)", 5);
            var rb = Task.Run(() => NetProbe.PingSeries(gw, "Router", BaselineSeconds * 1000 / PingMs, PingMs, 1000, ct));
            var ib = Task.Run(() => NetProbe.PingSeries(NetProbe.Cloudflare, "Internet", BaselineSeconds * 1000 / PingMs, PingMs, 1000, ct));
            Task.WaitAll(rb, ib);
            r.RouterBefore = rb.Result; r.InternetBefore = ib.Result;
            if (ct.IsCancellationRequested) { r.Cancelled = true; return r; }

            var pr = new BackgroundPinger(gw, "Router", PingMs);
            var pi = new BackgroundPinger(NetProbe.Cloudflare, "Internet", PingMs);
            var sockets = new List<Socket>();
            var udps = new List<UdpClient>();
            var clock = Stopwatch.StartNew();
            try
            {
                progress("Opening " + connections + " connections in " + RampSeconds + " seconds", 25);
                var connects = new List<Task>();
                int udpWanted = connections / 2;
                for (int i = 0; i < connections && !ct.IsCancellationRequested; i++)
                {
                    long due = (long)i * RampSeconds * 1000 / connections;
                    long wait = due - clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait);
                    var target = targets[i % targets.Count];
                    var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    lock (sockets) sockets.Add(s);
                    var started = Stopwatch.StartNew();
                    var t = Task.Factory.FromAsync(s.BeginConnect, s.EndConnect, (EndPoint)new IPEndPoint(target.Value, 443), null);
                    connects.Add(Task.WhenAny(t, Task.Delay(4000)).ContinueWith(w =>
                    {
                        bool ok = w.Result == t && t.Status == TaskStatus.RanToCompletion;
                        string why = ok ? null : w.Result != t ? "timeout" : Reason(t.Exception);
                        lock (r)
                        {
                            BurstTarget bt;
                            if (!r.ByTarget.TryGetValue(target.Key, out bt)) r.ByTarget[target.Key] = bt = new BurstTarget();
                            if (ok) { r.TcpOk++; bt.Ok++; r.ConnectMs.Add(started.Elapsed.TotalMilliseconds); }
                            else
                            {
                                r.TcpFailed++; bt.Failed++;
                                int n; r.FailReasons.TryGetValue(why, out n); r.FailReasons[why] = n + 1;
                            }
                        }
                        if (!ok) { try { s.Close(); } catch (Exception) { } }
                    }));
                    if (i % 2 == 0 && udps.Count < udpWanted)
                    {
                        try
                        {
                            var u = new UdpClient(0);
                            u.Client.ReceiveTimeout = 2000;
                            byte[] q = NetProbe.DnsQuery((ushort)i, "example.com");
                            u.Send(q, q.Length, new IPEndPoint(i % 4 == 0 ? NetProbe.Cloudflare : NetProbe.Google, 53));
                            udps.Add(u);
                            r.UdpSent++;
                        }
                        catch (Exception) { }
                    }
                }
                try { Task.WaitAll(connects.ToArray(), 6000); } catch (Exception) { }
                r.OpenSeconds = clock.Elapsed.TotalSeconds;
                foreach (var u in udps)
                {
                    try { if (u.Available > 0) r.UdpAnswered++; } catch (Exception) { }
                }
                progress("Holding them open (" + HoldSeconds + " seconds) and watching the connection", 60);
                ct.WaitHandle.WaitOne(HoldSeconds * 1000);
            }
            catch (Exception ex) { r.Error = ex.Message; }
            finally
            {
                r.RouterDuring = pr.Stop();
                r.InternetDuring = pi.Stop();
                lock (sockets) foreach (var s in sockets) { try { s.Close(); } catch (Exception) { } }
                foreach (var u in udps) { try { u.Close(); } catch (Exception) { } }
            }
            if (ct.IsCancellationRequested) { r.Cancelled = true; return r; }
            progress("Checking the connection afterwards (" + AfterSeconds + " seconds)", 90);
            r.InternetAfter = NetProbe.PingSeries(NetProbe.Cloudflare, "Internet after", AfterSeconds * 1000 / PingMs, PingMs, 1000, ct);
            progress("Done", 100);
            return r;
        }

        /// <summary>Turns a result into checks (pure; unit-tested).</summary>
        public static List<DiagCheck> Judge(BurstResult r)
        {
            var c = new DiagCheck(Area, r.Wanted + " connections at once");
            var list = new List<DiagCheck> { c };
            if (r.Error != null && r.TcpOk + r.TcpFailed == 0) { c.Set(CheckStatus.Skipped, r.Error); return list; }
            if (r.InternetBefore == null || r.InternetBefore.Times.Count == 0) { c.Set(CheckStatus.Skipped, "The internet did not answer before the test, so it was not run."); return list; }

            int tried = r.TcpOk + r.TcpFailed;
            double failPct = tried == 0 ? 0 : 100.0 * r.TcpFailed / tried;
            double lossBefore = r.InternetBefore.LossPct, lossDuring = r.InternetDuring == null ? 0 : r.InternetDuring.LossPct;
            double routerLoss = r.RouterDuring == null || r.RouterDuring.Sent == 0 ? 0 : r.RouterDuring.LossPct;
            bool routerSilentBefore = r.RouterBefore != null && r.RouterBefore.AllLost;
            double slower = r.InternetDuring == null || r.InternetDuring.Times.Count == 0 ? double.NaN : r.InternetDuring.Median - r.InternetBefore.Median;
            bool afterBad = r.InternetAfter != null && r.InternetAfter.Sent > 0 && r.InternetAfter.LossPct >= 20;
            bool lost = lossDuring >= Math.Max(5, lossBefore + 4);
            bool failed = failPct >= 5;

            c.Details.Add(r.TcpOk + " of " + tried + " connections opened in " + r.OpenSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s" + (r.ConnectMs.Count > 0 ? ", typically in " + NetProbe.Ms(NetProbe.Percentile(r.ConnectMs, 50)) + ", slowest 5% " + NetProbe.Ms(NetProbe.Percentile(r.ConnectMs, 95)) : ""));
            if (r.UdpSent > 0) c.Details.Add(r.UdpAnswered + " of " + r.UdpSent + " DNS questions from separate ports answered");
            c.Details.Add("Internet before: " + Line(r.InternetBefore) + "; during: " + Line(r.InternetDuring) + (r.InternetAfter != null ? "; after: " + Line(r.InternetAfter) : ""));
            if (r.RouterDuring != null && r.RouterDuring.Sent > 0 && !routerSilentBefore) c.Details.Add("Router during: " + Line(r.RouterDuring));

            if (r.FailReasons.Count > 0) c.Details.Add("Failed connections: " + string.Join(", ", r.FailReasons.OrderByDescending(kv => kv.Value).Select(kv => kv.Value + " " + kv.Key)));
            var failing = r.ByTarget.Where(kv => kv.Value.Failed > 0).ToList();
            if (failing.Count > 0) c.Details.Add("By site: " + string.Join(", ", r.ByTarget.OrderByDescending(kv => kv.Value.Failed).Select(kv => kv.Key + " " + kv.Value.Failed + "/" + (kv.Value.Ok + kv.Value.Failed) + " failed")));
            // Failures at only some sites, while others took every connection, point to those sites limiting one address, not your network.
            int cleanSites = r.ByTarget.Count(kv => kv.Value.Failed == 0 && kv.Value.Ok > 0);
            bool sitesLimited = failed && !lost && !afterBad && r.ByTarget.Count >= 4 && cleanSites * 2 >= r.ByTarget.Count;

            if (sitesLimited)
            {
                c.Set(CheckStatus.Info, "Mostly fine: " + Math.Round(failPct) + "% of the connections failed, but only at " + failing.Count + " of " + r.ByTarget.Count + " sites, and the internet kept answering. Those sites probably limit how many connections one address may open at once.");
            }
            else if (lost || failed || afterBad)
            {
                string what = failed && lost ? Math.Round(failPct) + "% of the connections failed and " + Math.Round(lossDuring) + "% of internet pings were lost" :
                    failed ? Math.Round(failPct) + "% of the connections failed" : lost ? Math.Round(lossDuring) + "% of internet pings were lost" : "the internet stopped answering afterwards";
                bool routerToo = !routerSilentBefore && routerLoss >= Math.Max(5, lossDuring / 2);
                c.Set(CheckStatus.Problem, "Your connection struggled: " + what + " when " + r.Wanted + " connections opened at once" + (routerToo ? ", and the router itself stopped answering." : "."));
                if (routerToo) c.Advice.Add("The router could not keep up: its connection (NAT) table filled up or its processor maxed out. Update its firmware; if that does not help, a router with more memory handles this better.");
                else
                {
                    c.Advice.Add("The router kept answering pings, so it did not freeze, but its connection table, the provider gateway's, or a flood protection setting can still turn new connections away. Check the router's connection table size and any \"SYN flood\" or \"DoS protection\" setting, and update its firmware.");
                    c.Advice.Add("If two devices translate addresses (Check my network says whether there is double NAT), each one's table must hold every connection: bridge mode or IP passthrough on the provider's gateway fixes that.");
                }
                c.Advice.Add("This is what happens when a browser opens or reloads hundreds of tabs at once. Until it is fixed, open tabs in smaller batches or let the browser load restored tabs only when clicked.");
                if (afterBad) c.Details.Add("The internet was still not answering after the connections closed: the device may have restarted or needed time to recover.");
            }
            else if (!double.IsNaN(slower) && slower >= Math.Max(50, r.InternetBefore.Median * 2))
            {
                c.Set(CheckStatus.Warning, "Handled " + r.Wanted + " connections, but answers slowed by " + NetProbe.Ms(slower) + " while they opened.");
                c.Advice.Add("The router coped but was busy. If a bigger burst causes drops, update its firmware or consider a stronger router.");
            }
            else c.Set(CheckStatus.Good, "Handled " + r.Wanted + " new connections in " + r.OpenSeconds.ToString("0", CultureInfo.InvariantCulture) + " seconds without losses or slowdowns.");
            if (r.Cancelled) c.Details.Add("Stopped early.");
            return list;
        }

        static string Reason(AggregateException ex)
        {
            var se = ex == null ? null : ex.InnerExceptions.OfType<SocketException>().FirstOrDefault();
            if (se == null) return "error";
            switch (se.SocketErrorCode)
            {
                case SocketError.ConnectionRefused: return "refused";
                case SocketError.ConnectionReset: return "reset";
                case SocketError.TimedOut: return "timeout";
                case SocketError.NoBufferSpaceAvailable: case SocketError.TooManyOpenSockets: case SocketError.AddressAlreadyInUse: return "out of local ports";
                case SocketError.NetworkUnreachable: case SocketError.HostUnreachable: return "unreachable";
                default: return se.SocketErrorCode.ToString();
            }
        }

        static string Line(PingStats s)
        {
            if (s == null || s.Sent == 0) return "not measured";
            return s.AllLost ? "no answers" : NetProbe.Ms(s.Median) + " typical, " + Math.Round(s.LossPct) + "% lost";
        }

        public static DiagReport Report(BurstResult r, DateTime started, TimeSpan took)
        {
            var rep = new DiagReport { Started = started, Took = took, Cancelled = r.Cancelled };
            rep.Checks.AddRange(Judge(r));
            rep.Network = NetworkSummary.Load(rep, true);
            return rep;
        }
    }
}
