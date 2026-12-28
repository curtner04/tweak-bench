using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using TweakBench.Core;

namespace TweakBench.Tools
{
    // Settings from my other PCs: Tweak Bench on another PC on the same network shows which settings it has, so they can be copied here.
    //
    // Security model (see DESIGN.md, "Other PCs"):
    // - Read-only: a PC only ever answers "these are my settings". Nothing on the network can change a PC; copying happens on the PC
    //   that asks, through the normal Review & apply.
    // - Paired only: a PC answers only PCs it was paired with. Pairing needs a 6-digit code shown on the PC being paired with, typed on
    //   the other one, valid for 5 minutes and one try. The code is checked with SPAKE2 (a password-authenticated key exchange), so
    //   somebody watching the network learns nothing that lets them test codes offline. Each pair keeps its own random 256-bit key
    //   (DPAPI-protected, machine-local, never carried by Export / import). Every request proves the key both ways, and the answer is
    //   encrypted (AES-256-CBC) and authenticated (HMAC-SHA256) with a key fresh for that request.
    // - Local network only: the agent answers addresses on private, link-local and loopback ranges, and the firewall rule is limited to
    //   the local subnet on private and domain networks.

    public static class ShareNet
    {
        /// <summary>UDP (discovery) and TCP (requests) port.</summary>
        public const int Port = 47630;
        public const int Protocol = 1;
        /// <summary>How long a pairing code works.</summary>
        public const int PairingMinutes = 5;

        /// <summary>True for loopback, private (10/8, 172.16/12, 192.168/16), link-local, carrier-grade NAT and IPv6 ULA / link-local addresses.</summary>
        public static bool IsLocal(IPAddress a)
        {
            if (a == null) return false;
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (IPAddress.IsLoopback(a)) return true;
            if (a.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = a.GetAddressBytes();
                return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)
                    || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
            }
            if (a.AddressFamily == AddressFamily.InterNetworkV6)
            {
                byte[] b = a.GetAddressBytes();
                return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || (b[0] & 0xFE) == 0xFC;
            }
            return false;
        }
    }

    /// <summary>A friendly error for the page (the text is shown as it is).</summary>
    public sealed class ShareException : Exception
    {
        /// <summary>not-pairing, wrong-code, not-paired, no-answer, refused, bad-answer.</summary>
        public readonly string Code;
        public ShareException(string code, string message) : base(message) { Code = code ?? ""; }
    }

    /// <summary>Where sharing keeps its files: next to the data folder, so Export / import never carries this PC's identity or keys.</summary>
    public static class SharePaths
    {
        public static string Folder { get { return Path.Combine(Path.GetDirectoryName(Paths.Data.TrimEnd('\\', '/')), "sharing"); } }
    }

    /// <summary>Serialises read-modify-write of the sharing files between the app and the agent (a lock file, so elevation does not matter).</summary>
    public static class ShareLock
    {
        public static T Run<T>(string folder, Func<T> work)
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "sharing.lock");
            FileStream held = null;
            for (int i = 0; i < 100 && held == null; i++)
            {
                try { held = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { Thread.Sleep(50); }
            }
            try { return work(); }
            finally { if (held != null) held.Dispose(); }
        }

        public static void Run(string folder, Action work) { Run(folder, () => { work(); return 0; }); }
    }

    /// <summary>This PC's sharing id: random, kept in identity.json, and made again when the file was copied from another PC.</summary>
    public sealed class ShareIdentity
    {
        public int Schema = 1;
        public string Id = "";
        /// <summary>Windows MachineGuid when the id was made (so a copied folder does not pose as the old PC).</summary>
        public string MachineId = "";

        public static ShareIdentity Load(string folder, string machineId)
        {
            return ShareLock.Run(folder, () =>
            {
                string file = Path.Combine(folder, "identity.json");
                ShareIdentity id = null;
                try { string text = AtomicFile.ReadAllTextOrNull(file); if (text != null) id = Json.Deserialize<ShareIdentity>(text); } catch (Exception) { }
                if (id != null && IsId(id.Id) && (string.IsNullOrEmpty(machineId) || string.Equals(id.MachineId ?? "", machineId, StringComparison.OrdinalIgnoreCase))) return id;
                id = new ShareIdentity { Id = ShareCrypto.NewId(), MachineId = machineId ?? "" };
                try { AtomicFile.WriteAllText(file, Json.SerializeIndented(id)); } catch (Exception) { }
                return id;
            });
        }

        /// <summary>32 lowercase hex digits.</summary>
        public static bool IsId(string s)
        {
            return s != null && s.Length == 32 && s.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
        }
    }

    /// <summary>A PC this one is paired with.</summary>
    public sealed class SharePeer
    {
        public string Id = "", Name = "";
        /// <summary>The pair's key, DPAPI-protected for this Windows user (base64).</summary>
        public string Key = "";
        public string PairedUtc = "", LastSeenUtc = "", Address = "";

        [ScriptIgnore] public DateTime Paired { get { return ParseUtc(PairedUtc); } }
        [ScriptIgnore] public DateTime LastSeen { get { return ParseUtc(LastSeenUtc); } }

        internal static DateTime ParseUtc(string text)
        {
            DateTime t;
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t) ? t.ToUniversalTime() : DateTime.MinValue;
        }
    }

    public sealed class SharePeerFile
    {
        public int Schema = 1;
        public List<SharePeer> Peers = new List<SharePeer>();
    }

    /// <summary>peers.json: the paired PCs. Keys are protected with DPAPI (current user), so a copied file is useless elsewhere.</summary>
    public sealed class PeerStore
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TweakBench.Sharing.PeerKey.v1");
        public readonly string Folder;
        public PeerStore(string folder) { Folder = folder; }

        string FilePath { get { return Path.Combine(Folder, "peers.json"); } }

        SharePeerFile ReadFile()
        {
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(FilePath);
                var f = text == null ? null : Json.Deserialize<SharePeerFile>(text);
                if (f != null && f.Peers != null) { f.Peers.RemoveAll(p => p == null || !ShareIdentity.IsId(p.Id)); return f; }
            }
            catch (Exception) { }
            return new SharePeerFile();
        }

        void WriteFile(SharePeerFile f) { AtomicFile.WriteAllText(FilePath, Json.SerializeIndented(f)); }

        public List<SharePeer> List() { return ShareLock.Run(Folder, () => ReadFile().Peers.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList()); }

        public SharePeer Find(string id)
        {
            if (!ShareIdentity.IsId(id)) return null;
            return List().FirstOrDefault(p => p.Id == id);
        }

        /// <summary>The pair's key, or null when it cannot be read (another Windows user, or the file came from another PC).</summary>
        public static byte[] KeyOf(SharePeer peer)
        {
            try
            {
                byte[] key = ProtectedData.Unprotect(Convert.FromBase64String(peer.Key), Entropy, DataProtectionScope.CurrentUser);
                return key.Length == 32 ? key : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Adds the peer, or replaces the one with the same id.</summary>
        public SharePeer Save(string id, string name, byte[] key, string address)
        {
            if (!ShareIdentity.IsId(id)) throw new ArgumentException("Bad peer id.");
            if (key == null || key.Length != 32) throw new ArgumentException("Bad key.");
            var peer = new SharePeer
            {
                Id = id, Name = ShareText.CleanName(name), Address = address ?? "",
                Key = Convert.ToBase64String(ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser)),
                PairedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            ShareLock.Run(Folder, () =>
            {
                var f = ReadFile();
                f.Peers.RemoveAll(p => p.Id == id);
                f.Peers.Add(peer);
                WriteFile(f);
            });
            return peer;
        }

        public bool Remove(string id)
        {
            return ShareLock.Run(Folder, () =>
            {
                var f = ReadFile();
                int n = f.Peers.RemoveAll(p => p.Id == id);
                if (n > 0) WriteFile(f);
                return n > 0;
            });
        }

        /// <summary>Notes the peer's latest name and address after a request that proved the key.</summary>
        public void Seen(string id, string name, string address)
        {
            try
            {
                ShareLock.Run(Folder, () =>
                {
                    var f = ReadFile();
                    var p = f.Peers.FirstOrDefault(x => x.Id == id);
                    if (p == null) return;
                    if (!string.IsNullOrWhiteSpace(name)) p.Name = ShareText.CleanName(name);
                    if (!string.IsNullOrWhiteSpace(address)) p.Address = address;
                    p.LastSeenUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                    WriteFile(f);
                });
            }
            catch (Exception) { }
        }
    }

    /// <summary>pairing.json: the code this PC shows while it waits to be paired, and how the last try went.</summary>
    public sealed class PairingState
    {
        public string Code = "", ExpiresUtc = "";
        /// <summary>"" (waiting or closed), trying, paired, wrong-code.</summary>
        public string Result = "";
        public string PeerName = "", ResultUtc = "";

        [ScriptIgnore] public DateTime Expires { get { return SharePeer.ParseUtc(ExpiresUtc); } }
        public bool IsOpen(DateTime nowUtc) { return Code.Length == 6 && Expires > nowUtc; }
    }

    public static class PairingWindow
    {
        static string FilePath(string folder) { return Path.Combine(folder, "pairing.json"); }

        public static PairingState Read(string folder)
        {
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(FilePath(folder));
                var s = text == null ? null : Json.Deserialize<PairingState>(text);
                if (s != null) { s.Code = s.Code ?? ""; s.Result = s.Result ?? ""; s.PeerName = s.PeerName ?? ""; return s; }
            }
            catch (Exception) { }
            return new PairingState();
        }

        static void Write(string folder, PairingState s) { AtomicFile.WriteAllText(FilePath(folder), Json.SerializeIndented(s)); }

        /// <summary>Makes a new code, valid for <see cref="ShareNet.PairingMinutes"/> minutes and one try.</summary>
        public static PairingState Open(string folder, DateTime nowUtc)
        {
            var s = new PairingState { Code = ShareCrypto.Code6(), ExpiresUtc = nowUtc.AddMinutes(ShareNet.PairingMinutes).ToString("o", CultureInfo.InvariantCulture) };
            ShareLock.Run(folder, () => Write(folder, s));
            return s;
        }

        public static void Close(string folder)
        {
            try { ShareLock.Run(folder, () => { var s = Read(folder); if (s.Code.Length == 0) return; s.Code = ""; Write(folder, s); }); } catch (Exception) { }
        }

        /// <summary>The agent: the code when this PC is waiting to be paired (null otherwise). Using it closes the window: one try per code.</summary>
        public static string Take(string folder, DateTime nowUtc)
        {
            return ShareLock.Run(folder, () =>
            {
                var s = Read(folder);
                if (!s.IsOpen(nowUtc)) return null;
                string code = s.Code;
                s.Code = ""; s.Result = "trying"; s.ResultUtc = nowUtc.ToString("o", CultureInfo.InvariantCulture);
                Write(folder, s);
                return code;
            });
        }

        public static void Finish(string folder, string result, string peerName)
        {
            try
            {
                ShareLock.Run(folder, () =>
                {
                    var s = Read(folder);
                    s.Code = ""; s.Result = result ?? ""; s.PeerName = ShareText.CleanName(peerName);
                    s.ResultUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                    Write(folder, s);
                });
            }
            catch (Exception) { }
        }

        /// <summary>"482 913".</summary>
        public static string Pretty(string code) { return code != null && code.Length == 6 ? code.Substring(0, 3) + " " + code.Substring(3) : code ?? ""; }

        /// <summary>Digits only (spaces and dashes typed by the user are dropped).</summary>
        public static string Normalize(string typed) { return new string((typed ?? "").Where(c => c >= '0' && c <= '9').ToArray()); }
    }

    public static class ShareText
    {
        /// <summary>A PC name from the network: printable, at most 64 characters.</summary>
        public static string CleanName(string name)
        {
            string s = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (s.Length > 64) s = s.Substring(0, 64);
            return s.Length == 0 ? "Unnamed PC" : s;
        }
    }

    public static class ShareCrypto
    {
        static readonly RandomNumberGenerator rng = RandomNumberGenerator.Create();

        public static byte[] Random(int n)
        {
            var b = new byte[n];
            lock (rng) rng.GetBytes(b);
            return b;
        }

        public static string NewId() { return Hex(Random(16)); }

        /// <summary>A uniformly random 6-digit code ("000000" to "999999").</summary>
        public static string Code6()
        {
            uint v;
            do { v = BitConverter.ToUInt32(Random(4), 0); } while (v >= 4294000000u);   // 4294 x 1,000,000: no bias
            return (v % 1000000u).ToString("000000", CultureInfo.InvariantCulture);
        }

        public static string Hex(byte[] b) { return string.Concat(b.Select(x => x.ToString("x2", CultureInfo.InvariantCulture))); }
        public static byte[] Utf8(string s) { return Encoding.UTF8.GetBytes(s ?? ""); }

        /// <summary>Each part with a 4-byte length in front, so different splits never give the same bytes.</summary>
        public static byte[] Join(params byte[][] parts)
        {
            using (var ms = new MemoryStream())
            {
                foreach (byte[] p in parts)
                {
                    byte[] part = p ?? new byte[0];
                    ms.WriteByte((byte)(part.Length >> 24)); ms.WriteByte((byte)(part.Length >> 16)); ms.WriteByte((byte)(part.Length >> 8)); ms.WriteByte((byte)part.Length);
                    ms.Write(part, 0, part.Length);
                }
                return ms.ToArray();
            }
        }

        public static byte[] Hmac(byte[] key, params byte[][] parts) { using (var h = new HMACSHA256(key)) return h.ComputeHash(Join(parts)); }
        public static byte[] Hmac(byte[] key, string label, params byte[][] parts) { return Hmac(key, new[] { Utf8(label) }.Concat(parts).ToArray()); }
        public static byte[] Sha256(params byte[][] parts) { using (var h = SHA256.Create()) return h.ComputeHash(Join(parts)); }

        /// <summary>Compares in constant time.</summary>
        public static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        /// <summary>Encrypts and authenticates: AES-256-CBC with a random IV, then HMAC-SHA256 over the IV and the cipher text.</summary>
        public static void Seal(byte[] sessionKey, byte[] plain, out byte[] iv, out byte[] cipher, out byte[] mac)
        {
            byte[] encKey = Hmac(sessionKey, "encrypt"), macKey = Hmac(sessionKey, "authenticate");
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.Key = encKey;
                iv = Random(16); aes.IV = iv;
                using (var enc = aes.CreateEncryptor()) cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
            }
            mac = Hmac(macKey, "sealed", iv, cipher);
        }

        /// <summary>The plain bytes, or a CryptographicException when the message was changed or the key is wrong.</summary>
        public static byte[] Open(byte[] sessionKey, byte[] iv, byte[] cipher, byte[] mac)
        {
            byte[] encKey = Hmac(sessionKey, "encrypt"), macKey = Hmac(sessionKey, "authenticate");
            if (iv == null || iv.Length != 16 || cipher == null || !Same(mac, Hmac(macKey, "sealed", iv, cipher))) throw new CryptographicException("The answer did not pass its check.");
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.Key = encKey; aes.IV = iv;
                using (var dec = aes.CreateDecryptor()) return dec.TransformFinalBlock(cipher, 0, cipher.Length);
            }
        }
    }

    /// <summary>
    /// SPAKE2 over the RFC 3526 2048-bit MODP group (generator 2, prime-order subgroup q = (p - 1) / 2). M and N are fixed group elements
    /// made by hashing labels and squaring, so nobody knows their discrete logs. The client sends X = g^x * M^w, the server Y = g^y * N^w,
    /// where w comes from the pairing code; both get K = g^xy only when they used the same code.
    /// </summary>
    public sealed class Spake2
    {
        const string PrimeHex =
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7EDEE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3BE39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA051015728E5A8AACAA68FFFFFFFFFFFFFFFF";
        public const int Bytes = 256;
        public static readonly BigInteger P = BigInteger.Parse("0" + PrimeHex, NumberStyles.HexNumber);
        public static readonly BigInteger Q = (P - 1) / 2;
        static readonly BigInteger G = 2;
        public static readonly BigInteger M = HashToGroup("TweakBench SPAKE2 M"), N = HashToGroup("TweakBench SPAKE2 N");

        readonly bool client;
        readonly BigInteger w, secret;
        /// <summary>This side's message (X for the client, Y for the server), 256 bytes big-endian.</summary>
        public readonly byte[] Message;
        /// <summary>w as 32 bytes (part of the transcript).</summary>
        public readonly byte[] WBytes;

        public Spake2(bool isClient, string code)
        {
            client = isClient;
            WBytes = ShareCrypto.Sha256(ShareCrypto.Utf8("TweakBench pairing code v1"), ShareCrypto.Utf8(PairingWindow.Normalize(code)));
            w = FromBytes(WBytes) % Q;
            BigInteger s;
            do { s = FromBytes(ShareCrypto.Random(32)); } while (s.IsZero);
            secret = s;
            BigInteger mask = BigInteger.ModPow(client ? M : N, w, P);
            Message = ToBytes(BigInteger.ModPow(G, secret, P) * mask % P);
        }

        /// <summary>The shared secret K (256 bytes). Throws CryptographicException for a message that is not in the group.</summary>
        public byte[] Finish(byte[] other)
        {
            if (other == null || other.Length != Bytes) throw new CryptographicException("The other PC's pairing message has the wrong length.");
            BigInteger o = FromBytes(other);
            if (!InGroup(o)) throw new CryptographicException("The other PC's pairing message is not valid.");
            // Remove the other side's mask: multiply by (N or M)^(q - w), which is its inverse in the order-q group.
            BigInteger unmask = BigInteger.ModPow(client ? N : M, (Q - w) % Q, P);
            BigInteger k = BigInteger.ModPow(o * unmask % P, secret, P);
            if (k <= BigInteger.One) throw new CryptographicException("The pairing could not agree on a key.");
            return ToBytes(k);
        }

        public static bool InGroup(BigInteger v) { return v > BigInteger.One && v < P - 1 && BigInteger.ModPow(v, Q, P).IsOne; }

        static BigInteger HashToGroup(string label)
        {
            var all = new List<byte>();
            using (var h = SHA512.Create())
                for (int i = 0; i < 5; i++) all.AddRange(h.ComputeHash(ShareCrypto.Utf8(label).Concat(new[] { (byte)i }).ToArray()));
            BigInteger v = FromBytes(all.ToArray()) % P;
            return BigInteger.ModPow(v, 2, P);
        }

        /// <summary>Big-endian unsigned bytes to a non-negative BigInteger.</summary>
        public static BigInteger FromBytes(byte[] be)
        {
            var le = new byte[be.Length + 1];
            for (int i = 0; i < be.Length; i++) le[i] = be[be.Length - 1 - i];
            return new BigInteger(le);
        }

        /// <summary>A non-negative BigInteger below 2^2048 as 256 big-endian bytes.</summary>
        public static byte[] ToBytes(BigInteger v)
        {
            byte[] le = v.ToByteArray();
            var be = new byte[Bytes];
            for (int i = 0; i < le.Length && i < Bytes; i++) be[Bytes - 1 - i] = le[i];
            return be;
        }
    }

    /// <summary>Keys and confirmations made from one SPAKE2 run.</summary>
    public sealed class PairKeys
    {
        public byte[] ClientConfirm, ServerConfirm, LongTerm;

        public static PairKeys Derive(string clientId, string serverId, byte[] x, byte[] y, byte[] k, byte[] wBytes)
        {
            byte[] th = ShareCrypto.Sha256(ShareCrypto.Utf8("TweakBench pair v1"), ShareCrypto.Utf8(clientId), ShareCrypto.Utf8(serverId), x, y, k, wBytes);
            return new PairKeys
            {
                ClientConfirm = ShareCrypto.Hmac(th, "client confirm"),
                ServerConfirm = ShareCrypto.Hmac(th, "server confirm"),
                LongTerm = ShareCrypto.Hmac(th, "pair key"),
            };
        }
    }

    /// <summary>Messages are one JSON object each, after a 4-byte big-endian length.</summary>
    public static class ShareWire
    {
        public const int MaxMessage = 8 * 1024 * 1024;

        public static void Send(Stream s, Dictionary<string, object> message)
        {
            byte[] body = Encoding.UTF8.GetBytes(Json.Serialize(message));
            var head = new[] { (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length };
            s.Write(head, 0, 4);
            s.Write(body, 0, body.Length);
            s.Flush();
        }

        public static Dictionary<string, object> Receive(Stream s)
        {
            byte[] head = ReadExactly(s, 4);
            int length = (head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3];
            if (length <= 0 || length > MaxMessage) throw new IOException("The other PC sent a message of a bad size.");
            string text = Encoding.UTF8.GetString(ReadExactly(s, length));
            var o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) as Dictionary<string, object>;
            if (o == null) throw new IOException("The other PC sent something that is not a Tweak Bench message.");
            return o;
        }

        static byte[] ReadExactly(Stream s, int n)
        {
            var b = new byte[n];
            int got = 0;
            while (got < n)
            {
                int r = s.Read(b, got, n - got);
                if (r <= 0) throw new IOException("The connection closed early.");
                got += r;
            }
            return b;
        }

        public static Dictionary<string, object> Msg(string op, params object[] pairs)
        {
            var d = new Dictionary<string, object> { { "op", op } };
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                object v = pairs[i + 1];
                d[(string)pairs[i]] = v is byte[] ? Convert.ToBase64String((byte[])v) : v;
            }
            return d;
        }

        public static string Str(Dictionary<string, object> m, string key) { return Cmd.Str(m, key); }

        public static byte[] Bytes(Dictionary<string, object> m, string key)
        {
            try { string s = Str(m, key); return s.Length == 0 ? null : Convert.FromBase64String(s); }
            catch (FormatException) { return null; }
        }

        public static Dictionary<string, object> Error(string code, string text) { return Msg("error", "code", code, "text", text); }
    }

    /// <summary>A PC that answered the network search.</summary>
    public sealed class ShareFound
    {
        public string Id = "", Name = "", Version = "", Address = "";
        /// <summary>It is showing a pairing code right now.</summary>
        public bool Pairing;
    }

    /// <summary>
    /// Answers paired PCs (the agent; tests run it on loopback with any free port). Discovery over UDP says who this is; requests over TCP
    /// are pairing (only while this PC shows a code) and "settings" (only for paired PCs, after both sides prove the pair's key).
    /// </summary>
    public sealed class ShareServer : IDisposable
    {
        public readonly string Folder;
        public readonly ShareIdentity Me;
        public readonly PeerStore Peers;
        public string Name = Environment.MachineName;
        public string Version = "";
        /// <summary>Builds this PC's settings for an answer (called on a worker thread).</summary>
        public Func<ShareSnapshot> Snapshot = () => new ShareSnapshot();
        public Action<string> Log = s => { };
        /// <summary>The background agent rechecks the Windows network profile and local permission before responding.</summary>
        internal Func<bool> MayRespond = () => true;
        /// <summary>Answer only private, link-local and loopback addresses (off only in tests that need it).</summary>
        public bool LocalOnly = true;
        public int TimeoutMs = 15000;
        /// <summary>The last paired PC that asked, and when (for the status file).</summary>
        public string LastAskedBy = "";
        public DateTime LastAsked = DateTime.MinValue;

        TcpListener tcp;
        UdpClient udp;
        volatile bool stopping;
        int open;
        public int Port { get; private set; }

        public ShareServer(string folder, ShareIdentity me)
        {
            Folder = folder;
            Me = me;
            Peers = new PeerStore(folder);
        }

        /// <summary>Starts listening (TCP, and UDP discovery on the same port when <paramref name="discovery"/>). Port 0 = any free port.</summary>
        public void Start(IPAddress address, int port, bool discovery)
        {
            // With any free port (tests), the TCP port picked may be reserved for UDP (Windows excluded port ranges): try another one.
            // Windows hands out neighbouring ports and reserves them in blocks, so the retries pick their own, spread out.
            var random = new Random(Guid.NewGuid().GetHashCode());
            for (int attempt = 0; ; attempt++)
            {
                tcp = new TcpListener(address, port == 0 && attempt > 0 ? random.Next(20000, 60000) : port);
                try
                {
                    tcp.Start(16);
                    Port = ((IPEndPoint)tcp.LocalEndpoint).Port;
                    if (!discovery) break;
                    udp = new UdpClient(new IPEndPoint(address, Port));
                    break;
                }
                catch (SocketException)
                {
                    tcp.Stop();
                    if (port != 0 || attempt >= 20) throw;
                }
            }
            new Thread(AcceptLoop) { IsBackground = true, Name = "Share TCP" }.Start();
            if (udp != null)
            {
                ShareDiscovery.IgnoreResets(udp);
                new Thread(UdpLoop) { IsBackground = true, Name = "Share UDP" }.Start();
            }
        }

        public void Dispose()
        {
            stopping = true;
            try { if (tcp != null) tcp.Stop(); } catch (Exception) { }
            try { if (udp != null) udp.Close(); } catch (Exception) { }
        }

        public Dictionary<string, object> Here()
        {
            bool pairing = PairingWindow.Read(Folder).IsOpen(DateTime.UtcNow);
            return new Dictionary<string, object> { { "tb", "here" }, { "v", ShareNet.Protocol }, { "id", Me.Id }, { "name", Name }, { "version", Version }, { "pairing", pairing } };
        }

        void UdpLoop()
        {
            while (!stopping)
            {
                try
                {
                    IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = udp.Receive(ref from);
                    if (LocalOnly && !ShareNet.IsLocal(from.Address)) continue;
                    if (!ShareDiscovery.IsQuestion(data) || stopping || !MayRespond()) continue;
                    byte[] answer = Encoding.UTF8.GetBytes(Json.Serialize(Here()));
                    udp.Send(answer, answer.Length, from);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (stopping) return; Thread.Sleep(200); }
                catch (Exception ex) { Log("Discovery: " + ex.Message); }
            }
        }

        void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient client;
                try { client = tcp.AcceptTcpClient(); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (stopping) return; Thread.Sleep(200); continue; }
                catch (InvalidOperationException) { return; }
                if (Interlocked.Increment(ref open) > 8) { Interlocked.Decrement(ref open); client.Close(); continue; }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Serve(client); }
                    finally { Interlocked.Decrement(ref open); }
                });
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                string remote = "";
                try
                {
                    var ep = (IPEndPoint)client.Client.RemoteEndPoint;
                    IPAddress a = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
                    remote = a.ToString();
                    if ((LocalOnly && !ShareNet.IsLocal(a)) || stopping || !MayRespond()) return;
                    client.ReceiveTimeout = client.SendTimeout = TimeoutMs;
                    using (NetworkStream s = client.GetStream()) Handle(s, remote);
                }
                catch (Exception ex) { Log("Request from " + remote + ": " + ex.Message); }
            }
        }

        /// <summary>One connection: a pairing or one authenticated request.</summary>
        public void Handle(Stream s, string remote)
        {
            var m = ShareWire.Receive(s);
            string op = ShareWire.Str(m, "op");
            if (op == "pair1") { Pair(s, m, remote); return; }
            if (op == "hello") { Answer(s, m, remote); return; }
            ShareWire.Send(s, ShareWire.Error("bad-request", "Tweak Bench on " + Name + " did not understand the request. Update Tweak Bench on both PCs."));
        }

        void Pair(Stream s, Dictionary<string, object> m, string remote)
        {
            string peerId = ShareWire.Str(m, "id"), peerName = ShareText.CleanName(ShareWire.Str(m, "name"));
            byte[] x = ShareWire.Bytes(m, "x");
            if (!ShareIdentity.IsId(peerId) || peerId == Me.Id || x == null)
            {
                ShareWire.Send(s, ShareWire.Error("bad-request", "The pairing request was not valid."));
                return;
            }
            string code = PairingWindow.Take(Folder, DateTime.UtcNow);
            if (code == null)
            {
                ShareWire.Send(s, ShareWire.Error("not-pairing", Name + " is not waiting to pair. On " + Name + ", open Tweak Bench > Other PCs and press Pair a new PC to get a code."));
                return;
            }
            try { PairWith(s, code, peerId, peerName, x, remote); }
            catch (Exception)
            {
                // The other PC went away part-way: the code is used up either way, so the window says so.
                if (PairingWindow.Read(Folder).Result == "trying") PairingWindow.Finish(Folder, "failed", peerName);
                throw;
            }
        }

        void PairWith(Stream s, string code, string peerId, string peerName, byte[] x, string remote)
        {
            var sp = new Spake2(false, code);
            byte[] k;
            try { k = sp.Finish(x); }
            catch (CryptographicException) { PairingWindow.Finish(Folder, "wrong-code", peerName); ShareWire.Send(s, ShareWire.Error("bad-request", "The pairing request was not valid.")); return; }
            PairKeys keys = PairKeys.Derive(peerId, Me.Id, x, sp.Message, k, sp.WBytes);
            ShareWire.Send(s, ShareWire.Msg("pair2", "id", Me.Id, "name", Name, "y", sp.Message, "confirm", keys.ServerConfirm));
            var m2 = ShareWire.Receive(s);
            if (ShareWire.Str(m2, "op") != "pair3" || !ShareCrypto.Same(ShareWire.Bytes(m2, "confirm"), keys.ClientConfirm))
            {
                PairingWindow.Finish(Folder, "wrong-code", peerName);
                Log("Pairing from " + peerName + " (" + remote + "): the code did not match.");
                ShareWire.Send(s, ShareWire.Error("wrong-code", WrongCodeText(Name)));
                return;
            }
            Peers.Save(peerId, peerName, keys.LongTerm, remote);
            PairingWindow.Finish(Folder, "paired", peerName);
            Log("Paired with " + peerName + " (" + remote + ").");
            ShareWire.Send(s, ShareWire.Msg("paired"));
        }

        internal static string WrongCodeText(string name)
        {
            return "The code did not match. Each code works once: on " + name + ", press New code and type the new one.";
        }

        void Answer(Stream s, Dictionary<string, object> m, string remote)
        {
            string peerId = ShareWire.Str(m, "id");
            byte[] na = ShareWire.Bytes(m, "na");
            SharePeer peer = ShareIdentity.IsId(peerId) ? Peers.Find(peerId) : null;
            byte[] key = peer == null ? null : PeerStore.KeyOf(peer);
            if (key == null || na == null || na.Length != 16)
            {
                ShareWire.Send(s, ShareWire.Error("not-paired", Name + " is not paired with this PC (anymore). Pair them again."));
                return;
            }
            byte[] nb = ShareCrypto.Random(16);
            ShareWire.Send(s, ShareWire.Msg("challenge", "nb", nb, "proof", ShareCrypto.Hmac(key, "server proof", na, nb, ShareCrypto.Utf8(Me.Id), ShareCrypto.Utf8(peerId))));
            var m2 = ShareWire.Receive(s);
            string what = ShareWire.Str(m2, "what");
            if (ShareWire.Str(m2, "op") != "request" || !ShareCrypto.Same(ShareWire.Bytes(m2, "mac"), ShareCrypto.Hmac(key, "client proof", na, nb, ShareCrypto.Utf8(what), ShareCrypto.Utf8(peerId))))
            {
                ShareWire.Send(s, ShareWire.Error("not-paired", "The pairing between these PCs no longer matches. Unpair and pair them again."));
                return;
            }
            byte[] session = ShareCrypto.Hmac(key, "session", na, nb);
            Peers.Seen(peerId, ShareWire.Str(m2, "name"), remote);
            LastAskedBy = peer.Name; LastAsked = DateTime.Now;
            if (what == "settings")
            {
                ShareSnapshot snap = Snapshot();
                byte[] iv, ct, mac;
                ShareCrypto.Seal(session, Encoding.UTF8.GetBytes(Json.Serialize(snap)), out iv, out ct, out mac);
                ShareWire.Send(s, ShareWire.Msg("settings", "iv", iv, "ct", ct, "mac", mac));
                Log(peer.Name + " (" + remote + ") read this PC's settings.");
            }
            else if (what == "unpair")
            {
                Peers.Remove(peerId);
                ShareWire.Send(s, ShareWire.Msg("unpaired", "mac", ShareCrypto.Hmac(session, "unpaired")));
                Log(peer.Name + " (" + remote + ") unpaired.");
            }
            else ShareWire.Send(s, ShareWire.Error("bad-request", "Tweak Bench on " + Name + " does not know that request. Update Tweak Bench on both PCs."));
        }
    }

    /// <summary>The discovery question and how to find the broadcast addresses.</summary>
    public static class ShareDiscovery
    {
        static readonly byte[] Question = Encoding.UTF8.GetBytes("{\"tb\":\"discover\",\"v\":1}");

        public static bool IsQuestion(byte[] data)
        {
            if (data == null || data.Length > 256) return false;
            try
            {
                var o = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(data)) as Dictionary<string, object>;
                return o != null && Cmd.Str(o, "tb") == "discover";
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Windows reports an earlier send to a closed port as an error on the next receive (WSAECONNRESET); turn that off
        /// (SIO_UDP_CONNRESET) so one PC that went away does not disturb the others.
        /// </summary>
        public static void IgnoreResets(UdpClient udp)
        {
            try { udp.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { }
        }

        /// <summary>The limited broadcast plus each connected IPv4 adapter's subnet broadcast (VPN adapters included; they are ignored if nobody answers).</summary>
        public static List<IPAddress> BroadcastAddresses()
        {
            var list = new List<IPAddress> { IPAddress.Broadcast };
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.IPv4Mask == null) continue;
                        byte[] ip = u.Address.GetAddressBytes(), mask = u.IPv4Mask.GetAddressBytes();
                        if (mask.All(b => b == 0)) continue;
                        var b2 = new byte[4];
                        for (int i = 0; i < 4; i++) b2[i] = (byte)(ip[i] | ~mask[i]);
                        var a = new IPAddress(b2);
                        if (!list.Contains(a)) list.Add(a);
                    }
                }
            }
            catch (Exception) { }
            return list;
        }
    }

    /// <summary>Asks other PCs: who is there, pair with a code, read settings, unpair.</summary>
    public sealed class ShareClient
    {
        public readonly ShareIdentity Me;
        public readonly PeerStore Peers;
        public readonly string Folder;
        public string Name = Environment.MachineName;
        public int Port = ShareNet.Port;
        public int TimeoutMs = 15000;

        public ShareClient(string folder, ShareIdentity me)
        {
            Folder = folder;
            Me = me;
            Peers = new PeerStore(folder);
        }

        /// <summary>Asks the local network who runs Tweak Bench sharing. Waits <paramref name="waitMs"/> for answers. This PC is left out.</summary>
        public List<ShareFound> Discover(int waitMs = 1500, IEnumerable<IPAddress> targets = null)
        {
            var found = new List<ShareFound>();
            using (var udp = new UdpClient(0))
            {
                udp.EnableBroadcast = true;
                ShareDiscovery.IgnoreResets(udp);
                byte[] q = Encoding.UTF8.GetBytes("{\"tb\":\"discover\",\"v\":1}");
                foreach (IPAddress a in (targets ?? ShareDiscovery.BroadcastAddresses()))
                {
                    try { udp.Send(q, q.Length, new IPEndPoint(a, Port)); } catch (Exception) { }
                }
                DateTime until = DateTime.UtcNow.AddMilliseconds(waitMs);
                while (true)
                {
                    int left = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                    if (left <= 0) break;
                    if (!udp.Client.Poll(left * 1000, SelectMode.SelectRead)) break;
                    IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data;
                    try { data = udp.Receive(ref from); } catch (SocketException) { continue; }
                    ShareFound f = ParseHere(data, from.Address);
                    if (f == null || f.Id == Me.Id) continue;
                    if (found.Any(x => x.Id == f.Id)) continue;
                    found.Add(f);
                }
            }
            return found.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static ShareFound ParseHere(byte[] data, IPAddress from)
        {
            try
            {
                var o = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(data)) as Dictionary<string, object>;
                if (o == null || Cmd.Str(o, "tb") != "here" || !ShareIdentity.IsId(Cmd.Str(o, "id"))) return null;
                IPAddress a = from != null && from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
                return new ShareFound { Id = Cmd.Str(o, "id"), Name = ShareText.CleanName(Cmd.Str(o, "name")), Version = Cmd.Str(o, "version"), Pairing = Cmd.Bool(o, "pairing"), Address = a == null ? "" : a.ToString() };
            }
            catch (Exception) { return null; }
        }

        TcpClient Connect(string host, string who)
        {
            var c = new TcpClient();
            try
            {
                if (!c.ConnectAsync(host, Port).Wait(Math.Min(TimeoutMs, 6000)) || !c.Connected) throw new SocketException(10060);
                c.ReceiveTimeout = c.SendTimeout = TimeoutMs;
                return c;
            }
            catch (Exception)
            {
                c.Close();
                throw new ShareException("no-answer", who + " did not answer. Check that it is on, that sharing is on in Tweak Bench there (Other PCs), and that Windows Firewall there allows it.");
            }
        }

        static void ThrowIfError(Dictionary<string, object> m)
        {
            if (ShareWire.Str(m, "op") == "error") throw new ShareException(ShareWire.Str(m, "code"), ShareWire.Str(m, "text"));
        }

        /// <summary>Pairs with the PC at <paramref name="host"/> using the code it shows. Returns the saved peer, or throws ShareException.</summary>
        public SharePeer Pair(string host, string code, string expectName = null)
        {
            string who = string.IsNullOrEmpty(expectName) ? host : expectName;
            code = PairingWindow.Normalize(code);
            if (code.Length != 6) throw new ShareException("wrong-code", "The code has 6 digits.");
            using (TcpClient c = Connect(host, who))
            using (NetworkStream s = c.GetStream())
            {
                var sp = new Spake2(true, code);
                ShareWire.Send(s, ShareWire.Msg("pair1", "id", Me.Id, "name", Name, "x", sp.Message));
                var m = ShareWire.Receive(s);
                ThrowIfError(m);
                string peerId = ShareWire.Str(m, "id"), peerName = ShareText.CleanName(ShareWire.Str(m, "name"));
                byte[] y = ShareWire.Bytes(m, "y");
                if (ShareWire.Str(m, "op") != "pair2" || !ShareIdentity.IsId(peerId) || y == null) throw new ShareException("bad-answer", who + " gave an answer Tweak Bench does not understand. Update Tweak Bench on both PCs.");
                byte[] k;
                try { k = sp.Finish(y); }
                catch (CryptographicException) { throw new ShareException("bad-answer", who + " sent a pairing answer that is not valid."); }
                PairKeys keys = PairKeys.Derive(Me.Id, peerId, sp.Message, y, k, sp.WBytes);
                if (!ShareCrypto.Same(ShareWire.Bytes(m, "confirm"), keys.ServerConfirm))
                {
                    // Tell the other PC, so its window shows the failure instead of waiting.
                    try { ShareWire.Send(s, ShareWire.Msg("pair3", "confirm", new byte[32])); ShareWire.Receive(s); } catch (Exception) { }
                    throw new ShareException("wrong-code", ShareServer.WrongCodeText(peerName));
                }
                ShareWire.Send(s, ShareWire.Msg("pair3", "confirm", keys.ClientConfirm));
                var done = ShareWire.Receive(s);
                ThrowIfError(done);
                if (ShareWire.Str(done, "op") != "paired") throw new ShareException("bad-answer", peerName + " did not finish pairing.");
                return Peers.Save(peerId, peerName, keys.LongTerm, host);
            }
        }

        /// <summary>One authenticated request. Returns the answer and the session key.</summary>
        Dictionary<string, object> Ask(SharePeer peer, string host, string what, out byte[] session)
        {
            byte[] key = PeerStore.KeyOf(peer);
            if (key == null) throw new ShareException("not-paired", "This PC cannot read its pairing with " + peer.Name + " (it was made by another Windows account or on another PC). Unpair and pair again.");
            using (TcpClient c = Connect(host, peer.Name))
            using (NetworkStream s = c.GetStream())
            {
                byte[] na = ShareCrypto.Random(16);
                ShareWire.Send(s, ShareWire.Msg("hello", "id", Me.Id, "na", na));
                var m = ShareWire.Receive(s);
                ThrowIfError(m);
                byte[] nb = ShareWire.Bytes(m, "nb");
                if (ShareWire.Str(m, "op") != "challenge" || nb == null || nb.Length != 16
                    || !ShareCrypto.Same(ShareWire.Bytes(m, "proof"), ShareCrypto.Hmac(key, "server proof", na, nb, ShareCrypto.Utf8(peer.Id), ShareCrypto.Utf8(Me.Id))))
                    throw new ShareException("not-paired", "The PC at " + host + " could not prove it is " + peer.Name + ". If " + peer.Name + " was reinstalled or reset, unpair it and pair again.");
                ShareWire.Send(s, ShareWire.Msg("request", "what", what, "name", Name, "mac", ShareCrypto.Hmac(key, "client proof", na, nb, ShareCrypto.Utf8(what), ShareCrypto.Utf8(Me.Id))));
                var answer = ShareWire.Receive(s);
                ThrowIfError(answer);
                session = ShareCrypto.Hmac(key, "session", na, nb);
                return answer;
            }
        }

        /// <summary>Reads the paired PC's settings.</summary>
        public ShareSnapshot Fetch(SharePeer peer, string host)
        {
            byte[] session;
            var m = Ask(peer, host, "settings", out session);
            if (ShareWire.Str(m, "op") != "settings") throw new ShareException("bad-answer", peer.Name + " gave an answer Tweak Bench does not understand. Update Tweak Bench on both PCs.");
            byte[] plain;
            try { plain = ShareCrypto.Open(session, ShareWire.Bytes(m, "iv"), ShareWire.Bytes(m, "ct"), ShareWire.Bytes(m, "mac")); }
            catch (CryptographicException) { throw new ShareException("bad-answer", "The answer from " + peer.Name + " did not pass its check, so it was not used."); }
            ShareSnapshot snap;
            try { snap = Json.Deserialize<ShareSnapshot>(Encoding.UTF8.GetString(plain)); }
            catch (Exception) { throw new ShareException("bad-answer", "The settings from " + peer.Name + " could not be read."); }
            if (snap == null || snap.Tweaks == null) throw new ShareException("bad-answer", "The settings from " + peer.Name + " were empty.");
            snap.Name = ShareText.CleanName(snap.Name);
            if (snap.Hardware == null) snap.Hardware = new List<ShareHardwareItem>();
            Peers.Seen(peer.Id, snap.Name, host);
            return snap;
        }

        /// <summary>Removes the pairing here, and tells the other PC to forget it too when it answers. True when the other PC confirmed.</summary>
        public bool Unpair(SharePeer peer, string host)
        {
            bool told = false;
            if (!string.IsNullOrEmpty(host))
            {
                try
                {
                    byte[] session;
                    var m = Ask(peer, host, "unpair", out session);
                    told = ShareWire.Str(m, "op") == "unpaired" && ShareCrypto.Same(ShareWire.Bytes(m, "mac"), ShareCrypto.Hmac(session, "unpaired"));
                }
                catch (Exception) { }
            }
            Peers.Remove(peer.Id);
            return told;
        }
    }
}
