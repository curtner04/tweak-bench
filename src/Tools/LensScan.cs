using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace TweakBench.Tools
{
    /// <summary>Only folders, top files and the caller's findings survive a scan.</summary>
    public sealed class LensEntry
    {
        public string Path { get; }
        public string Name { get; }
        public LensEntry Parent { get; }
        public bool IsDirectory { get; }
        public bool Skipped { get; internal set; }
        public bool Linked { get; internal set; }
        public string Note { get; internal set; }
        public string ReviewKind { get; internal set; }
        public DateTime ModifiedUtc { get; internal set; }
        long bytes, allocated = -1, files, issues;
        public long Bytes { get => Interlocked.Read(ref bytes); internal set => bytes = value; }
        public long Allocated { get => Interlocked.Read(ref allocated); internal set => allocated = value; }
        public long Files { get => Interlocked.Read(ref files); internal set => files = value; }
        public long Issues => Interlocked.Read(ref issues);

        List<LensEntry> children;
        internal LensEntry(string path, bool isDirectory, LensEntry parent = null, string name = null)
        {
            Path = path;
            Name = name ?? (path.Length == 3 ? path : System.IO.Path.GetFileName(path));
            IsDirectory = isDirectory;
            Parent = parent;
        }

        internal void AddChild(LensEntry child)
        {
            // One writer per directory. Readers can browse while the scan continues.
            if (children == null) Interlocked.CompareExchange(ref children, new List<LensEntry>(), null);
            lock (children) children.Add(child);
        }

        public LensEntry[] Folders()
        {
            var list = Volatile.Read(ref children);
            if (list == null) return Array.Empty<LensEntry>();
            lock (list) return list.ToArray();
        }

        internal void Count(long count, long length, long space)
        {
            for (var folder = this; folder != null; folder = folder.Parent)
            {
                Interlocked.Add(ref folder.files, count);
                Interlocked.Add(ref folder.bytes, length);
                if (space != 0) Interlocked.Add(ref folder.allocated, space);
            }
        }

        internal void Issue()
        {
            for (var folder = this; folder != null; folder = folder.Parent)
                Interlocked.Increment(ref folder.issues);
        }
    }

    public sealed class LensType
    {
        public string Name;
        public long Bytes, Allocated, Files;
    }

    /// <summary>
    /// One local tree per run. Fast mode reads directory entries only. Accurate mode opens
    /// metadata handles for allocation and hard links. Calls to observe can overlap.
    /// </summary>
    public sealed class LensScan
    {
        public const int LargestLimit = 1000, ListLimit = 5000, ProblemLimit = 1000;
        public LensEntry Root { get; }
        public bool Accurate { get; }
        public bool Done { get; private set; }
        public bool Cancelled { get; private set; }
        public long Visited => Interlocked.Read(ref visited);
        public string CurrentPath => Volatile.Read(ref current);

        int started;
        long visited, remaining;
        string current;
        readonly List<string> problems = new List<string>();
        readonly Dictionary<string, LensType> types = new Dictionary<string, LensType>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<Guid> links = new HashSet<Guid>();
        readonly Ranking top = new Ranking(LargestLimit);

        public LensScan(string path, bool accurate)
        {
            string clean = LocalPath(path);
            Accurate = accurate;
            current = clean;
            Root = new LensEntry(clean, true) { Allocated = accurate ? 0 : -1 };
        }

        public string[] Problems() { lock (problems) return problems.ToArray(); }
        public LensEntry[] Largest() => top.Snapshot();
        public LensType[] Types()
        {
            LensType[] snapshot;
            lock (types) snapshot = types.Values.Select(t => new LensType {
                Name = t.Name, Bytes = t.Bytes, Allocated = t.Allocated, Files = t.Files
            }).ToArray();
            return snapshot.OrderByDescending(t => t.Bytes).ToArray();
        }

        sealed class Ranking
        {
            readonly int limit;
            readonly SortedSet<LensEntry> rows = new SortedSet<LensEntry>(Comparer<LensEntry>.Create((a, b) =>
                a.Bytes != b.Bytes ? a.Bytes.CompareTo(b.Bytes) : string.CompareOrdinal(a.Path, b.Path)));
            long minimum = -1;
            internal Ranking(int capacity) { limit = capacity; }
            internal void Add(LensEntry file)
            {
                if (file.Bytes <= Interlocked.Read(ref minimum)) return;
                lock (rows)
                {
                    rows.Add(file);
                    if (rows.Count > limit) rows.Remove(rows.Min);
                    if (rows.Count == limit) Interlocked.Exchange(ref minimum, rows.Min.Bytes);
                }
            }
            internal LensEntry[] Snapshot() { lock (rows) return rows.Reverse().ToArray(); }
        }

        void RecordType(LensEntry file)
        {
            int dot = file.Name.LastIndexOf('.');
            string key = dot <= 0 || dot == file.Name.Length - 1 ? "(no extension)" :
                file.Name.Length - dot > 24 ? "(other)" : file.Name.Substring(dot);
            lock (types)
            {
                if (!types.TryGetValue(key, out LensType row))
                {
                    if (types.Count >= 2048) key = "(other)";
                    if (!types.TryGetValue(key, out row))
                        types[key] = row = new LensType { Name = key.ToLowerInvariant(), Allocated = Accurate ? 0 : -1 };
                }
                row.Files++;
                row.Bytes += file.Bytes;
                if (Accurate) row.Allocated += file.Allocated;
            }
        }

        void Problem(LensEntry item)
        {
            item.Issue();
            lock (problems)
                if (problems.Count < ProblemLimit) problems.Add(item.Path + " — " + item.Note);
        }

        public void Run(CancellationToken token, Action<LensEntry> observe = null)
        {
            if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException("Start a new scan to refresh.");
            try
            {
                if (token.IsCancellationRequested) return;
                CheckPath(Root.Path, true);
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
                using (var queue = new BlockingCollection<LensEntry>())
                {
                    remaining = 1;
                    queue.Add(Root);
                    void Worker()
                    {
                        try
                        {
                            using (var reader = new Reader())
                                foreach (LensEntry dir in queue.GetConsumingEnumerable(stop.Token))
                                {
                                    Visit(reader, dir, queue, stop.Token, observe);
                                    if (Interlocked.Decrement(ref remaining) == 0) queue.CompleteAdding();
                                }
                        }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                        catch { stop.Cancel(); throw; } // wake other readers even on observer failure
                    }
                    var tasks = Enumerable.Range(0, Math.Min(4, Environment.ProcessorCount)).Select(_ =>
                        Task.Factory.StartNew(Worker, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
                    Task.WhenAll(tasks).GetAwaiter().GetResult();
                }
            }
            finally
            {
                Cancelled = token.IsCancellationRequested;
                Done = true;
            }
        }

        void Visit(Reader reader, LensEntry dir, BlockingCollection<LensEntry> queue, CancellationToken token, Action<LensEntry> observe)
        {
            Volatile.Write(ref current, dir.Path);
            long count = 0, bytes = 0, allocated = 0;
            try
            {
                foreach (var item in reader.Read(dir, token))
                {
                    Interlocked.Increment(ref visited);
                    if (item.IsDirectory)
                    {
                        if (Accurate && !item.Skipped) item.Allocated = 0;
                        dir.AddChild(item);
                        if (item.Skipped) Problem(item);
                        else
                        {
                            Interlocked.Increment(ref remaining);
                            queue.Add(item);
                        }
                        continue;
                    }
                    Guid identity = Guid.Empty;
                    if (!item.Skipped && Accurate) identity = Measure(item);
                    if (item.Skipped) { Problem(item); continue; }
                    observe?.Invoke(item);
                    if (item.Linked)
                    {
                        lock (links) if (!links.Add(identity)) continue;
                    }
                    top.Add(item);
                    RecordType(item);
                    count++;
                    bytes += item.Bytes;
                    if (Accurate) allocated += item.Allocated;
                    if (count == 256)
                    {
                        dir.Count(count, bytes, allocated);
                        count = bytes = allocated = 0;
                    }
                }
            }
            catch (ReadError ex)
            {
                dir.Note = ex.Message;
                dir.Skipped = true;
                Problem(dir);
            }
            finally { if (count > 0) dir.Count(count, bytes, allocated); }
        }

        /// <summary>Live, immediate files only. A fresh listing never changes the scan totals.</summary>
        public LensEntry[] ListFiles(LensEntry folder, CancellationToken token)
        {
            var owner = folder;
            while (owner?.Parent != null) owner = owner.Parent;
            if (owner != Root || !folder.IsDirectory || folder.Skipped) throw new IOException("Choose a readable scanned folder.");
            token.ThrowIfCancellationRequested();
            CheckPath(folder.Path, true);
            var files = new Ranking(ListLimit);
            using (var reader = new Reader())
                foreach (var entry in reader.Read(folder, token))
                {
                    if (entry.IsDirectory || entry.Skipped) continue;
                    if (Accurate) Measure(entry);
                    if (!entry.Skipped) files.Add(entry);
                }
            return files.Snapshot();
        }

        // For launcher manifests. Apply these same safeguards without starting a tree scan.
        internal static IEnumerable<LensEntry> Children(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string clean = LocalPath(path);
            CheckPath(clean, true);
            using (var reader = new Reader())
                foreach (var entry in reader.Read(new LensEntry(clean, true), token))
                    if (!entry.Skipped) yield return entry;
        }

        // Drive-letter paths only. Reject ambiguous Win32 names even though the metadata
        // reader can address them, since the UI also offers ordinary Explorer navigation.
        static readonly char[] Invalid = Path.GetInvalidFileNameChars();
        static bool ValidName(string name)
        {
            if (name.Length == 0 || name[name.Length - 1] == '.' || name[name.Length - 1] == ' ' ||
                name.IndexOfAny(Invalid) >= 0) return false;
            int dot = name.IndexOf('.');
            int n = dot < 0 ? name.Length : dot;
            while (n > 0 && name[n - 1] == ' ') n--;
            if (n != 3 && n != 4 && n != 6 && n != 7) return true;
            string stem = name.Substring(0, n).ToUpperInvariant();
            return stem != "CON" && stem != "PRN" && stem != "AUX" && stem != "NUL" && stem != "CONIN$" &&
                stem != "CONOUT$" && !(n == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".IndexOf(stem[3]) >= 0);
        }

        static string LocalPath(string path)
        {
            string p = (path ?? "").Replace('/', '\\');
            if (p.Length < 3 || !((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z')) ||
                p[1] != ':' || p[2] != '\\') throw new ArgumentException("Choose an absolute path on a local drive.");
            if (p.Length > 3)
            {
                p = p.TrimEnd('\\');
                if (p.Length <= 3 || p.Substring(3).Split('\\').Any(s => !ValidName(s)))
                    throw new ArgumentException("The path includes an ambiguous name.");
            }
            return p;
        }

        public static bool IsLocalPath(string absolutePath, bool directory)
        {
            try { CheckPath(LocalPath(absolutePath), directory); return true; }
            catch (ArgumentException) { return false; }
            catch (IOException) { return false; }
        }

        const int DirectoryFlag = 0x10;
        const int Avoid = 0x400 | 0x1000 | 0x40000 | 0x400000; // reparse, offline, recall on open/data
        const int NoRecall = 0x00100000, OpenLink = 0x00200000, BackupSemantics = 0x02000000;
        const string Prefix = @"\\?\";
        const string Unsafe = "Link, offline item, cloud placeholder or ambiguous name skipped.";

        static void CheckPath(string path, bool directory)
        {
            uint type = GetDriveTypeW(path.Substring(0, 3));
            if (type != 2 && type != 3 && type != 6) throw new IOException("Choose a local fixed, removable or RAM drive.");
            int end = 3;
            while (true)
            {
                int flags = GetFileAttributesW(Prefix + path.Substring(0, end));
                if (flags == -1) throw new ReadError();
                if ((flags & Avoid) != 0) throw new ReadError(Unsafe);
                if (((flags & DirectoryFlag) != 0) != (end < path.Length || directory))
                    throw new ReadError("The path is missing or has changed.");
                if (end == path.Length) break;
                end = path.IndexOf('\\', end == 3 ? end : end + 1);
                if (end == -1) end = path.Length;
            }
        }

        sealed class ReadError : IOException
        {
            internal ReadError(string reason = null) : base(reason ?? new Win32Exception(Marshal.GetLastWin32Error()).Message) { }
        }

        // Enumerate the verified handle, not a wildcard path that might be redirected
        // after checking a folder. Use a single reusable buffer per worker.
        sealed class Reader : IDisposable
        {
            const int FileFullDirectoryInfo = 14, BufferSize = 65536, NameOffset = 68;
            readonly IntPtr buffer = Marshal.AllocHGlobal(BufferSize);
            public void Dispose() => Marshal.FreeHGlobal(buffer);
            internal IEnumerable<LensEntry> Read(LensEntry folder, CancellationToken token)
            {
                string native = Prefix + folder.Path;
                using (var h = CreateFileW(native, 0x81, 7, IntPtr.Zero, 3, NoRecall | BackupSemantics | OpenLink, IntPtr.Zero))
                {
                    if (h.IsInvalid || !GetFileInformationByHandleEx(h, 9, out TagInfo tag, 8)) throw new ReadError();
                    if ((tag.Attributes & (DirectoryFlag | Avoid)) != DirectoryFlag) throw new ReadError(Unsafe);
                    uint length = GetFinalPathNameByHandleW(h, buffer, BufferSize / 2, 0);
                    if (length == 0) throw new ReadError();
                    if (length >= BufferSize / 2 || !native.Equals(Marshal.PtrToStringUni(buffer, (int)length), StringComparison.OrdinalIgnoreCase))
                        throw new ReadError("Location changed or redirected.");
                    string prefix = folder.Path.Length == 3 ? folder.Path : folder.Path + "\\";
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!GetFileInformationByHandleEx(h, FileFullDirectoryInfo, buffer, BufferSize))
                        {
                            if (Marshal.GetLastWin32Error() == 18) yield break; // ERROR_NO_MORE_FILES
                            throw new ReadError();
                        }
                        // FILE_FULL_DIR_INFO, fixed header followed by a counted UTF-16 name.
                        for (int offset = 0; ; )
                        {
                            token.ThrowIfCancellationRequested();
                            IntPtr record = buffer + offset;
                            int step = Marshal.ReadInt32(record), lengthBytes = Marshal.ReadInt32(record, 60);
                            if (lengthBytes < 2 || lengthBytes > BufferSize - offset - NameOffset || (lengthBytes & 1) != 0 ||
                                (step != 0 && (step < NameOffset + lengthBytes || step > BufferSize - offset - NameOffset)))
                                throw new ReadError("Incomplete folder listing.");
                            string name = Marshal.PtrToStringUni(record + NameOffset, lengthBytes / 2);
                            if (name != "." && name != "..")
                            {
                                int flags = Marshal.ReadInt32(record, 56);
                                long modified = Marshal.ReadInt64(record, 24);
                                bool dir = (flags & DirectoryFlag) != 0;
                                bool skip = (flags & Avoid) != 0 || !ValidName(name);
                                yield return new LensEntry(prefix + name, dir, folder, name) {
                                    Skipped = skip, Note = skip ? Unsafe : null, Bytes = dir ? 0 : Marshal.ReadInt64(record, 40),
                                    Files = dir || skip ? 0 : 1,
                                    ModifiedUtc = modified > 0 && modified <= DateTime.MaxValue.Ticks - 504911232000000000L
                                        ? DateTime.FromFileTimeUtc(modified) : DateTime.MinValue
                                };
                            }
                            if (step == 0) break;
                            offset += step;
                        }
                    }
                }
            }
        }

        static Guid Measure(LensEntry file)
        {
            using (var h = CreateFileW(Prefix + file.Path, 0x80, 7, IntPtr.Zero, 3, NoRecall | OpenLink, IntPtr.Zero))
            {
                if (!h.IsInvalid && GetFileInformationByHandleEx(h, 9, out TagInfo tag, 8) &&
                    (tag.Attributes & (Avoid | DirectoryFlag)) == 0 &&
                    GetFileInformationByHandleEx(h, 1, out StandardInfo info, 24) && info.Pending == 0 &&
                    info.Links > 0 && info.Size == file.Bytes && info.Allocation >= 0)
                {
                    file.Allocated = info.Allocation;
                    if (info.Links == 1) return Guid.Empty;
                    // Reparse mounts are excluded. All identities refer to this one volume.
                    if (GetFileInformationByHandleEx(h, 18, out FileId id, 24) && id.Identity != Guid.Empty)
                    {
                        file.Linked = true;
                        file.Note = "Hard link. Counted once across the scan. Removing a name may free nothing.";
                        return id.Identity;
                    }
                }
                file.Note = "File changed or allocation and identity could not be verified.";
                file.Skipped = true;
                return Guid.Empty;
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct TagInfo { public int Attributes, Tag; }
        [StructLayout(LayoutKind.Sequential)] struct StandardInfo { public long Allocation, Size; public uint Links; public byte Pending, Directory; }
        [StructLayout(LayoutKind.Sequential)] struct FileId { public long Volume; public Guid Identity; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetDriveTypeW(string root);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern int GetFileAttributesW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(
            string path, int access, int share, IntPtr security, int mode, int flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle handle, IntPtr result, int capacity, int flags);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, IntPtr data, int length);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, out TagInfo data, int length);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, out StandardInfo data, int length);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, out FileId data, int length);
    }
}
