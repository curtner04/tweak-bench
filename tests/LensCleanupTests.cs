using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using TweakBench.Tools;

namespace TweakBench.Tools
{
    // Only the test assembly can substitute a synthetic LocalAppData.
    public static partial class LensCleanup
    {
        internal static LensPlan PreviewAt(string root, string[] paths, CancellationToken token) =>
            Prepare(root, paths, token);
    }
}

namespace TweakBench.Tests
{
    public static class LensCleanupTests
    {
        static readonly CancellationToken None = CancellationToken.None;

        static string Fixture(string root, string name, byte[] bytes)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
            File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-3));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
            return path;
        }

        static string Crash(string root, int id)
        {
            var data = new byte[16384];
            Array.Copy(new byte[] { 77, 68, 77, 80, 0x93, 0xa7, 0, 0, 1, 0, 0, 0, 32 }, data, 13);
            return Fixture(root, @"CrashDumps\Fixture.exe." + id + ".dmp", data);
        }

        static LensPlan Plan(string root, params string[] paths) => LensCleanup.PreviewAt(root, paths, None);
        static LensReport Apply(LensPlan plan) => LensCleanup.Apply(plan, None);

        // Unlike symlink creation, a directory junction works without developer mode.
        static bool Junction(string link, string target)
        {
            Directory.CreateDirectory(link);
            using (var dir = CreateFileW(link, 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            using (var bytes = new MemoryStream())
            using (var output = new BinaryWriter(bytes))
            {
                if (dir.IsInvalid) return false;
                string substitute = @"\??\" + target;
                byte[] names = Encoding.Unicode.GetBytes(substitute + "\0" + target + "\0");
                output.Write(0xA0000003u); // IO_REPARSE_TAG_MOUNT_POINT
                output.Write((ushort)(8 + names.Length));
                output.Write((ushort)0);
                output.Write((ushort)0);
                output.Write((ushort)(substitute.Length * 2));
                output.Write((ushort)(substitute.Length * 2 + 2));
                output.Write((ushort)(target.Length * 2));
                output.Write(names);
                uint count;
                return SetReparse(dir, 0x900a4, bytes.ToArray(), (uint)bytes.Length, IntPtr.Zero, 0, out count, IntPtr.Zero);
            }
        }

        public static void Run(T t)
        {
            string root = t.TempFolder();
            var data = new byte[400000];
            new Random(27).NextBytes(data);
            string sha;
            using (var algorithm = SHA512.Create()) sha = BitConverter.ToString(algorithm.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            string blob = @"npm-cache\_cacache\content-v2\sha512\" + sha.Substring(0, 2) + "\\" + sha.Substring(2, 2) + "\\" + sha.Substring(4);
            string valid = Fixture(root, blob, data);
            string broken = Fixture(root, blob.Substring(0, blob.Length - 124) + new string('f', 124), data);
            string dump = Crash(root, 11), unselected = Crash(root, 12);
            t.Check(!LensCleanup.Eligible(valid), "fixture cannot be selected against the real LocalAppData");
            var plan = Plan(root, valid, dump, broken, valid, dump.ToUpperInvariant());
            var preview = plan.Files;
            t.Equal(3, preview.Length, "repeated paths counted once");
            t.Equal("", preview[0].Reason, "cache path and SHA-512 match");
            t.Equal("", preview[1].Reason, "minidump recognized");
            t.Check(preview[2].Reason.Contains("digest"), "altered npm blob refused");
            t.Check(preview.All(f => File.Exists(f.Path)), "preview does not remove anything");
            t.Check(preview[0].Allocated > 0 && preview[1].Allocated > 0, "physical allocation recorded");
            var alternate = Plan(root, unselected);
            preview[0] = alternate.Files[0];
            t.Equal(valid, plan.Files[0].Path, "caller cannot change an existing confirmation");

            var report = Apply(plan);
            t.Equal(2, report.Removed, "only verified, explicitly selected files removed");
            t.Equal(1, report.Skipped, "invalid blob skipped");
            t.Equal(0, report.Unconfirmed, "removals verified after handle close");
            t.Equal((long)data.Length + 16384, report.RemovedBytes, "removed logical total");
            t.Equal(plan.Files.Take(2).Sum(f => f.Allocated), report.RemovedAllocated, "removed allocation total");
            t.Equal((long)data.Length, report.SkippedBytes, "known skipped bytes counted separately");
            t.Check(report.Drives.Length == 1 && report.Drives[0].Before >= 0 && report.Drives[0].After >= 0,
                "independent free-space samples (concurrent changes allowed)");
            string summary = report.Summary();
            t.Check(summary.Contains("3 files selected") && summary.Contains("Removed  2 files") &&
                summary.Contains("Skipped  1 file") && summary.Contains("Kept  0 files") &&
                summary.Contains("Unconfirmed  0 files") && !summary.Contains(root), "report counts without per-file paths");
            t.Check(summary.Contains(report.RemovedBytes.ToString("N0") + " logical bytes") &&
                summary.Contains(report.RemovedAllocated.ToString("N0") + " allocated bytes") &&
                summary.Contains("Recycle Bin unchanged") && summary.Contains("0 bytes sent") && summary.Contains("concurrent activity"),
                "report distinguishes sizes from free space and Recycle Bin impact");
            t.Check(LensReport.DriveLine("X", 100, 120).Contains("free before 100 bytes  ·  after 120 bytes  ·  net change +20 bytes") &&
                LensReport.DriveLine("X", 120, 100).EndsWith("net change " + (-20L).ToString("N0") + " bytes") &&
                LensReport.DriveLine("X", 120, 120).EndsWith("net change 0 bytes") &&
                LensReport.DriveLine("X", -1, 100).EndsWith("net change unknown"), "signed net free-space deltas and unknown values");
            var uncertain = new LensReport(report.Drives, new[] { new LensOutcome(plan.Files[0], "Unconfirmed", "pending") }, false);
            t.Check(uncertain.Removed == 0 && uncertain.UnconfirmedBytes == data.Length &&
                uncertain.Summary().Contains("Unconfirmed  1 file") && uncertain.Summary().Contains("Rescan"),
                "unconfirmed outcomes never count as removed");
            t.Check(!File.Exists(valid) && !File.Exists(dump) && File.Exists(broken) && File.Exists(unselected), "only planned paths affected");
            t.Check(Directory.Exists(Path.GetDirectoryName(valid)), "parent directory retained");
            t.Equal(2, Apply(plan).Kept, "one confirmation cannot run twice");

            var stopped = new CancellationToken(true);
            t.Throws<OperationCanceledException>(() => LensCleanup.PreviewAt(root, new[] { unselected }, stopped), "cancelled preview");
            var cancelled = LensCleanup.Apply(alternate, stopped);
            t.Equal(1, cancelled.Kept, "stopped before removal");
            t.Equal(16384L, cancelled.KeptBytes, "kept logical total");
            t.Check(cancelled.Stopped && cancelled.Summary().Contains("Stopped by request") && cancelled.Summary().Contains("Kept  1 file"),
                "cancellation represented in copyable report");
            t.Check(File.Exists(unselected), "cancellation preserved target");

            string changed = Crash(root, 13), replaced = Crash(root, 14), busy = Crash(root, 15);
            var stale = Plan(root, changed, replaced, busy);
            DateTime oldWrite = File.GetLastWriteTimeUtc(changed);
            using (var output = File.OpenWrite(changed)) { output.Position = 256; output.WriteByte(4); }
            File.SetLastWriteTimeUtc(changed, oldWrite);
            File.Move(replaced, replaced + ".old");
            Crash(root, 14);
            File.SetCreationTimeUtc(replaced, File.GetCreationTimeUtc(replaced + ".old"));
            File.SetLastWriteTimeUtc(replaced, File.GetLastWriteTimeUtc(replaced + ".old"));
            using (var held = File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var changedReport = Apply(stale);
                t.Equal(3, changedReport.Skipped, "changed content, replacement and active reader all skipped after preview");
                t.Check(changedReport.Files.All(f => f.Status == "Skipped" && f.Reason.Length > 0 && File.Exists(f.Path)),
                    "every refusal retained with a reason");
            }

            string recent = Crash(root, 16);
            File.SetLastWriteTimeUtc(recent, DateTime.UtcNow);
            string hard = Crash(root, 17);
            t.Check(CreateHardLinkW(hard + ".other", hard, IntPtr.Zero), "created isolated hard link");
            string named = Crash(root, 18);
            using (var extra = CreateFileW(named + ":fixture", 0x40000000, 0, IntPtr.Zero, 1, 0x80, IntPtr.Zero))
                t.Check(!extra.IsInvalid, "created isolated alternate stream");
            string sparse = Crash(root, 19);
            using (var stream = File.OpenWrite(sparse))
            {
                uint bytes;
                t.Check(DeviceIoControl(stream.SafeFileHandle, 0x900c4, IntPtr.Zero, 0, IntPtr.Zero, 0, out bytes, IntPtr.Zero),
                    "marked isolated file sparse");
            }
            string[] manual = {
                recent, hard, named, sparse, Fixture(root, @"CrashDumps\Fake.exe.1.dmp", data),
                Fixture(root, @"Temp\disc.vhdx", data), Fixture(root, @"Screenshots\capture.png", data),
                Fixture(root, @"CrashDumps\save.dmp", data), Fixture(root, @"Projects\CrashDumps\Fixture.exe.87.dmp", data),
                Fixture(root, @"npm-cache\_cacache\index-v5\123", data)
            };
            var rejected = Apply(Plan(root, manual));
            t.Equal(manual.Length, rejected.Skipped, "recent, linked, ADS, sparse, unrelated and unrecognized files kept");
            t.Check(rejected.Summary().Contains("known logical bytes (unknown for ") &&
                rejected.Summary().Contains("known allocated bytes (unknown for ") &&
                rejected.Summary().Contains("No free-space measurements"), "unknown sizes and unsampled drives are explicit");
            t.Check(manual.All(File.Exists), "no rejected file removed");
            string[] invalid = { root + @"\oops\..\CrashDumps\Fixture.exe.12.dmp", unselected + ":ads", unselected + ".",
                @"\\?\" + unselected, root + @"\CrashDumps", root, null, "" };
            t.Equal(invalid.Length, Apply(Plan(root, invalid)).Skipped, "no aliases, path traversal, streams or directories");

            string linkedRoot = t.TempFolder();
            string link = Path.Combine(linkedRoot, "CrashDumps");
            string linked = Crash(linkedRoot, 12);
            var replacedParent = Plan(linkedRoot, linked);
            Directory.Move(link, link + ".old");
            t.Check(Junction(link, link + ".old"), "created synthetic junction to original file");
            try
            {
                t.Equal(1, Apply(replacedParent).Skipped, "parent replaced by reparse point after preview");
                t.Equal(1, Apply(Plan(linkedRoot, linked)).Skipped, "reparse ancestor skipped during preview");
                t.Check(File.Exists(linked), "junction target untouched");
            }
            finally { Directory.Delete(link, false); }

            // In-memory ACLs only. No changes to real account permissions.
            var user = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var security = new FileSecurity();
            security.SetOwner(user);
            security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
            t.Check(!LensCleanup.HasPersonalAccess(security, user), "admin group grants alone never qualify");
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Read, AccessControlType.Allow));
            t.Check(!LensCleanup.HasPersonalAccess(security, user), "read-only grant refused");
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Delete, AccessControlType.Allow));
            t.Check(LensCleanup.HasPersonalAccess(security, user), "owner with direct read and delete permitted");
            t.Check(!LensCleanup.HasPersonalAccess(security, admins), "other SID with full control refused");
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Delete, AccessControlType.Deny));
            t.Check(!LensCleanup.HasPersonalAccess(security, user), "deny takes precedence");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool CreateHardLinkW(string link, string source, IntPtr reserved);
        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl")]
        static extern bool SetReparse(SafeFileHandle handle, uint operation, byte[] input, uint inSize, IntPtr output,
            uint outSize, out uint transferred, IntPtr overlapped);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        static extern bool DeviceIoControl(SafeFileHandle handle, uint operation, IntPtr input, uint inSize, IntPtr output,
            uint outSize, out uint transferred, IntPtr overlapped);
    }
}
