using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TweakBench.Tools
{
    /// <summary>The connection Windows uses to reach the internet right now: one adapter, its router (gateway) and DNS servers.</summary>
    public sealed class NetPath
    {
        public string AdapterId = "", Name = "", Description = "";
        public bool Up, Wireless, Ethernet, LooksLikeVpn;
        /// <summary>Link speed in bits per second (0 = unknown).</summary>
        public long SpeedBps;
        public IPAddress Gateway;
        public List<IPAddress> Dns = new List<IPAddress>();
        public List<string> LocalAddresses = new List<string>();
        public bool HasIPv6Internet;
        /// <summary>Other connected adapters (for "a VPN is on" and "two connections" notes).</summary>
        public List<string> OtherAdapters = new List<string>();

        public string Kind { get { return Wireless ? "Wi-Fi" : Ethernet ? "Ethernet" : LooksLikeVpn ? "VPN" : "Network"; } }
        public string SpeedText { get { return NetProbe.Speed(SpeedBps); } }
    }

    /// <summary>The Wi-Fi link as Windows' Native Wi-Fi API reports it (no netsh, so it works in every display language).</summary>
    public sealed class WifiInfo
    {
        public bool Connected;
        public string Ssid = "", Bssid = "", Profile = "";
        /// <summary>Signal quality 0-100 (Windows' bars; 100 = -50 dBm or better, 0 = -100 dBm or worse).</summary>
        public int Quality = -1;
        /// <summary>Signal strength in dBm (0 = unknown).</summary>
        public int Rssi;
        public int Channel;
        /// <summary>Centre frequency in MHz (0 = unknown).</summary>
        public int FrequencyMhz;
        public string Phy = "";
        /// <summary>Link rates in Mbps (0 = unknown).</summary>
        public double RxMbps, TxMbps;
        /// <summary>Other access points heard on the same channel (-1 = unknown).</summary>
        public int SameChannel = -1;
        /// <summary>Access points of the same network name heard on another band (a 5 GHz twin of a 2.4 GHz network).</summary>
        public bool OtherBandAvailable;
        /// <summary>Windows refused the details (since 24H2 it shares them only with apps allowed to use the location).</summary>
        public bool NeedsLocation;
        public string Error;

        public string Band
        {
            get
            {
                if (FrequencyMhz >= 5925) return "6 GHz";
                if (FrequencyMhz >= 4900) return "5 GHz";
                if (FrequencyMhz >= 2400) return "2.4 GHz";
                if (Channel <= 0) return "";
                return Channel <= 14 ? "2.4 GHz" : "5 GHz";
            }
        }

        /// <summary>dBm when known, else an estimate from the quality (Windows maps -100..-50 dBm to 0..100).</summary>
        public int Dbm { get { return Rssi != 0 ? Rssi : Quality >= 0 ? Quality / 2 - 100 : 0; } }
    }

    /// <summary>Results of a series of pings to one address.</summary>
    public sealed class PingStats
    {
        public string Target = "", Label = "";
        public int Sent, Lost;
        public List<double> Times = new List<double>();
        public string Error;

        public double LossPct { get { return Sent == 0 ? 0 : Lost * 100.0 / Sent; } }
        public double Median { get { return NetProbe.Percentile(Times, 50); } }
        public double P95 { get { return NetProbe.Percentile(Times, 95); } }
        public double Max { get { return Times.Count == 0 ? double.NaN : Times.Max(); } }
        /// <summary>Average change between consecutive answers (ms).</summary>
        public double Jitter
        {
            get
            {
                if (Times.Count < 2) return 0;
                double sum = 0;
                for (int i = 1; i < Times.Count; i++) sum += Math.Abs(Times[i] - Times[i - 1]);
                return sum / (Times.Count - 1);
            }
        }
        /// <summary>Answers much slower than usual: over 3x the median and at least 50 ms more.</summary>
        public int Spikes { get { double m = Median; return double.IsNaN(m) ? 0 : Times.Count(t => t > m * 3 && t > m + 50); } }
        public bool AllLost { get { return Sent > 0 && Lost == Sent; } }
    }

    /// <summary>One DNS query to one server.</summary>
    /// <summary>One router on the way to the internet (a tracert line).</summary>
    public sealed class NetHop
    {
        public int Ttl;
        /// <summary>null = it did not answer.</summary>
        public IPAddress Address;
        public bool Reached;
        public List<double> Times = new List<double>();
        public double Median { get { return Times.Count == 0 ? double.NaN : NetProbe.Percentile(Times, 50); } }
    }

    public sealed class DnsResult
    {
        public string Server = "";
        public bool Answered;
        /// <summary>0 = found, 3 = name does not exist; both mean the server works.</summary>
        public int Rcode = -1;
        public double Ms = double.NaN;
        public string Error;
    }

    /// <summary>
    /// Read-only network probes: the active adapter, Wi-Fi details, pings, direct DNS queries and Windows' own connectivity test page.
    /// Nothing here changes a setting.
    /// </summary>
    public static class NetProbe
    {
        public static readonly IPAddress Cloudflare = IPAddress.Parse("1.1.1.1"), Google = IPAddress.Parse("8.8.8.8");
        /// <summary>The name used for DNS tests: Windows' own connectivity test host, which every resolver knows.</summary>
        public const string DnsTestName = "www.msftconnecttest.com";
        /// <summary>Windows' connectivity test page (NCSI) and the exact text it returns.</summary>
        public const string NcsiUrl = "http://www.msftconnecttest.com/connecttest.txt", NcsiText = "Microsoft Connect Test";

        public static string Speed(long bps)
        {
            if (bps <= 0) return "unknown speed";
            if (bps >= 1000000000) return (bps / 1e9).ToString(bps % 1000000000 == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " Gbps";
            return (bps / 1e6).ToString("0", CultureInfo.InvariantCulture) + " Mbps";
        }

        public static double Percentile(List<double> values, double p)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var s = values.OrderBy(v => v).ToList();
            double rank = p / 100.0 * (s.Count - 1);
            int lo = (int)Math.Floor(rank), hi = (int)Math.Ceiling(rank);
            return s[lo] + (s[hi] - s[lo]) * (rank - lo);
        }

        public static string Ms(double v) { return double.IsNaN(v) ? "–" : v < 10 ? v.ToString("0.#", CultureInfo.InvariantCulture) + " ms" : v.ToString("0", CultureInfo.InvariantCulture) + " ms"; }

        // ------------------------------------------------------------------ the active connection

        [DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

        static readonly string[] VpnWords = { "vpn", "wireguard", "tap-windows", "tap adapter", "openvpn", "tailscale", "zerotier", "nordlynx", "cisco anyconnect", "fortinet", "globalprotect", "pangp", "hamachi", "wintun" };

        public static bool IsVpnName(string text)
        {
            string t = (text ?? "").ToLowerInvariant();
            return VpnWords.Any(w => t.Contains(w));
        }

        /// <summary>The adapter Windows would use for the internet now, or null when nothing is connected.</summary>
        public static NetPath ActivePath()
        {
            NetworkInterface[] all;
            try { all = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception) { return null; }
            int best = -1;
            try
            {
                uint index;
                // The address in network byte order as a little-endian uint (1.1.1.1 reads the same either way).
                if (GetBestInterface(BitConverter.ToUInt32(Cloudflare.GetAddressBytes(), 0), out index) == 0) best = (int)index;
            }
            catch (Exception) { }

            NetworkInterface chosen = null;
            var candidates = new List<NetworkInterface>();
            foreach (var n in all)
            {
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up) continue;
                    if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    candidates.Add(n);
                    var p4 = n.GetIPProperties().GetIPv4Properties();
                    if (p4 != null && p4.Index == best) chosen = n;
                }
                catch (Exception) { }
            }
            if (chosen == null) chosen = candidates.FirstOrDefault(n => Gateway(n) != null);
            if (chosen == null) return null;

            var path = Describe(chosen);
            foreach (var n in candidates)
            {
                if (n.Id == chosen.Id || Gateway(n) == null) continue;
                path.OtherAdapters.Add(n.Name + " (" + n.Description + ")");
            }
            return path;
        }

        static IPAddress Gateway(NetworkInterface n)
        {
            try
            {
                return n.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a != null && a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            }
            catch (Exception) { return null; }
        }

        static NetPath Describe(NetworkInterface n)
        {
            var p = new NetPath
            {
                AdapterId = n.Id ?? "", Name = n.Name ?? "", Description = n.Description ?? "", Up = n.OperationalStatus == OperationalStatus.Up,
                Wireless = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
            };
            p.Ethernet = !p.Wireless && (n.NetworkInterfaceType == NetworkInterfaceType.Ethernet || n.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet || n.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT);
            p.LooksLikeVpn = n.NetworkInterfaceType == NetworkInterfaceType.Ppp || IsVpnName(p.Description) || IsVpnName(p.Name);
            if (p.LooksLikeVpn) p.Ethernet = false;
            try { p.SpeedBps = n.Speed; } catch (Exception) { }
            p.Gateway = Gateway(n);
            try
            {
                var ip = n.GetIPProperties();
                foreach (var d in ip.DnsAddresses) if (!p.Dns.Contains(d) && !IsSiteLocalIPv6Placeholder(d)) p.Dns.Add(d);
                foreach (var u in ip.UnicastAddresses)
                {
                    p.LocalAddresses.Add(u.Address.ToString());
                    if (u.Address.AddressFamily == AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal && !u.Address.IsIPv6SiteLocal && !u.Address.IsIPv6Teredo
                        && (u.Address.GetAddressBytes()[0] & 0xE0) == 0x20) p.HasIPv6Internet = true;
                }
            }
            catch (Exception) { }
            return p;
        }

        /// <summary>fec0:0:0:ffff::1/2/3 are the old placeholder DNS addresses Windows lists when IPv6 has no DNS server.</summary>
        static bool IsSiteLocalIPv6Placeholder(IPAddress a)
        {
            return a.AddressFamily == AddressFamily.InterNetworkV6 && a.ToString().StartsWith("fec0:0:0:ffff::", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Receive errors and discards counted by the adapter so far (-1 when Windows does not say).</summary>
        public static long ErrorCount(string adapterId)
        {
            try
            {
                var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Id == adapterId);
                if (n == null) return -1;
                var s = n.GetIPStatistics();
                return s.IncomingPacketsWithErrors + s.OutgoingPacketsWithErrors + s.IncomingPacketsDiscarded;
            }
            catch (Exception) { return -1; }
        }

        /// <summary>True when the adapter with this id is still connected.</summary>
        public static bool AdapterUp(string adapterId)
        {
            try
            {
                var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Id == adapterId);
                return n != null && n.OperationalStatus == OperationalStatus.Up;
            }
            catch (Exception) { return false; }
        }

        // ------------------------------------------------------------------ pings

        /// <summary>One ping; NaN when it got no answer.</summary>
        public static double PingOnce(Ping ping, IPAddress target, int timeoutMs)
        {
            try
            {
                var r = ping.Send(target, timeoutMs, new byte[32], new PingOptions(64, true));
                return r != null && r.Status == IPStatus.Success ? Math.Max(r.RoundtripTime, 0.5) : double.NaN;
            }
            catch (Exception) { return double.NaN; }
        }

        /// <summary>
        /// The first <paramref name="maxHops"/> routers on the way to <paramref name="target"/> (like tracert), each asked <paramref name="tries"/> times.
        /// A hop that never answers is listed with no address. Stops early at the target.
        /// </summary>
        public static List<NetHop> TraceHops(IPAddress target, int maxHops, int tries, CancellationToken ct)
        {
            var hops = new List<NetHop>();
            using (var ping = new Ping())
            {
                for (int ttl = 1; ttl <= maxHops && !ct.IsCancellationRequested; ttl++)
                {
                    var hop = new NetHop { Ttl = ttl };
                    for (int i = 0; i < tries; i++)
                    {
                        try
                        {
                            var clock = Stopwatch.StartNew();
                            var r = ping.Send(target, 1000, new byte[32], new PingOptions(ttl, true));
                            double ms = clock.Elapsed.TotalMilliseconds;
                            if (r == null || (r.Status != IPStatus.TtlExpired && r.Status != IPStatus.Success) || r.Address == null) continue;
                            hop.Address = r.Address;
                            hop.Reached = r.Status == IPStatus.Success;
                            hop.Times.Add(r.Status == IPStatus.Success && r.RoundtripTime > 0 ? r.RoundtripTime : Math.Max(0.5, ms));
                        }
                        catch (Exception) { }
                    }
                    hops.Add(hop);
                    if (hop.Reached) break;
                }
            }
            return hops;
        }

        // ------------------------------------------------------------------ the router's own internet address (UPnP, read-only)

        /// <summary>
        /// Asks the router for the internet (WAN) address it holds, with UPnP: an SSDP search answered by <paramref name="gateway"/>, its
        /// device description, then GetExternalIPAddress on its WANIPConnection or WANPPPConnection service. Read-only. Null when the
        /// router has UPnP off or does not answer; <paramref name="error"/> then says why.
        /// </summary>
        public static IPAddress RouterWanAddress(IPAddress gateway, int timeoutMs, out string error)
        {
            error = null;
            if (gateway == null) { error = "no router"; return null; }
            var locations = new List<string>();
            try
            {
                using (var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)))
                {
                    udp.Client.ReceiveTimeout = 300;
                    foreach (string st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2", "urn:schemas-upnp-org:service:WANIPConnection:1" })
                    {
                        byte[] req = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: " + st + "\r\n\r\n");
                        udp.Send(req, req.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                        udp.Send(req, req.Length, new IPEndPoint(gateway, 1900));
                    }
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < Math.Min(timeoutMs, 2500))
                    {
                        try
                        {
                            var from = new IPEndPoint(IPAddress.Any, 0);
                            byte[] data = udp.Receive(ref from);
                            if (!from.Address.Equals(gateway)) continue;
                            string loc = SsdpLocation(Encoding.ASCII.GetString(data));
                            if (loc != null && !locations.Contains(loc)) locations.Add(loc);
                        }
                        catch (SocketException) { if (locations.Count > 0) break; }
                    }
                }
            }
            catch (Exception ex) { error = ex.Message; return null; }
            if (locations.Count == 0) { error = "the router did not answer a UPnP search (UPnP is probably off)"; return null; }
            foreach (string loc in locations)
            {
                try
                {
                    string desc = HttpText(loc, null, null, timeoutMs);
                    foreach (var svc in UpnpWanServices(desc, loc))
                    {
                        string body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:GetExternalIPAddress xmlns:u=\""
                            + svc.Item1 + "\"/></s:Body></s:Envelope>";
                        try
                        {
                            IPAddress a = UpnpExternalAddress(HttpText(svc.Item2, body, "\"" + svc.Item1 + "#GetExternalIPAddress\"", timeoutMs));
                            if (a != null) return a;
                        }
                        catch (Exception ex) { error = ex.Message; }
                    }
                }
                catch (Exception ex) { error = ex.Message; }
            }
            if (error == null) error = "the router has no UPnP internet connection service";
            return null;
        }

        static string HttpText(string url, string soapBody, string soapAction, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = req.ReadWriteTimeout = timeoutMs;
            req.Proxy = null;
            if (soapBody != null)
            {
                req.Method = "POST";
                req.ContentType = "text/xml; charset=\"utf-8\"";
                req.Headers.Add("SOAPAction", soapAction);
                byte[] bytes = Encoding.UTF8.GetBytes(soapBody);
                req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            }
            using (var resp = req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                var buf = new char[256 * 1024];
                int n = reader.ReadBlock(buf, 0, buf.Length);
                return new string(buf, 0, n);
            }
        }

        /// <summary>The LOCATION header of an SSDP answer (pure).</summary>
        public static string SsdpLocation(string answer)
        {
            foreach (string line in (answer ?? "").Split('\n'))
            {
                int colon = line.IndexOf(':');
                if (colon > 0 && line.Substring(0, colon).Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase))
                {
                    string v = line.Substring(colon + 1).Trim();
                    return v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? v : null;
                }
            }
            return null;
        }

        /// <summary>The WAN connection services (type, absolute control URL) in a UPnP device description (pure).</summary>
        public static List<Tuple<string, string>> UpnpWanServices(string xml, string location)
        {
            var list = new List<Tuple<string, string>>();
            if (string.IsNullOrEmpty(xml)) return list;
            var baseMatch = System.Text.RegularExpressions.Regex.Match(xml, @"<URLBase>\s*([^<]+?)\s*</URLBase>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Uri root;
            if (!Uri.TryCreate(baseMatch.Success ? baseMatch.Groups[1].Value : location, UriKind.Absolute, out root)) return list;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(xml, @"<service>(.*?)</service>", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline))
            {
                var type = System.Text.RegularExpressions.Regex.Match(m.Groups[1].Value, @"<serviceType>\s*([^<]+?)\s*</serviceType>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var ctl = System.Text.RegularExpressions.Regex.Match(m.Groups[1].Value, @"<controlURL>\s*([^<]+?)\s*</controlURL>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!type.Success || !ctl.Success) continue;
                string t = type.Groups[1].Value;
                if (t.IndexOf(":WANIPConnection:", StringComparison.OrdinalIgnoreCase) < 0 && t.IndexOf(":WANPPPConnection:", StringComparison.OrdinalIgnoreCase) < 0) continue;
                Uri url;
                if (Uri.TryCreate(root, ctl.Groups[1].Value, out url) && url.Scheme == Uri.UriSchemeHttp) list.Add(Tuple.Create(t, url.ToString()));
            }
            return list;
        }

        /// <summary>NewExternalIPAddress from a GetExternalIPAddress answer (pure); null when missing, empty or 0.0.0.0.</summary>
        public static IPAddress UpnpExternalAddress(string soap)
        {
            var m = System.Text.RegularExpressions.Regex.Match(soap ?? "", @"<NewExternalIPAddress>\s*([0-9.]+)\s*</NewExternalIPAddress>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            IPAddress a;
            return m.Success && IPAddress.TryParse(m.Groups[1].Value, out a) && !a.Equals(IPAddress.Any) ? a : null;
        }

        /// <summary>Home and office address ranges (10/8, 172.16/12, 192.168/16): a router with one of these is inside someone's own network.</summary>
        public static bool IsPrivate(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
        }

        /// <summary>The carrier-grade NAT range (100.64/10): the provider shares one public address among many customers.</summary>
        public static bool IsCarrierNat(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = a.GetAddressBytes();
            return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        /// <summary>Pings <paramref name="target"/> <paramref name="count"/> times, one every <paramref name="intervalMs"/>.</summary>
        public static PingStats PingSeries(IPAddress target, string label, int count, int intervalMs, int timeoutMs, CancellationToken ct)
        {
            var s = new PingStats { Target = target == null ? "" : target.ToString(), Label = label };
            if (target == null) { s.Error = "no address"; return s; }
            using (var ping = new Ping())
            {
                var clock = Stopwatch.StartNew();
                for (int i = 0; i < count && !ct.IsCancellationRequested; i++)
                {
                    long due = (long)i * intervalMs;
                    long wait = due - clock.ElapsedMilliseconds;
                    if (wait > 0 && ct.WaitHandle.WaitOne((int)wait)) break;
                    double ms = PingOnce(ping, target, timeoutMs);
                    s.Sent++;
                    if (double.IsNaN(ms)) s.Lost++; else s.Times.Add(ms);
                }
            }
            return s;
        }

        // ------------------------------------------------------------------ DNS (a direct query, so the Windows cache cannot hide a failure)

        /// <summary>A standard recursive query for one A record.</summary>
        public static byte[] DnsQuery(ushort id, string name)
        {
            var b = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (string label in name.Trim('.').Split('.'))
            {
                byte[] bytes = Encoding.ASCII.GetBytes(label);
                if (bytes.Length == 0 || bytes.Length > 63) throw new ArgumentException("Bad DNS name: " + name);
                b.Add((byte)bytes.Length);
                b.AddRange(bytes);
            }
            b.Add(0);
            b.AddRange(new byte[] { 0, 1, 0, 1 });   // type A, class IN
            return b.ToArray();
        }

        /// <summary>The answer's result code (0 found, 2 server failure, 3 no such name...), or -1 when it is not an answer to <paramref name="id"/>.</summary>
        public static int DnsRcode(byte[] reply, int length, ushort id)
        {
            if (reply == null || length < 12) return -1;
            if (reply[0] != (byte)(id >> 8) || reply[1] != (byte)id) return -1;
            if ((reply[2] & 0x80) == 0) return -1;         // not a response
            return reply[3] & 0x0F;
        }

        /// <summary>Asks one DNS server directly (UDP port 53).</summary>
        public static DnsResult QueryDns(IPAddress server, string name, int timeoutMs)
        {
            var r = new DnsResult { Server = server.ToString() };
            try
            {
                ushort id = (ushort)new Random().Next(1, 65535);
                byte[] q = DnsQuery(id, name);
                using (var udp = new UdpClient(server.AddressFamily))
                {
                    udp.Client.ReceiveTimeout = timeoutMs;
                    var clock = Stopwatch.StartNew();
                    udp.Send(q, q.Length, new IPEndPoint(server, 53));
                    while (clock.ElapsedMilliseconds < timeoutMs)
                    {
                        var from = new IPEndPoint(server.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                        byte[] reply = udp.Receive(ref from);
                        int rc = DnsRcode(reply, reply.Length, id);
                        if (rc < 0) continue;
                        r.Ms = clock.Elapsed.TotalMilliseconds;
                        r.Rcode = rc;
                        r.Answered = rc == 0 || rc == 3;
                        if (!r.Answered) r.Error = rc == 2 ? "the server reported a failure" : rc == 5 ? "the server refused the question" : "answer code " + rc;
                        return r;
                    }
                    r.Error = "no answer";
                }
            }
            catch (SocketException ex) { r.Error = ex.SocketErrorCode == SocketError.TimedOut ? "no answer within " + timeoutMs / 1000.0 + " s" : ex.Message; }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        // ------------------------------------------------------------------ Windows' connectivity test page

        // The expected reply is only a few words. Discard larger sign-in pages without reading them into memory.
        internal static bool ExpectedTestPage(TextReader reader)
        {
            var buffer = new char[128];
            int n = reader.ReadBlock(buffer, 0, buffer.Length);
            return n < buffer.Length && new string(buffer, 0, n).Trim() == NcsiText;
        }

        /// <summary>"ok", "portal" (something else answered: a sign-in page or a filtering proxy) or "fail". <paramref name="ms"/> gets the time taken.</summary>
        public static string WebTest(int timeoutMs, out double ms, out string error, CancellationToken ct = default(CancellationToken))
        {
            ms = double.NaN;
            error = null;
            var clock = Stopwatch.StartNew();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(NcsiUrl);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AllowAutoRedirect = false;
                req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
                req.UserAgent = "Microsoft NCSI";
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
                using (deadline.Token.Register(req.Abort))
                {
                    deadline.CancelAfter(timeoutMs);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream()))
                    {
                        bool expected = resp.StatusCode == HttpStatusCode.OK && ExpectedTestPage(reader);
                        ms = clock.Elapsed.TotalMilliseconds;
                        if (expected) return "ok";
                        error = "answered with HTTP " + (int)resp.StatusCode;
                        return "portal";
                    }
                }
            }
            catch (WebException ex)
            {
                ms = clock.Elapsed.TotalMilliseconds;
                var resp = ex.Response as HttpWebResponse;
                if (resp != null) { error = "answered with HTTP " + (int)resp.StatusCode; resp.Dispose(); return "portal"; }
                error = ex.Message;
                return "fail";
            }
            catch (Exception ex) { error = ex.Message; return "fail"; }
        }

        // ------------------------------------------------------------------ Wi-Fi (Native Wi-Fi API, wlanapi.dll)

        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr clientHandle, ref Guid iface, int opCode, IntPtr reserved, out int dataSize, out IntPtr data, IntPtr opcodeValueType);
        [DllImport("wlanapi.dll")] static extern int WlanGetNetworkBssList(IntPtr clientHandle, ref Guid iface, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);

        const int OpCurrentConnection = 7, OpChannelNumber = 8, OpRssi = 0x10000102;
        const int InterfaceInfoSize = 532;   // GUID (16) + WCHAR[256] (512) + state (4)
        const int BssEntrySize = 360;

        static string PhyName(int phy)
        {
            switch (phy)
            {
                case 4: return "802.11a"; case 5: return "802.11b"; case 6: return "802.11g"; case 7: return "Wi-Fi 4 (802.11n)";
                case 8: return "Wi-Fi 5 (802.11ac)"; case 10: return "Wi-Fi 6 (802.11ax)"; case 11: return "Wi-Fi 7 (802.11be)";
                default: return "";
            }
        }

        /// <summary>
        /// The Wi-Fi link of the adapter with this id (a GUID string, as NetworkInterface.Id gives it), or null when the PC has no Wi-Fi.
        /// <paramref name="withScan"/> also reads Windows' last scan (other networks on the channel, the band of each access point).
        /// </summary>
        public static WifiInfo Wifi(string adapterId, bool withScan)
        {
            IntPtr handle = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                uint version;
                if (WlanOpenHandle(2, IntPtr.Zero, out version, out handle) != 0) return null;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0 || list == IntPtr.Zero) return null;
                int count = Marshal.ReadInt32(list);
                Guid wanted;
                bool haveWanted = Guid.TryParse(adapterId ?? "", out wanted);
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = list + 8 + i * InterfaceInfoSize;
                    var guid = (Guid)Marshal.PtrToStructure(item, typeof(Guid));
                    if (haveWanted && guid != wanted) continue;
                    return Query(handle, guid, withScan);
                }
                return null;
            }
            catch (DllNotFoundException) { return null; }
            catch (Exception ex) { return new WifiInfo { Error = ex.Message }; }
            finally
            {
                if (list != IntPtr.Zero) WlanFreeMemory(list);
                if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
            }
        }

        static WifiInfo Query(IntPtr handle, Guid guid, bool withScan)
        {
            var w = new WifiInfo();
            int size;
            IntPtr data;
            int rc = WlanQueryInterface(handle, ref guid, OpCurrentConnection, IntPtr.Zero, out size, out data, IntPtr.Zero);
            if (rc == 5) { w.NeedsLocation = true; w.Error = "Windows did not share the Wi-Fi details (location access is off for desktop apps)"; }
            else if (rc != 0 || data == IntPtr.Zero) { w.Connected = false; return w; }   // 0x80342001 and friends: not connected
            else
            {
                try
                {
                    int state = Marshal.ReadInt32(data);           // 1 = connected
                    w.Connected = state == 1;
                    w.Profile = Marshal.PtrToStringUni(data + 8, 256).TrimEnd('\0');
                    int ssidLength = Math.Min(32, Math.Max(0, Marshal.ReadInt32(data + 520)));
                    var ssid = new byte[ssidLength];
                    Marshal.Copy(data + 524, ssid, 0, ssidLength);
                    w.Ssid = Encoding.UTF8.GetString(ssid);
                    var mac = new byte[6];
                    Marshal.Copy(data + 560, mac, 0, 6);
                    w.Bssid = string.Join(":", mac.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
                    w.Phy = PhyName(Marshal.ReadInt32(data + 568));
                    w.Quality = Marshal.ReadInt32(data + 576);
                    w.RxMbps = Marshal.ReadInt32(data + 580) / 1000.0;
                    w.TxMbps = Marshal.ReadInt32(data + 584) / 1000.0;
                }
                finally { WlanFreeMemory(data); }
            }
            if (WlanQueryInterface(handle, ref guid, OpChannelNumber, IntPtr.Zero, out size, out data, IntPtr.Zero) == 0 && data != IntPtr.Zero)
            {
                w.Channel = Marshal.ReadInt32(data);
                WlanFreeMemory(data);
            }
            if (WlanQueryInterface(handle, ref guid, OpRssi, IntPtr.Zero, out size, out data, IntPtr.Zero) == 0 && data != IntPtr.Zero)
            {
                w.Rssi = Marshal.ReadInt32(data);
                WlanFreeMemory(data);
            }
            if (withScan && w.Connected) ReadScan(handle, guid, w);
            return w;
        }

        sealed class Bss { public string Ssid = "", Bssid = ""; public int FreqMhz; }

        static void ReadScan(IntPtr handle, Guid guid, WifiInfo w)
        {
            IntPtr list;
            if (WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, 3, false, IntPtr.Zero, out list) != 0 || list == IntPtr.Zero) return;
            try
            {
                int count = Marshal.ReadInt32(list + 4);
                var all = new List<Bss>();
                for (int i = 0; i < count; i++)
                {
                    IntPtr e = list + 8 + i * BssEntrySize;
                    int len = Math.Min(32, Math.Max(0, Marshal.ReadInt32(e)));
                    var ssid = new byte[len];
                    Marshal.Copy(e + 4, ssid, 0, len);
                    var mac = new byte[6];
                    Marshal.Copy(e + 40, mac, 0, 6);
                    all.Add(new Bss
                    {
                        Ssid = Encoding.UTF8.GetString(ssid),
                        Bssid = string.Join(":", mac.Select(b => b.ToString("x2", CultureInfo.InvariantCulture))),
                        FreqMhz = Marshal.ReadInt32(e + 92) / 1000,
                    });
                }
                var mine = all.FirstOrDefault(b => b.Bssid == w.Bssid);
                if (mine != null && mine.FreqMhz > 0) w.FrequencyMhz = mine.FreqMhz;
                ApplyScan(w, all.Select(b => Tuple.Create(b.Ssid, b.Bssid, b.FreqMhz)).ToList());
            }
            finally { WlanFreeMemory(list); }
        }

        /// <summary>Counts other access points on the same frequency and looks for the same network on another band (pure; unit-tested).</summary>
        public static void ApplyScan(WifiInfo w, List<Tuple<string, string, int>> scan)
        {
            if (w.FrequencyMhz <= 0) return;
            w.SameChannel = scan.Count(b => b.Item3 == w.FrequencyMhz && b.Item2 != w.Bssid);
            string myBand = w.Band;
            w.OtherBandAvailable = w.Ssid.Length > 0 && scan.Any(b => b.Item1 == w.Ssid && b.Item3 > 0 && BandOf(b.Item3) != myBand);
        }

        public static string BandOf(int mhz) { return mhz >= 5925 ? "6 GHz" : mhz >= 4900 ? "5 GHz" : "2.4 GHz"; }
    }
}
