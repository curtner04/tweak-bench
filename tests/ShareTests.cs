using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>
    /// Other PCs (settings sharing): the pairing math, the stores, the wire format, a real pairing and settings read over loopback between two
    /// private folders, the comparison and the firewall commands (MemorySystem). Nothing here listens on the real port or touches the real PC.
    /// </summary>
    public static class ShareTests
    {
        public static void Run(T t)
        {
            Spake(t);
            Crypto(t);
            Pairing(t);
            Stores(t);
            Wire(t);
            Network(t);
            Loopback(t);
            Snapshot(t);
            Comparing(t);
            Firewall(t);
            t.Check(new AppSettings().Sharing == false, "sharing is off by default");
        }

        static void Spake(T t)
        {
            t.Check(Spake2.InGroup(Spake2.M) && Spake2.InGroup(Spake2.N), "M and N are in the group");
            t.Check(Spake2.M != Spake2.N, "M and N differ");
            t.Check(!Spake2.InGroup(BigInteger.One) && !Spake2.InGroup(BigInteger.Zero) && !Spake2.InGroup(Spake2.P - 1), "trivial elements refused");
            var n = BigInteger.Parse("123456789012345678901234567890");
            t.Check(Spake2.FromBytes(Spake2.ToBytes(n)) == n, "bytes round trip");
            t.Equal(256, Spake2.ToBytes(Spake2.P - 2).Length, "fixed length");

            var a = new Spake2(true, "482 913");
            var b = new Spake2(false, "482913");
            byte[] ka = a.Finish(b.Message), kb = b.Finish(a.Message);
            t.Check(ShareCrypto.Same(ka, kb), "same code gives the same key");
            var c = new Spake2(true, "482913");
            var d = new Spake2(false, "482914");
            t.Check(!ShareCrypto.Same(c.Finish(d.Message), d.Finish(c.Message)), "a different code gives different keys");
            t.Check(!ShareCrypto.Same(a.Message, new Spake2(true, "482913").Message), "messages are random each time");
            t.Throws<CryptographicException>(() => a.Finish(Spake2.ToBytes(BigInteger.One)), "message 1 refused");
            t.Throws<CryptographicException>(() => a.Finish(new byte[10]), "short message refused");
            t.Throws<CryptographicException>(() => a.Finish(Spake2.ToBytes(Spake2.P - 1)), "p - 1 refused");
        }

        static void Crypto(T t)
        {
            byte[] key = ShareCrypto.Random(32);
            byte[] plain = Encoding.UTF8.GetBytes("{\"Tweaks\":[]} ünïcode");
            byte[] iv, ct, mac;
            ShareCrypto.Seal(key, plain, out iv, out ct, out mac);
            t.Check(ShareCrypto.Same(plain, ShareCrypto.Open(key, iv, ct, mac)), "seal and open");
            t.Check(!ct.SequenceEqual(plain), "cipher text is not plain text");
            ct[0] ^= 1;
            t.Throws<CryptographicException>(() => ShareCrypto.Open(key, iv, ct, mac), "changed cipher text refused");
            ct[0] ^= 1;
            t.Throws<CryptographicException>(() => ShareCrypto.Open(ShareCrypto.Random(32), iv, ct, mac), "wrong key refused");
            t.Check(!ShareCrypto.Same(ShareCrypto.Join(new byte[] { 1, 2 }, new byte[] { 3 }), ShareCrypto.Join(new byte[] { 1 }, new byte[] { 2, 3 })), "joined parts keep their borders");
            bool allSix = Enumerable.Range(0, 200).Select(i => ShareCrypto.Code6()).All(s => s.Length == 6 && s.All(char.IsDigit));
            t.Check(allSix, "codes have 6 digits");
            t.Check(ShareIdentity.IsId(ShareCrypto.NewId()), "new ids are valid");
            t.Check(!ShareIdentity.IsId("ABCDEF0123456789abcdef0123456789") && !ShareIdentity.IsId("abc"), "bad ids refused");
            t.Check(!ShareCrypto.Same(new byte[] { 1 }, new byte[] { 1, 2 }) && ShareCrypto.Same(new byte[] { 7, 8 }, new byte[] { 7, 8 }), "same");
        }

        static void Pairing(T t)
        {
            string dir = t.TempFolder();
            DateTime now = new DateTime(2026, 12, 21, 16, 0, 0, DateTimeKind.Utc);
            t.Equal<string>(null, PairingWindow.Take(dir, now), "no window: nothing to take");
            PairingState s = PairingWindow.Open(dir, now);
            t.Check(s.IsOpen(now) && PairingWindow.Read(dir).IsOpen(now.AddMinutes(4)), "open for 5 minutes");
            t.Check(!PairingWindow.Read(dir).IsOpen(now.AddMinutes(6)), "closed after 5 minutes");
            t.Equal<string>(null, PairingWindow.Take(dir, now.AddMinutes(6)), "expired code not taken");
            t.Equal(s.Code, PairingWindow.Take(dir, now.AddMinutes(1)), "code taken");
            t.Equal<string>(null, PairingWindow.Take(dir, now.AddMinutes(1)), "one try per code");
            t.Equal("trying", PairingWindow.Read(dir).Result, "trying");
            PairingWindow.Finish(dir, "paired", "LAPTOP\u0007");
            t.Equal("LAPTOP", PairingWindow.Read(dir).PeerName, "peer name cleaned");
            PairingWindow.Open(dir, now);
            t.Equal("", PairingWindow.Read(dir).Result, "a new code clears the last result");
            PairingWindow.Close(dir);
            t.Check(!PairingWindow.Read(dir).IsOpen(now), "closed");
            t.Equal("482 913", PairingWindow.Pretty("482913"), "pretty");
            t.Equal("482913", PairingWindow.Normalize(" 482-913 "), "normalize");
        }

        static void Stores(T t)
        {
            string dir = t.TempFolder();
            var id = ShareIdentity.Load(dir, "guid-1");
            t.Check(ShareIdentity.IsId(id.Id), "identity made");
            t.Equal(id.Id, ShareIdentity.Load(dir, "guid-1").Id, "identity kept");
            t.Equal(id.Id, ShareIdentity.Load(dir, null).Id, "unknown machine keeps it");
            t.Check(ShareIdentity.Load(dir, "guid-2").Id != id.Id, "copied to another PC: new identity");

            var store = new PeerStore(dir);
            string peerId = ShareCrypto.NewId();
            byte[] key = ShareCrypto.Random(32);
            store.Save(peerId, "STUDIO-PC", key, "192.168.1.20");
            SharePeer p = store.Find(peerId);
            t.Check(p != null && p.Name == "STUDIO-PC" && p.Address == "192.168.1.20", "peer saved");
            t.Check(ShareCrypto.Same(key, PeerStore.KeyOf(p)), "key read back");
            t.Check(!File.ReadAllText(Path.Combine(dir, "peers.json")).Contains(Convert.ToBase64String(key)), "key not stored in plain");
            store.Seen(peerId, "STUDIO", "192.168.1.21");
            p = store.Find(peerId);
            t.Check(p.Name == "STUDIO" && p.Address == "192.168.1.21" && p.LastSeen != DateTime.MinValue, "seen updates");
            store.Save(peerId, "STUDIO-PC", ShareCrypto.Random(32), "");
            t.Equal(1, store.List().Count, "same id replaced");
            t.Check(store.Remove(peerId) && store.Find(peerId) == null && !store.Remove(peerId), "removed");
            p.Key = "not base64";
            t.Check(PeerStore.KeyOf(p) == null, "unreadable key");
            File.WriteAllText(Path.Combine(dir, "peers.json"), "{ broken");
            t.Equal(0, store.List().Count, "broken file reads as empty");
            t.Throws<ArgumentException>(() => store.Save("bad", "x", key, ""), "bad id refused");
            t.Equal(64, ShareText.CleanName(new string('a', 100)).Length, "long name cut");
            t.Equal("Unnamed PC", ShareText.CleanName("  "), "empty name");
        }

        static void Wire(T t)
        {
            var ms = new MemoryStream();
            ShareWire.Send(ms, ShareWire.Msg("hello", "id", "abc", "na", new byte[] { 1, 2, 3 }, "n", 5));
            ms.Position = 0;
            var m = ShareWire.Receive(ms);
            t.Equal("hello", ShareWire.Str(m, "op"), "op");
            t.Check(ShareWire.Bytes(m, "na").SequenceEqual(new byte[] { 1, 2, 3 }), "bytes as base64");
            t.Equal("5", ShareWire.Str(m, "n"), "number");
            t.Check(ShareWire.Bytes(m, "id") == null || ShareWire.Bytes(m, "missing") == null, "missing or bad base64");
            var big = new MemoryStream(new byte[] { 0x7f, 0xff, 0xff, 0xff, 1, 2 });
            t.Throws<IOException>(() => ShareWire.Receive(big), "oversized message refused");
            var cut = new MemoryStream(new byte[] { 0, 0, 0, 10, 1 });
            t.Throws<IOException>(() => ShareWire.Receive(cut), "cut message refused");
            var notJson = new MemoryStream(new byte[] { 0, 0, 0, 2, (byte)'[', (byte)']' });
            t.Throws<IOException>(() => ShareWire.Receive(notJson), "not an object refused");
            t.Check(ShareDiscovery.IsQuestion(Encoding.UTF8.GetBytes("{\"tb\":\"discover\",\"v\":1}")) && !ShareDiscovery.IsQuestion(Encoding.UTF8.GetBytes("hello")), "discovery question");
            var here = ShareClient.ParseHere(Encoding.UTF8.GetBytes("{\"tb\":\"here\",\"id\":\"0123456789abcdef0123456789abcdef\",\"name\":\"PC\",\"version\":\"1.16.0\",\"pairing\":true}"), IPAddress.Parse("192.168.1.5"));
            t.Check(here != null && here.Pairing && here.Name == "PC" && here.Address == "192.168.1.5", "answer parsed");
            t.Check(ShareClient.ParseHere(Encoding.UTF8.GetBytes("{\"tb\":\"here\",\"id\":\"x\"}"), IPAddress.Loopback) == null, "bad answer ignored");
        }

        static void Network(T t)
        {
            foreach (string a in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "172.31.255.1", "192.168.1.254", "169.254.3.4", "100.64.0.1", "::1", "fe80::1", "fd00::5" })
                t.Check(ShareNet.IsLocal(IPAddress.Parse(a)), a + " is local");
            foreach (string a in new[] { "8.8.8.8", "172.32.0.1", "1.1.1.1", "2606:4700::1111", "100.128.0.1" })
                t.Check(!ShareNet.IsLocal(IPAddress.Parse(a)), a + " is not local");
            t.Check(ShareNet.IsLocal(IPAddress.Parse("::ffff:192.168.1.9")), "mapped IPv4");
        }

        static ShareSnapshot TestSnapshot(string name)
        {
            return new ShareSnapshot
            {
                Name = name, Version = "1.16.0",
                Tweaks = { new ShareTweak { Id = "explorer.show-extensions", State = "on", ByTweakBench = true } },
                Hardware = { new ShareHardwareItem { Title = "GPU power limit: RTX", Detail = "400 W" } },
            };
        }

        static void Loopback(T t)
        {
            string dirA = t.TempFolder(), dirB = t.TempFolder(), dirC = t.TempFolder();
            var idA = ShareIdentity.Load(dirA, "a"); var idB = ShareIdentity.Load(dirB, "b"); var idC = ShareIdentity.Load(dirC, "c");
            using (var server = new ShareServer(dirB, idB) { Name = "PC-B", Version = "1.16.0", Snapshot = () => TestSnapshot("PC-B"), TimeoutMs = 10000 })
            {
                server.Start(IPAddress.Loopback, 0, true);
                var a = new ShareClient(dirA, idA) { Name = "PC-A", Port = server.Port, TimeoutMs = 10000 };

                // Discovery (UDP to loopback on the test port).
                var found = a.Discover(1500, new[] { IPAddress.Loopback });
                t.Check(found.Count == 1 && found[0].Id == idB.Id && found[0].Name == "PC-B" && !found[0].Pairing, "discovered over UDP");

                // Not waiting to pair.
                try { a.Pair("127.0.0.1", "123456", "PC-B"); t.Check(false, "pairing without a window fails"); }
                catch (ShareException ex) { t.Equal("not-pairing", ex.Code, "not waiting to pair"); }

                // Wrong code: refused, and the code is used up.
                PairingState w = PairingWindow.Open(dirB, DateTime.UtcNow);
                t.Check(a.Discover(1500, new[] { IPAddress.Loopback }).Any(f => f.Pairing), "discovery says it shows a code");
                string wrong = w.Code == "000000" ? "000001" : "000000";
                try { a.Pair("127.0.0.1", wrong, "PC-B"); t.Check(false, "wrong code fails"); }
                catch (ShareException ex) { t.Equal("wrong-code", ex.Code, "wrong code"); }
                t.Equal("wrong-code", PairingWindow.Read(dirB).Result, "server window shows the wrong code");
                try { a.Pair("127.0.0.1", w.Code, "PC-B"); t.Check(false, "a used code fails"); }
                catch (ShareException ex) { t.Equal("not-pairing", ex.Code, "one try per code"); }
                t.Equal(0, new PeerStore(dirA).List().Count + new PeerStore(dirB).List().Count, "nobody paired after a wrong code");

                // Right code.
                w = PairingWindow.Open(dirB, DateTime.UtcNow);
                SharePeer peer = a.Pair("127.0.0.1", PairingWindow.Pretty(w.Code), "PC-B");
                t.Check(peer.Id == idB.Id && peer.Name == "PC-B", "client saved the server");
                SharePeer back = new PeerStore(dirB).Find(idA.Id);
                t.Check(back != null && back.Name == "PC-A", "server saved the client");
                t.Check(ShareCrypto.Same(PeerStore.KeyOf(peer), PeerStore.KeyOf(back)), "both sides hold the same key");
                var done = PairingWindow.Read(dirB);
                t.Check(done.Result == "paired" && done.PeerName == "PC-A" && !done.IsOpen(DateTime.UtcNow), "server window shows paired");

                // Read settings.
                ShareSnapshot snap = a.Fetch(peer, "127.0.0.1");
                t.Check(snap.Name == "PC-B" && snap.Tweaks.Count == 1 && snap.Tweaks[0].ByTweakBench && snap.Hardware.Count == 1, "settings read");
                t.Equal("PC-A", server.LastAskedBy, "server notes who asked");

                // A PC that is not paired (it made up a key) gets nothing.
                var c = new ShareClient(dirC, idC) { Name = "PC-C", Port = server.Port, TimeoutMs = 10000 };
                new PeerStore(dirC).Save(idB.Id, "PC-B", ShareCrypto.Random(32), "127.0.0.1");
                try { c.Fetch(new PeerStore(dirC).Find(idB.Id), "127.0.0.1"); t.Check(false, "unpaired PC refused"); }
                catch (ShareException ex) { t.Equal("not-paired", ex.Code, "unpaired PC refused"); }

                // A PC posing as A without A's key gets nothing either.
                var fakeA = new ShareClient(dirC, idA) { Name = "PC-A", Port = server.Port, TimeoutMs = 10000 };
                try { fakeA.Fetch(new PeerStore(dirC).Find(idB.Id), "127.0.0.1"); t.Check(false, "wrong key refused"); }
                catch (ShareException ex) { t.Equal("not-paired", ex.Code, "a PC posing as a paired one is refused"); }

                // Unpair tells the other side.
                t.Check(a.Unpair(peer, "127.0.0.1"), "unpair confirmed");
                t.Check(new PeerStore(dirA).Find(idB.Id) == null && new PeerStore(dirB).Find(idA.Id) == null, "both sides forgot");
                try { a.Fetch(peer, "127.0.0.1"); t.Check(false, "after unpairing, reading fails"); }
                catch (ShareException ex) { t.Equal("not-paired", ex.Code, "after unpairing nothing is answered"); }
            }

            var gone = new ShareClient(t.TempFolder(), ShareIdentity.Load(t.TempFolder(), "z")) { Port = 1, TimeoutMs = 2000 };
            try { gone.Pair("127.0.0.1", "123456", "Nobody"); t.Check(false, "no answer"); }
            catch (ShareException ex) { t.Equal("no-answer", ex.Code, "nobody listening"); }
        }

        static void Snapshot(T t)
        {
            var sys = new MemorySystem();
            var history = new HistoryStore(Path.Combine(t.TempFolder(), "history.json"));
            var engine = new Engine(sys, history);
            ShareSnapshot snap = ShareSnapshots.Build(engine, Catalog.All, "0123456789abcdef0123456789abcdef", "PC", "1.16.0", "Windows 11", null);
            t.Equal(Catalog.All.Count, snap.Tweaks.Count, "every tweak listed");
            var states = new HashSet<string> { "on", "off", "partly", "unavailable", "unknown" };
            t.Check(snap.Tweaks.All(x => states.Contains(x.State)), "states are known words");
            t.Check(snap.Tweaks.All(x => !x.ByTweakBench), "nothing changed by Tweak Bench yet");
            string json = Json.Serialize(snap);
            var back = Json.Deserialize<ShareSnapshot>(json);
            t.Check(back.Tweaks.Count == snap.Tweaks.Count && back.Name == "PC", "snapshot JSON round trip");
            t.Check(ShareSnapshots.Hardware(sys) != null, "hardware never throws");
            t.Equal("partly", ShareSnapshots.StateText(TweakState.Partial), "state text");
        }

        static Tweak Tw(string id) { return new Tweak { Id = id, Category = id.Split('.')[0], Title = id }; }

        static void Comparing(T t)
        {
            var tweaks = new Dictionary<string, Tweak>();
            foreach (string id in new[] { "x.same", "x.copy", "x.default-there", "performance.turn-off-hibernation", "x.unavailable", "x.unknown", "x.off-there" })
                tweaks[id] = Tw(id);
            var here = new Dictionary<string, TweakState>
            {
                { "x.same", TweakState.On }, { "x.copy", TweakState.Off }, { "x.default-there", TweakState.On }, { "performance.turn-off-hibernation", TweakState.Off },
                { "x.unavailable", TweakState.Unavailable }, { "x.unknown", TweakState.Unknown }, { "x.off-there", TweakState.Partial },
            };
            var theirs = new ShareSnapshot
            {
                Name = "STUDIO",
                Tweaks =
                {
                    new ShareTweak { Id = "x.same", State = "on", ByTweakBench = true },
                    new ShareTweak { Id = "x.default-there", State = "off" },
                    new ShareTweak { Id = "x.copy", State = "on", ByTweakBench = true },
                    new ShareTweak { Id = "performance.turn-off-hibernation", State = "on", ByTweakBench = true },
                    new ShareTweak { Id = "x.unavailable", State = "on", ByTweakBench = true },
                    new ShareTweak { Id = "x.unknown", State = "on", ByTweakBench = true },
                    new ShareTweak { Id = "x.off-there", State = "off", ByTweakBench = true },
                    new ShareTweak { Id = "x.partly-there", State = "partly" },
                    new ShareTweak { Id = "x.newer", State = "on" },
                },
            };
            Func<string, Tweak> find = id => { Tweak tw; return tweaks.TryGetValue(id, out tw) ? tw : null; };
            Func<Tweak, TweakStatus> status = tw => new TweakStatus { Tweak = tw, State = here[tw.Id], Reason = here[tw.Id] == TweakState.Unavailable ? "Needs Enterprise." : null };
            ShareComparison c = ShareCompare.Compare(theirs, find, status);
            t.Equal(1, c.Same, "same counted");
            t.Equal(1, c.NotHere, "newer tweak counted");
            t.Equal(1, c.NotThere, "partly there counted");
            t.Equal(6, c.Diffs.Count, "differences");
            Func<string, ShareDiff> d = id => c.Diffs.First(x => x.Tweak.Id == id);
            t.Check(d("x.copy").Suggested && d("x.copy").TurnOn && d("x.copy").CanApply, "set with Tweak Bench there: ticked");
            t.Check(!d("x.default-there").Suggested && !d("x.default-there").TurnOn && d("x.default-there").Note.Contains("Windows' own setting"), "Windows default there: not ticked");
            t.Check(d("performance.turn-off-hibernation").Hardware && !d("performance.turn-off-hibernation").Suggested, "hardware-specific: flagged, not ticked");
            t.Check(!d("x.unavailable").CanApply && d("x.unavailable").Note.Contains("Needs Enterprise"), "unavailable here");
            t.Check(!d("x.unknown").Suggested && d("x.unknown").CanApply, "unknown here: not ticked");
            t.Check(d("x.off-there").Suggested && !d("x.off-there").TurnOn, "partly here, off there: ticked to turn off");
            t.Equal("x.copy", c.Diffs[0].Tweak.Id, "suggested first, in the other PC's order");
            t.Equal("x.unavailable", c.Diffs.Last().Tweak.Id, "unavailable last");

            var plan = ShareComparison.Plan(c.Diffs);
            t.Check(plan.Count == 5 && !plan[0].TurnOn && plan.Last().TurnOn, "plan: offs first, unavailable left out");
            Profile p = c.ToProfile("From STUDIO", c.Diffs.Where(x => x.Suggested));
            t.Check(p.Name == "From STUDIO" && p.Machine == "STUDIO" && p.Tweaks.Count == 2 && p.Tweaks.Any(x => x.Id == "x.copy" && x.On), "profile of the ticked settings");

            var none = ShareCompare.Compare(new ShareSnapshot { Name = "X", Tweaks = { new ShareTweak { Id = "x.same", State = "on" } } }, find, status);
            t.Check(none.Diffs.Count == 0 && none.Same == 1, "nothing differs");

            // The demo snapshot compares against the demo PC.
            var demo = MemorySystem.Demo();
            var engine = new Engine(demo, new HistoryStore(Path.Combine(t.TempFolder(), "h.json")));
            var dc = ShareCompare.Compare(ShareSnapshots.Demo(Catalog.All, tw => engine.Status(tw).State), Catalog.Find, tw => engine.Status(tw));
            t.Check(dc.Diffs.Count > 0 && dc.Diffs.Any(x => x.Suggested) && dc.Diffs.Any(x => x.Hardware), "demo has ticked and hardware rows");
            t.Equal<string>(null, ShareHardware.Note("explorer.show-extensions"), "ordinary tweak is portable");
        }

        static void Firewall(T t)
        {
            string add = ShareFirewall.AddArgs(ShareFirewall.RuleTcp, "TCP", @"C:\Program Files\Tweak Bench\Tweak Bench.exe");
            t.Check(add.Contains("name=\"Tweak Bench sharing (TCP)\"") && add.Contains("program=\"C:\\Program Files\\Tweak Bench\\Tweak Bench.exe\""), "quoted name and program");
            t.Check(add.Contains("dir=in") && add.Contains("localport=47630") && add.Contains("remoteip=localsubnet") && add.Contains("profile=private,domain"), "inbound, local subnet, private networks");

            var sys = new MemorySystem();
            sys.RunHandler = (file, args) => new ProcessResult { ExitCode = args.Contains("show rule") ? 1 : 0 };
            t.Check(!ShareFirewall.Exists(sys), "missing rule");
            t.Equal<string>(null, ShareFirewall.Allow(sys, @"C:\TB\Tweak Bench.exe"), "rule added");
            t.Equal(2, sys.Commands.Count(cmd => cmd.Contains("add rule")), "two rules added");
            t.Equal(2, sys.Commands.Count(cmd => cmd.Contains("delete rule")), "old rules replaced");
            t.Check(sys.Commands.All(cmd => cmd.IndexOf("netsh.exe", StringComparison.OrdinalIgnoreCase) >= 0), "only netsh runs");
            sys.RunHandler = (file, args) => new ProcessResult { ExitCode = 0 };
            t.Check(ShareFirewall.Exists(sys), "rule present");
            sys.RunHandler = (file, args) => new ProcessResult { ExitCode = args.Contains("add rule") ? 1 : 0, Output = "The requested operation requires elevation." };
            string err = ShareFirewall.Allow(sys, @"C:\TB\Tweak Bench.exe");
            t.Check(err != null && err.Contains("elevation"), "failure explained");
            sys.RunHandler = (file, args) => new ProcessResult { ExitCode = 0, Output = "Wi-Fi\r\nWi-Fi\r\n\r\nEthernet 2\r\n" };
            var pub = ShareFirewall.PublicNetworks(sys);
            t.Check(pub.Count == 2 && pub[0] == "Wi-Fi" && pub[1] == "Ethernet 2", "public networks listed");
        }
    }
}
