using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TweakBench.Tools
{
    public sealed class LensPlannedFile
    {
        public string Path { get; }
        public long Bytes { get; }
        public long Allocated { get; }
        public string Reason { get; }
        internal string Identity { get; }

        internal LensPlannedFile(string path, string reason, long bytes, long allocated, string identity)
        {
            Path = path; Reason = reason; Bytes = bytes; Allocated = allocated; Identity = identity;
        }
    }

    // The UI can inspect a plan, but cannot add targets after preview or reuse its confirmation.
    public sealed class LensPlan
    {
        readonly LensPlannedFile[] files;
        int used;
        internal string Root { get; }
        public LensPlannedFile[] Files => (LensPlannedFile[])files.Clone();
        internal bool Take() => Interlocked.Exchange(ref used, 1) == 0;
        internal LensPlan(string root, LensPlannedFile[] items) { Root = root; files = items; }
    }

    public sealed class LensOutcome
    {
        public string Path { get; }
        public string Status { get; }
        public string Reason { get; }
        public long Bytes { get; }
        public long Allocated { get; }
        internal LensOutcome(LensPlannedFile file, string status, string reason)
        {
            Path = file.Path; Status = status; Reason = reason; Bytes = file.Bytes; Allocated = file.Allocated;
        }
    }

    public sealed class LensDriveChange
    {
        public string Root { get; }
        public long Before { get; }
        public long After { get; private set; } = -1;
        internal LensDriveChange(string root) { Root = root; Before = Read(); }
        internal void Finish() { After = Read(); }
        long Read()
        {
            try { return new DriveInfo(Root).TotalFreeSpace; }
            catch (Exception) { return -1; }
        }
    }

    // Bytes reflect the preview, excluding unknowns. Per-drive changes include concurrent activity.
    public sealed class LensReport
    {
        public LensDriveChange[] Drives { get; }
        public LensOutcome[] Files { get; }
        public int Removed { get; }
        public int Skipped { get; }
        public int Kept { get; }
        public int Unconfirmed { get; }
        public long RemovedBytes { get; }
        public long RemovedAllocated { get; }
        public long SkippedBytes { get; }
        public long KeptBytes { get; }
        public long UnconfirmedBytes { get; }
        public bool Stopped { get; }

        internal LensReport(LensDriveChange[] drives, LensOutcome[] files, bool stopped)
        {
            Drives = drives; Files = files; Stopped = stopped;
            foreach (var item in files)
            {
                long size = Math.Max(0, item.Bytes);
                switch (item.Status)
                {
                    case "Removed": Removed++; RemovedBytes += size; RemovedAllocated += item.Allocated; break;
                    case "Skipped": Skipped++; SkippedBytes += size; break;
                    case "Kept": Kept++; KeptBytes += size; break;
                    default: Unconfirmed++; UnconfirmedBytes += size; break;
                }
            }
        }

        public string Summary()
        {
            var text = new StringBuilder();
            text.AppendLine(Count(Files.Length) + " selected." + (Stopped ? " Stopped by request. Remaining targets were kept." : ""));
            foreach (string status in new[] { "Removed", "Skipped", "Kept", "Unconfirmed" })
            {
                var items = Files.Where(f => f.Status == status).ToArray();
                text.Append(status).Append("  ").Append(Count(items.Length));
                if (items.Length != 0)
                {
                    text.Append("  ·  ").Append(Sizes(items.Select(f => f.Bytes), "logical"));
                    text.Append("  ·  ").Append(Sizes(items.Select(f => f.Allocated), "allocated"));
                }
                text.AppendLine();
            }
            if (Unconfirmed > 0) text.AppendLine("Windows accepted these unconfirmed removals. Rescan to verify them.");
            text.AppendLine("Permanent removal. Recycle Bin unchanged by this action (0 files, 0 bytes sent, nothing emptied).");
            foreach (var drive in Drives) text.AppendLine(DriveLine(drive.Root, drive.Before, drive.After));
            if (Drives.Length == 0) text.AppendLine("No verified targets. No free-space measurements taken.");
            else text.AppendLine("Sizes come from the preview. Drive-wide changes include concurrent activity. Exact space freed by this action alone is unknown.");
            return text.ToString().TrimEnd();
        }

        static string Count(int count) => count.ToString("N0") + (count == 1 ? " file" : " files");

        static string Sizes(IEnumerable<long> values, string label)
        {
            long total = 0;
            int unknown = 0;
            foreach (long value in values)
                if (value < 0) unknown++; else total += value;
            return total.ToString("N0") + (unknown == 0 ? " " : " known ") + label + " bytes" +
                (unknown == 0 ? "" : " (unknown for " + Count(unknown) + ")");
        }

        static string Free(long value) => value < 0 ? "unknown" : value.ToString("N0") + " bytes";

        internal static string DriveLine(string root, long before, long after)
        {
            string delta = before < 0 || after < 0 ? "unknown" :
                (after > before ? "+" : "") + (after - before).ToString("N0") + " bytes";
            return root + " free before " + Free(before) + "  ·  after " + Free(after) + "  ·  net change " + delta;
        }
    }

    /// <summary>
    /// Only generated local artifacts with verifiable contents can enter the plan. No directory
    /// removal, wildcard expansion, shell deletion, path-based fallback or Recycle Bin operations.
    /// </summary>
    public static partial class LensCleanup
    {
        const string Cache = @"npm-cache\_cacache\content-v2\sha512\";
        static readonly Regex Blob = new Regex(@"\A[0-9a-f]{2}\\[0-9a-f]{2}\\[0-9a-f]{124}\z", RegexOptions.CultureInvariant);
        static readonly Regex Dump = new Regex(@"\ACrashDumps\\[a-z0-9_-][a-z0-9_.() +\-]*\.exe\.[1-9][0-9]{0,9}\.dmp\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly string LocalRoot = GetRoot();

        static string GetRoot()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
            // Nonstandard and redirected locations stay available for manual review.
            return !string.IsNullOrEmpty(user) && string.Equals(local, Path.Combine(user, @"AppData\Local"), StringComparison.OrdinalIgnoreCase)
                ? local : null;
        }

        public static bool Eligible(string path) => Recognized(LocalRoot, path);

        // Require positive evidence from this desktop's actual shell. An absent startup
        // warning alone cannot establish identity after elevation with another account.
        public static bool SameSessionUser()
        {
            try
            {
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out int pid) == 0 || pid <= 0 ||
                    !ProcessIdToSessionId(pid, out uint session) || session == 0 ||
                    !ProcessIdToSessionId(GetCurrentProcessId(), out uint current) || current != session) return false;
                var owner = TweakBench.Core.SystemInfo.OwnerOf(pid);
                using (var identity = WindowsIdentity.GetCurrent())
                    return owner != null && owner.Equals(identity.User) && GetShellWindow() == shell &&
                        GetWindowThreadProcessId(shell, out int verified) != 0 && verified == pid;
            }
            catch (Exception) { return false; }
        }

        static bool Recognized(string root, string path)
        {
            if (string.IsNullOrEmpty(root) || path == null || path.Length <= root.Length + 1 || path.Length >= 260 ||
                !path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || path[root.Length] != '\\') return false;
            string name = path.Substring(root.Length + 1);
            return name.StartsWith(Cache, StringComparison.OrdinalIgnoreCase)
                ? Blob.IsMatch(name.Substring(Cache.Length)) : Dump.IsMatch(name);
        }

        public static LensPlan Preview(IEnumerable<string> paths, CancellationToken token) => Prepare(LocalRoot, paths, token);

        static LensPlan Prepare(string root, IEnumerable<string> paths, CancellationToken token)
        {
            var result = new List<LensPlannedFile>();
            var buffer = new byte[128 * 1024];
            foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var check = new Check();
                try
                {
                    check.Inspect(root, path, null, buffer, token);
                    result.Add(new LensPlannedFile(path, "", check.Bytes, check.Allocated, check.Identity));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    result.Add(new LensPlannedFile(path ?? "", error.Message, check.Bytes, check.Allocated, null));
                }
            }
            token.ThrowIfCancellationRequested();
            return new LensPlan(root, result.ToArray());
        }

        /// <summary>Called only after explicit confirmation of the preview. Cancellation keeps remaining files.</summary>
        public static LensReport Apply(LensPlan plan, CancellationToken token)
        {
            var files = plan.Files;
            var results = new List<LensOutcome>();
            var buffer = new byte[128 * 1024];
            bool first = plan.Take();
            var drives = files.Where(f => f.Identity != null).Select(f => Path.GetPathRoot(f.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(root => new LensDriveChange(root)).ToArray();
            foreach (var file in files)
            {
                if (file.Identity == null)
                    results.Add(new LensOutcome(file, "Skipped", file.Reason));
                else if (!first || token.IsCancellationRequested)
                    results.Add(new LensOutcome(file, "Kept", first ? "Stopped before removal." : "Already attempted. Preview again."));
                else
                {
                    var check = new Check();
                    try
                    {
                        check.Inspect(plan.Root, file.Path, file.Identity, buffer, token);
                        results.Add(new LensOutcome(file, "Removed", "Permanently removed. Recycle Bin unchanged."));
                    }
                    catch (OperationCanceledException) { results.Add(new LensOutcome(file, "Kept", "Stopped before removal.")); }
                    catch (Exception error)
                    {
                        results.Add(new LensOutcome(file, check.Marked ? "Unconfirmed" : "Skipped", error.Message));
                    }
                }
            }
            foreach (var drive in drives) drive.Finish();
            return new LensReport(drives, results.ToArray(), first && results.Any(r => r.Status == "Kept"));
        }

        sealed class Check
        {
            public long Bytes = -1, Allocated = -1;
            public string Identity;
            public bool Marked;

            public void Inspect(string root, string path, string expected, byte[] buffer, CancellationToken token)
            {
                if (!Recognized(root, path) || root.Length < 4 || root[1] != ':' || root[2] != '\\' ||
                    path != Path.GetFullPath(path) || path.IndexOf(':', 2) >= 0)
                    throw new IOException("Outside the supported per-user cache and crash dump paths.");
                var drive = new DriveInfo(path.Substring(0, 3));
                if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS")
                    throw new IOException("Only local fixed NTFS volumes are supported.");

                var parents = new Stack<SafeFileHandle>();
                string native = @"\\?\" + path;
                try
                {
                    // Pin every ancestor against renames and check it before opening the next component.
                    for (int i = path.IndexOf('\\', 3); i != -1; i = path.IndexOf('\\', i + 1))
                    {
                        string directory = native.Substring(0, i + 4);
                        var parent = Open(directory, true);
                        parents.Push(parent);
                        CheckAttributes(Basic(parent).Attributes, true);
                        VerifyPath(parent, directory);
                    }
                    token.ThrowIfCancellationRequested();
                    using (var handle = Open(native, false))
                    using (var stream = new FileStream(handle, FileAccess.Read))
                    {
                        CheckOwner(stream);
                        string initial = Stamp(handle, native);
                        if (expected != null && !expected.StartsWith(initial + ":", StringComparison.Ordinal))
                            throw new IOException("Identity or metadata changed since preview. Review the file again.");
                        string hash = ValidateContent(stream, path.Substring(root.Length + 1), buffer, token);
                        Identity = initial + ":" + hash;
                        CheckOwner(stream);
                        if ((expected != null && expected != Identity) || initial != Stamp(handle, native))
                            throw new IOException("Identity, metadata or content changed. Review the file again.");
                        if (expected == null) return;
                        token.ThrowIfCancellationRequested();
                        byte disposition = 1;
                        if (!SetFileInformationByHandle(handle, 4, ref disposition, 1)) throw Error();
                        Marked = true;
                    }
                    // A successful disposition can still be pending or the file may have been recreated.
                    if (GetFileAttributesW(native) != uint.MaxValue || Marshal.GetLastWin32Error() != 2)
                        throw new IOException("Windows accepted removal but the path could not be confirmed absent. Rescan.");
                }
                finally { while (parents.Count > 0) parents.Pop().Dispose(); }
            }

            string Stamp(SafeFileHandle handle, string native)
            {
                VerifyPath(handle, native);
                var basic = Basic(handle);
                CheckAttributes(basic.Attributes, false);
                StandardInfo size;
                FileId id;
                if (!GetStandard(handle, 1, out size, Marshal.SizeOf(typeof(StandardInfo))) ||
                    !GetId(handle, 18, out id, Marshal.SizeOf(typeof(FileId)))) throw Error();
                Bytes = size.EndOfFile; Allocated = size.AllocationSize;
                if (size.Links != 1 || size.Pending != 0 || size.Directory != 0 || Bytes <= 0 || Allocated < 0 ||
                    (id.Low == 0 && id.High == 0))
                    throw new IOException("Linked, pending removal, empty or uncertain file identity.");
                long cutoff = DateTime.UtcNow.AddDays(-1).ToFileTimeUtc();
                if (basic.Created <= 0 || basic.Modified <= 0 || basic.Created >= cutoff || basic.Modified >= cutoff)
                    throw new IOException("Created or modified within 24 hours, or timestamps unavailable.");
                // FILE_STREAM_INFO must contain only the unnamed NTFS data stream.
                var info = new byte[1024];
                if (!GetStreams(handle, 7, info, info.Length) || BitConverter.ToInt32(info, 0) != 0 ||
                    BitConverter.ToInt32(info, 4) != 14 || Encoding.Unicode.GetString(info, 24, 14) != "::$DATA")
                    throw new IOException("Additional or unverifiable data streams.");
                return string.Join(":", id.Volume, id.Low, id.High, basic.Created, basic.Modified, basic.Changed,
                    basic.Attributes, Bytes, Allocated);
            }
        }

        // Tweak Bench may be elevated. Require ownership and a direct or inherited grant to
        // this user's SID on the same open file. Access through Administrators alone never qualifies.
        static void CheckOwner(FileStream stream)
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var security = stream.GetAccessControl();
                if (!HasPersonalAccess(security, identity.User))
                    throw new UnauthorizedAccessException("Current user ownership and personal read and delete rights are required.");
            }
        }

        internal static bool HasPersonalAccess(FileSecurity security, SecurityIdentifier user)
        {
            if (user == null || !user.Equals(security.GetOwner(typeof(SecurityIdentifier)))) return false;
            const FileSystemRights needed = FileSystemRights.ReadData | FileSystemRights.Delete;
            FileSystemRights granted = 0;
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if (rule.AccessControlType == AccessControlType.Deny && (rule.FileSystemRights & needed) != 0) return false;
                if (rule.AccessControlType == AccessControlType.Allow && user.Equals(rule.IdentityReference))
                    granted |= rule.FileSystemRights;
            }
            return (granted & needed) == needed;
        }

        static string ValidateContent(FileStream stream, string relative, byte[] buffer, CancellationToken token)
        {
            bool npm = relative.StartsWith(Cache, StringComparison.OrdinalIgnoreCase);
            if (!npm)
            {
                // Check the Windows MINIDUMP_HEADER signature, version and stream directory bounds.
                if (stream.Read(buffer, 0, 32) != 32 || BitConverter.ToUInt32(buffer, 0) != 0x504D444D ||
                    BitConverter.ToUInt16(buffer, 4) != 0xA793 || BitConverter.ToUInt32(buffer, 8) == 0 ||
                    BitConverter.ToUInt32(buffer, 12) < 32 ||
                    BitConverter.ToUInt32(buffer, 12) + BitConverter.ToUInt32(buffer, 8) * 12L > stream.Length)
                    throw new IOException("Unrecognized Windows crash dump header.");
                stream.Position = 0;
            }
            using (var algorithm = SHA512.Create())
            {
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    algorithm.TransformBlock(buffer, 0, count, null, 0);
                }
                algorithm.TransformFinalBlock(buffer, 0, 0);
                string digest = BitConverter.ToString(algorithm.Hash).Replace("-", "");
                if (npm && !string.Equals(relative.Substring(Cache.Length).Replace("\\", ""), digest, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Content does not match the npm cache digest.");
                return digest;
            }
        }

        static void CheckAttributes(uint attributes, bool directory)
        {
            // Reparse, offline, recall and cloud pin flags are unsafe at any level.
            const uint unsafeFlags = 0x400 | 0x1000 | 0x40000 | 0x80000 | 0x100000 | 0x400000;
            const uint regular = 0x20 | 0x80 | 0x2000; // archive, normal, not content indexed
            if ((attributes & unsafeFlags) != 0 || (directory ? (attributes & 16) == 0 : (attributes & ~regular) != 0))
                throw new IOException("Link, cloud, sparse, protected or nonstandard file or parent.");
        }

        static SafeFileHandle Open(string native, bool directory)
        {
            uint attributes = GetFileAttributesW(native);
            if (attributes == uint.MaxValue) throw Error();
            CheckAttributes(attributes, directory);
            const uint noRecall = 0x00100000, openReparse = 0x00200000, backupSemantics = 0x02000000;
            // Include FILE_LIST_DIRECTORY so the open participates in sharing checks.
            const uint listAndAttributes = 0x81, readDelete = 0x80000000 | 0x10000;
            var handle = CreateFileW(native, directory ? listAndAttributes : readDelete, directory ? 3u : 0u, IntPtr.Zero, 3,
                noRecall | openReparse | (directory ? backupSemantics : 0), IntPtr.Zero);
            if (handle.IsInvalid) throw Error();
            return handle;
        }

        static void VerifyPath(SafeFileHandle handle, string native)
        {
            var actual = new StringBuilder(512);
            uint length = GetFinalPathNameByHandleW(handle, actual, actual.Capacity, 0);
            if (length == 0) throw Error();
            if (length >= actual.Capacity || !native.Equals(actual.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Resolved path differs from the selected path.");
        }

        static BasicInfo Basic(SafeFileHandle handle)
        {
            BasicInfo info;
            if (!GetBasic(handle, 0, out info, Marshal.SizeOf(typeof(BasicInfo)))) throw Error();
            return info;
        }

        static Exception Error() => new Win32Exception(Marshal.GetLastWin32Error());

        [StructLayout(LayoutKind.Sequential)]
        struct BasicInfo { public long Created, Accessed, Modified, Changed; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential)]
        struct StandardInfo { public long AllocationSize, EndOfFile; public uint Links; public byte Pending, Directory; }
        [StructLayout(LayoutKind.Sequential)]
        struct FileId { public ulong Volume, Low, High; }

        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("kernel32.dll")] static extern int GetCurrentProcessId();
        [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(int process, out uint session);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, int length, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
        static extern bool GetBasic(SafeFileHandle handle, int type, out BasicInfo basic, int size);
        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
        static extern bool GetStandard(SafeFileHandle handle, int type, out StandardInfo standard, int size);
        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
        static extern bool GetId(SafeFileHandle handle, int type, out FileId id, int size);
        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
        static extern bool GetStreams(SafeFileHandle handle, int type, [Out] byte[] data, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref byte disposition, int size);
    }
}
