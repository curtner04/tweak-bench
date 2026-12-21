using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TweakBench.Tools
{
    public sealed class LensMatch
    {
        public LensEntry File;
        public string Evidence;
        public int Copies;
        public long Allocated;
    }

    // Separate opt-in reads. No file from these results is ever passed to cleanup.
    public sealed class LensEvidence
    {
        public readonly List<LensMatch> Matches = new List<LensMatch>();
        public readonly List<string> Problems = new List<string>();
        public int Checked, Skipped;
        public long ReadBytes;

        void Skip(string path, Exception ex)
        {
            Skipped++;
            if (Problems.Count < 1000) Problems.Add(path + " — " + ex.Message);
        }

        [StructLayout(LayoutKind.Sequential)] struct Basic { public long Created, Accessed, Written, Changed; public uint Flags; }
        [StructLayout(LayoutKind.Sequential)] struct Size { public long Allocated, Length; public uint Links; public byte Pending, Directory; }
        [StructLayout(LayoutKind.Sequential)] struct FileId { public long Serial; public Guid Id; }
        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string path, uint access, int share, IntPtr security, int disposition, int flags, IntPtr template);
        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, int capacity, int flags);
        [DllImport("kernel32")] static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out Basic info, int bytes);
        [DllImport("kernel32")] static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out Size info, int bytes);
        [DllImport("kernel32")] static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileId info, int bytes);

        // Hold a non-write-sharing handle, verify the resolved path before reading any content and
        // compare the metadata on that same handle again at EOF. Never hydrate placeholder data.
        static string Verify(SafeFileHandle handle, string path, LensEntry scanned, out long allocation)
        {
            var final = new StringBuilder(path.Length + 1);
            if (handle.IsInvalid || GetFinalPathNameByHandleW(handle, final, final.Capacity, 0) != path.Length ||
                !StringComparer.OrdinalIgnoreCase.Equals(path, final.ToString()) ||
                !GetFileInformationByHandleEx(handle, 0, out Basic times, 40) ||
                (times.Flags & (0x10 | 0x200 | 0x400 | 0x1000 | 0x40000 | 0x400000)) != 0 ||
                !GetFileInformationByHandleEx(handle, 1, out Size size, 24) || size.Links != 1 || size.Pending != 0 ||
                !GetFileInformationByHandleEx(handle, 18, out FileId id, 24) || id.Id == Guid.Empty)
                throw new IOException("Unavailable, linked, sparse, redirected or busy file.");
            if (scanned != null && (scanned.Bytes != size.Length || scanned.ModifiedUtc == default(DateTime) ||
                scanned.ModifiedUtc.ToFileTimeUtc() != times.Written))
                throw new IOException("File changed since scan.");
            allocation = size.Allocated;
            return string.Join("/", id.Serial, id.Id, size.Length, times.Changed, times.Written);
        }

        static string Read(string path, LensEntry scanned, Action<Stream> consume, out long allocated)
        {
            if (!LensScan.IsLocalPath(path, false)) throw new IOException("Choose a regular local file.");
            string native = @"\\?\" + path;
            const int openReparse = 0x00200000, noRecall = 0x00100000, sequential = 0x08000000;
            using (var file = CreateFileW(native, 0x80000000, 1, IntPtr.Zero, 3, openReparse | noRecall | sequential, IntPtr.Zero))
            {
                string key = Verify(file, native, scanned, out allocated);
                using (var stream = new FileStream(file, FileAccess.Read))
                {
                    consume(stream);
                    if (stream.Position != stream.Length || key != Verify(file, native, scanned, out allocated))
                        throw new IOException("Incomplete or changed while reading.");
                }
                return key;
            }
        }

        public void FindDuplicates(IEnumerable<LensEntry> candidates, CancellationToken token, Action<string> progress = null)
        {
            token.ThrowIfCancellationRequested();
            var work = candidates.Where(f => f.Bytes > 0 && !f.Linked && !f.Skipped)
                .GroupBy(f => f.Bytes).Where(g => g.Count() > 1).OrderByDescending(g => g.Key).SelectMany(g => g).ToArray();
            var seen = new HashSet<string>();
            var byDigest = new Dictionary<string, List<LensMatch>>();
            var bytes = new byte[1024 * 1024];
            foreach (var f in work)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke("Hashing " + (Checked + Skipped + 1) + " of " + work.Length + "  ·  " + f.Path);
                try
                {
                    using (var sha = SHA256.Create())
                    {
                        string id = Read(f.Path, f, stream =>
                        {
                            int n;
                            while ((n = stream.Read(bytes, 0, bytes.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                sha.TransformBlock(bytes, 0, n, null, 0);
                                ReadBytes += n;
                            }
                            sha.TransformFinalBlock(bytes, 0, 0);
                        }, out long allocated);
                        if (!seen.Add(id)) throw new IOException("Same file identity already checked.");
                        string hash = BitConverter.ToString(sha.Hash).Replace("-", "");
                        string key = f.Bytes + "/" + hash;
                        if (!byDigest.TryGetValue(key, out var group)) byDigest[key] = group = new List<LensMatch>();
                        group.Add(new LensMatch { File = f, Evidence = hash, Allocated = allocated });
                        Checked++;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Skip(f.Path, ex); }
            }
            foreach (var group in byDigest.Values.Where(g => g.Count > 1))
                foreach (var m in group) { m.Copies = group.Count; Matches.Add(m); }
        }

        // Index by filename ending. Match case-insensitively against uncompressed UTF-8 or UTF-16LE
        // strings, including names embedded in SQLite pages. This deliberately reports possible hits,
        // including stale rows and ambiguous basenames. It cannot rule out other references.
        public void CheckReferences(IEnumerable<LensEntry> candidates, string[] sources, CancellationToken token, Action<string> progress = null)
        {
            token.ThrowIfCancellationRequested();
            var byName = candidates.Where(f => !string.IsNullOrEmpty(f.Name)).ToLookup(f => f.Name, StringComparer.OrdinalIgnoreCase);
            if (byName.Count == 0) return;
            var names = new NameIndex(byName.Select(g => g.Key).ToArray(), token);
            var matched = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            byte[] buffer = new byte[65536 + 1024];
            var block = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
            foreach (string source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke("Looking for file names in " + source);
                var hits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    Read(source, null, stream =>
                    {
                        int prefix = 0, n;
                        while ((n = stream.Read(buffer, prefix, buffer.Length - prefix)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            ReadBytes += n;
                            int total = n + prefix;
                            names.Search(block, Encoding.UTF8.GetChars(buffer, 0, total, block, 0), hits);
                            names.Search(block, Encoding.Unicode.GetChars(buffer, 0, total, block, 0), hits);
                            names.Search(block, Encoding.Unicode.GetChars(buffer, 1, total - 1, block, 0), hits);
                            prefix = Math.Min(total, 1024);
                            Buffer.BlockCopy(buffer, total - prefix, buffer, 0, prefix);
                        }
                    }, out _);
                    Checked++;
                    foreach (var hit in hits) if (!matched.ContainsKey(hit)) matched.Add(hit, source);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Skip(source, ex); }
            }
            foreach (var hit in matched)
                foreach (var file in byName[hit.Key])
                    Matches.Add(new LensMatch { File = file, Evidence = hit.Value, Allocated = file.Allocated });
        }

        // Sort references to the existing names by their characters from right to left. Every suffix
        // then occupies one contiguous range. Narrow it in place, without allocating substrings or
        // a node per character (the review can hold 100,000 names of up to 255 characters each).
        sealed class NameIndex
        {
            static readonly char[] Upper = Enumerable.Range(0, 65536).Select(i => char.ToUpperInvariant((char)i)).ToArray();
            readonly int[] first = new int[65536], end = new int[65536];
            readonly string[] names;
            readonly CancellationToken token;

            static int At(string name, int depth) => Upper[name[name.Length - 1 - depth]];

            internal NameIndex(string[] keys, CancellationToken token)
            {
                this.token = token;
                names = keys;
                try
                {
                    Array.Sort(names, (a, b) =>
                    {
                        token.ThrowIfCancellationRequested();
                        int n = Math.Min(a.Length, b.Length);
                        for (int depth = 0; depth < n; depth++)
                        {
                            int diff = At(a, depth) - At(b, depth);
                            if (diff != 0) return diff;
                        }
                        return a.Length - b.Length;
                    });
                }
                // Array.Sort wraps comparer exceptions.
                catch (InvalidOperationException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
                for (int i = 0; i < names.Length; i++)
                {
                    int c = At(names[i], 0);
                    if (end[c] == 0) first[c] = i;
                    end[c] = i + 1;
                }
            }

            int LowerBound(int lo, int hi, int depth, int target)
            {
                while (lo < hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    if (At(names[mid], depth) < target) lo = mid + 1;
                    else hi = mid;
                }
                return lo;
            }

            internal void Search(char[] block, int count, HashSet<string> hits)
            {
                for (int i = 0; i < count; i++)
                {
                    if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                    int c = Upper[block[i]], hi = end[c];
                    if (hi == 0) continue;
                    int lo = first[c];
                    for (int depth = 1; lo < hi; depth++)
                    {
                        // One complete name may itself be the ending of another.
                        while (lo < hi && names[lo].Length == depth) hits.Add(names[lo++]);
                        if (lo == hi || depth > i) break;
                        int next = Upper[block[i - depth]];
                        int min = At(names[lo], depth), max = At(names[hi - 1], depth);
                        if (next < min || next > max) break;
                        if (next > min) lo = LowerBound(lo, hi, depth, next);
                        if (next < max) hi = LowerBound(lo, hi, depth, next + 1);
                    }
                }
            }
        }
    }
}
