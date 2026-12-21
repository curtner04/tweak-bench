using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    public static class LensScanTests
    {
        public static void Run(T t)
        {
            string root = t.TempFolder();
            string left = Directory.CreateDirectory(Path.Combine(root, "Left")).FullName;
            string right = Directory.CreateDirectory(Path.Combine(root, "Right")).FullName;
            string deep = Directory.CreateDirectory(Path.Combine(left, "Sub")).FullName;
            File.WriteAllBytes(Path.Combine(root, "r.dat"), new byte[50]);
            File.WriteAllBytes(Path.Combine(left, "small.Dat"), new byte[150]);
            File.WriteAllBytes(Path.Combine(right, "no extension"), new byte[300]);
            string largest = Path.Combine(deep, "Test λ.bin");
            File.WriteAllBytes(largest, new byte[8192]);
            DateTime modified = new DateTime(2020, 5, 4, 12, 30, 15, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(largest, modified);

            var scan = new LensScan(root + "\\", false);
            var files = new ConcurrentBag<LensEntry>();
            scan.Run(CancellationToken.None, files.Add);
            t.Check(scan.Done && !scan.Cancelled, "scan completes");
            t.Equal(7L, scan.Visited, "visit each file and folder");
            t.Equal(0L, scan.Root.Issues, "no false skips");
            t.Equal(4, files.Count, "observer gets small files too");
            t.Equal(4L, scan.Root.Files, "subtree file count");
            t.Equal(8692L, scan.Root.Bytes, "subtree bytes");
            t.Equal(-1L, scan.Root.Allocated, "fast mode does not claim on-disk bytes");
            t.Equal(largest, scan.Largest().First().Path, "largest includes nested files and Unicode");
            t.Equal(modified, scan.Largest().First().ModifiedUtc, "modified time is UTC");
            t.Equal(200L, scan.Types().Single(x => x.Name == ".dat").Bytes, "type summary across folders");
            t.Equal(3, scan.Types().Length, "handles no extension");
            LensEntry folder = scan.Root.Folders().Single(x => x.Name == "Left");
            t.Equal(8342L, folder.Bytes, "branch total");
            t.Equal(8192L, folder.Folders().Single().Bytes, "deep branch total");
            t.Equal("small.Dat", scan.ListFiles(folder, CancellationToken.None).Single().Name, "browse only direct files");
            File.WriteAllBytes(Path.Combine(left, "new"), new byte[700]);
            t.Equal("new", scan.ListFiles(folder, CancellationToken.None).First().Name, "fresh listing");
            t.Equal(8342L, folder.Bytes, "listing never double counts");
            t.Equal(3, LensScan.Children(left, CancellationToken.None).Count(), "guarded children include direct files and folders only");
            t.Throws<InvalidOperationException>(() => scan.Run(CancellationToken.None), "one-shot scan");

            t.Check(LensScan.IsLocalPath(largest, false) && !LensScan.IsLocalPath(largest, true), "validate explicit file kind");
            t.Check(LensScan.IsLocalPath(deep, true), "validate local folder");
            foreach (string bad in new[] { "relative", @"\\host\share", @"\\?\C:\", @"\\.\C:", @"C:dir", @"C:\..\dir",
                root + @"\file:stream", root + @"\dir.", root + @"\NUL.txt", root + @"\AUX", root + @"\x*.*" })
            {
                t.Throws<ArgumentException>(() => new LensScan(bad, false), "reject ambiguous or non-local paths");
                t.Check(!LensScan.IsLocalPath(bad, true), "guard rejects unsafe paths");
            }
            t.Throws<IOException>(() => new LensScan(Path.Combine(root, "gone"), false).Run(CancellationToken.None), "missing explicit root");
            t.Throws<IOException>(() => new LensScan(largest, false).Run(CancellationToken.None), "file as explicit root");
            t.Throws<IOException>(() => scan.ListFiles(new LensScan(root, false).Root, CancellationToken.None), "reject unrelated tree");

            using (var stop = new CancellationTokenSource())
            {
                var cancelled = new LensScan(root, false);
                cancelled.Run(stop.Token, file => stop.Cancel());
                t.Check(cancelled.Cancelled && cancelled.Done && cancelled.Root.Files > 0, "partial totals survive cancellation");
                var before = new LensScan(root, true);
                before.Run(stop.Token);
                t.Check(before.Cancelled && before.Visited == 0, "pre-cancelled scan");
                t.Throws<OperationCanceledException>(() => scan.ListFiles(folder, stop.Token), "stop live listing");
            }
            t.Throws<InvalidDataException>(() => new LensScan(root, false).Run(CancellationToken.None,
                file => throw new InvalidDataException()), "observer failure wakes all workers");

            var physical = new LensScan(root, true);
            physical.Run(CancellationToken.None);
            t.Equal(9392L, physical.Root.Bytes, "accurate logical totals");
            t.Check(physical.Root.Allocated >= 8192, "measured allocation");
            t.Equal(physical.Root.Allocated, physical.Types().Sum(x => x.Allocated), "allocation totals match types");
            if (new DriveInfo(root).DriveFormat == "NTFS") Ntfs(t);

            string longRoot = t.TempFolder();
            string nested = Path.Combine(longRoot, new string('f', 124), new string('g', 124));
            string longPath = Path.Combine(nested, "example.dat");
            Directory.CreateDirectory(@"\\?\" + nested);
            try
            {
                File.WriteAllBytes(@"\\?\" + longPath, new byte[200]);
                var extended = new LensScan(longRoot, true);
                extended.Run(CancellationToken.None);
                t.Equal(longPath, extended.Largest().Single().Path, "deep paths supported without displaying a device prefix");
                t.Check(LensScan.IsLocalPath(longPath, false), "validate paths beyond MAX_PATH");
            }
            finally
            {
                File.Delete(@"\\?\" + longPath);
                Directory.Delete(@"\\?\" + nested, false);
            }

            string many = t.TempFolder();
            for (int i = 0; i < LensScan.LargestLimit + 2; i++)
                File.WriteAllBytes(Path.Combine(many, i + ".bin"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(many, "big.dat"), new byte[31]);
            var bounded = new LensScan(many, false);
            bounded.Run(CancellationToken.None);
            t.Equal(LensScan.LargestLimit, bounded.Largest().Length, "largest ranking stays bounded");
            t.Equal(31L, bounded.Largest().First().Bytes, "ranking keeps largest");
            t.Equal((long)LensScan.LargestLimit + 3, bounded.Root.Files, "small files still counted");
        }

        static void Ntfs(T t)
        {
            string root = t.TempFolder();
            string first = Path.Combine(root, "one.bin"), second = Path.Combine(root, "two.bin");
            File.WriteAllBytes(first, new byte[8192]);
            t.Check(CreateHardLinkW(second, first, IntPtr.Zero), "create fixture hard link");
            string sparse = Path.Combine(root, "sparse.bin");
            using (var file = File.Create(sparse))
            {
                t.Check(DeviceIoControl(file.SafeFileHandle, 0x900c4, null, 0, IntPtr.Zero, 0, out _, IntPtr.Zero), "create sparse fixture");
                file.SetLength(4 * 1024 * 1024);
                file.WriteByte(1);
            }
            var physical = new LensScan(root, true);
            var files = new ConcurrentBag<LensEntry>();
            physical.Run(CancellationToken.None, files.Add);
            t.Equal(0L, physical.Root.Issues, "all file identities readable");
            t.Equal(2, files.Count(x => x.Linked), "flag every linked name");
            t.Equal(2L, physical.Root.Files, "hard links counted once");
            t.Equal(4194304L + 8192, physical.Root.Bytes, "deduplicated logical sizes");
            t.Equal(physical.Root.Bytes, physical.Types().Single().Bytes, "type totals avoid hard links");
            t.Check(physical.Root.Allocated > 0 && physical.Root.Allocated < 4194304, "holes are not allocated");
            t.Equal(2, physical.ListFiles(physical.Root, CancellationToken.None).Count(x => x.Linked), "browse shows both links");

            string offline = Path.Combine(root, "cold.bin");
            File.WriteAllBytes(offline, new byte[18]);
            File.SetAttributes(offline, FileAttributes.Offline);
            try
            {
                t.Check(!LensScan.IsLocalPath(offline, false), "reject offline file");
                var fast = new LensScan(root, false);
                fast.Run(CancellationToken.None);
                t.Equal(3L, fast.Root.Files, "logical mode counts both names but skips offline file");
                t.Equal(1L, fast.Root.Issues, "skipped offline file recorded");
            }
            finally { File.SetAttributes(offline, FileAttributes.Normal); }

            string target = t.TempFolder();
            Directory.CreateDirectory(Path.Combine(target, "Nested"));
            string junction = Directory.CreateDirectory(Path.Combine(root, "Redirected")).FullName;
            var live = new LensScan(root, false);
            live.Run(CancellationToken.None);
            var folder = live.Root.Folders().Single();
            try
            {
                MakeJunction(junction, target);
                t.Throws<IOException>(() => live.ListFiles(folder, CancellationToken.None), "recheck changed path before browsing");
                t.Throws<IOException>(() => new LensScan(junction, false).Run(CancellationToken.None), "reject explicit junction");
                string nested = Path.Combine(junction, "Nested");
                t.Check(!LensScan.IsLocalPath(nested, true), "reject junction ancestor");
                t.Throws<IOException>(() => new LensScan(nested, false).Run(CancellationToken.None), "reject root below junction");
                var pass = new LensScan(root, false);
                pass.Run(CancellationToken.None);
                LensEntry skipped = pass.Root.Folders().Single();
                t.Check(skipped.Skipped && !skipped.Folders().Any(), "junction visible and never traversed");
                t.Equal(1L, pass.Root.Issues, "junction skip affects ancestor");
                t.Check(!LensScan.Children(root, CancellationToken.None).Any(x => x.Name == "Redirected"), "guarded listing omits junctions");
                t.Check(pass.Problems().Single().Contains(junction), "inspectable issue path");
            }
            finally { Directory.Delete(junction, false); }
        }

        // Attach an empty fixture directory to another private fixture without shelling out.
        static void MakeJunction(string directory, string target)
        {
            byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
            byte[] display = Encoding.Unicode.GetBytes(target);
            using (var h = CreateFileW(directory, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            using (var data = new MemoryStream())
            using (var writer = new BinaryWriter(data))
            {
                writer.Write(0xA0000003u);
                writer.Write((ushort)(12 + substitute.Length + display.Length));
                writer.Write(0u);
                writer.Write((ushort)substitute.Length);
                writer.Write((ushort)(substitute.Length + 2));
                writer.Write((ushort)display.Length);
                writer.Write(substitute);
                writer.Write((ushort)0);
                writer.Write(display);
                writer.Write((ushort)0);
                if (!DeviceIoControl(h, 0x900a4, data.ToArray(), (int)data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string name, string existing, IntPtr security);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(
            string name, int access, int share, IntPtr security, int mode, int flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle file, int code,
            byte[] input, int inputSize, IntPtr output, int size, out int returned, IntPtr overlapped);
    }
}
