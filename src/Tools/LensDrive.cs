using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;

namespace TweakBench.Tools
{
    /// <summary>Windows volume totals and the user's Recycle Bin. Query on a worker thread.</summary>
    public sealed class LensDrive
    {
        public string Root;
        public string VolumeId = "";
        public bool Fixed;
        public long Total = -1, Free = -1, BinBytes = -1, BinCount = -1;

        // Tweak Bench targets x64. In shellapi.h the one-byte packing applies only to 32-bit callers.
        [StructLayout(LayoutKind.Sequential)]
        struct BinInfo { public uint Size; public long Bytes, Count; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHQueryRecycleBinW(string root, ref BinInfo info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder volume, int capacity);
        [DllImport("kernel32.dll")]
        static extern bool SetThreadErrorMode(uint flags, out uint previous);
        [DllImport("kernel32.dll")]
        static extern uint GetThreadErrorMode();

        static string Identify(string root)
        {
            var buffer = new StringBuilder(64);
            return GetVolumeNameForVolumeMountPointW(root, buffer, buffer.Capacity) ? ParseId(buffer.ToString()) : "";
        }

        internal static string ParseId(string path)
        {
            const string prefix = @"\\?\Volume{";
            if (path == null || path.Length != prefix.Length + 38 || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith(@"}\", StringComparison.Ordinal)) return "";
            return Guid.TryParseExact(path.Substring(prefix.Length, 36), "D", out var id) && id != Guid.Empty ? id.ToString("D") : "";
        }

        public static LensDrive[] Read() => Read(CancellationToken.None);

        public static LensDrive[] Read(CancellationToken token)
        {
            var result = new List<LensDrive>();
            token.ThrowIfCancellationRequested();
            // Avoid an insert-media dialog for disconnected card readers. Restore the worker's own setting.
            bool changed = SetThreadErrorMode(GetThreadErrorMode() | 1, out uint previous);
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        DriveType kind = drive.DriveType;
                        if (kind != DriveType.Fixed && kind != DriveType.Removable) continue;
                        if (!drive.IsReady) continue;
                        var row = new LensDrive { Root = drive.Name, Fixed = kind == DriveType.Fixed };
                        result.Add(row);
                        string id = Identify(row.Root);
                        row.Total = drive.TotalSize;
                        row.Free = drive.TotalFreeSpace;
                        var bin = new BinInfo { Size = (uint)Marshal.SizeOf(typeof(BinInfo)) };
                        if (SHQueryRecycleBinW(row.Root, ref bin) == 0 && bin.Bytes >= 0 && bin.Count >= 0)
                        {
                            row.BinBytes = bin.Bytes;
                            row.BinCount = bin.Count;
                        }
                        // An unplug/reconnect during the queries could mix two disks in the same row.
                        if (id == Identify(row.Root)) row.VolumeId = id;
                        else row.Total = row.Free = row.BinBytes = row.BinCount = -1;
                    }
                    // A drive may be unplugged or locked at any point. Keep any readings that succeeded.
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (SecurityException) { }
                }
            }
            finally { if (changed) SetThreadErrorMode(previous, out _); }
            return result.ToArray();
        }

        static string Value(long n) => n < 0 ? "unknown" : n.ToString("N0");

        public static string Compare(LensDrive[] before, LensDrive[] after)
        {
            var text = new StringBuilder();
            var volumes = new Dictionary<Guid, string>();
            foreach (var a in before ?? Array.Empty<LensDrive>())
            {
                text.Append(a.Root).Append("  ");
                var b = after?.FirstOrDefault(d => string.Equals(d.Root, a.Root, StringComparison.OrdinalIgnoreCase));
                if (b == null || !Guid.TryParseExact(a.VolumeId, "D", out var id) || id == Guid.Empty ||
                    !Guid.TryParseExact(b.VolumeId, "D", out var current) || current != id)
                {
                    text.AppendLine("Change unknown. Volume missing, changed or unverified.");
                    continue;
                }
                if (volumes.TryGetValue(id, out string alias))
                {
                    text.AppendLine("Same volume as " + alias);
                    continue;
                }
                volumes.Add(id, a.Root);
                string net = a.Free < 0 || b.Free < 0 ? "unknown" : (b.Free > a.Free ? "+" : "") + (b.Free - a.Free).ToString("N0");
                text.Append("Free bytes  ").Append(Value(a.Free)).Append(" → ").Append(Value(b.Free)).Append(" (net ").Append(net).Append(")")
                    .Append("   ·   Bin bytes  ").Append(Value(a.BinBytes)).Append(" → ").Append(Value(b.BinBytes))
                    .Append("   ·   Bin items  ").Append(Value(a.BinCount)).Append(" → ").AppendLine(Value(b.BinCount));
            }
            if (text.Length == 0) return "No earlier drive readings to compare.";
            return text.Append("Net changes include concurrent activity. They cannot isolate space freed by one action. Bin contents still occupy space.").ToString();
        }
    }
}
