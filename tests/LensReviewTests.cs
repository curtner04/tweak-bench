using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    public static class LensReviewTests
    {
        public static void Run(T t)
        {
            Classify(t);
            Duplicates(t);
            References(t);
        }

        // These names are synthetic inputs to the classifier only. No live profile reads.
        static LensEntry Sample(string relative, long logical = 100, long allocated = 4096)
        {
            return new LensEntry(@"Q:\Example\" + relative, false) {
                Bytes = logical, Allocated = allocated,
                ModifiedUtc = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };
        }

        static void Classify(T t)
        {
            var review = new LensReview();
            var samples = new[] {
                Sample(@"Temp\work\disk.vhdx", 8L << 30), Sample(@"Temp\work\old.tmp"),
                Sample(@"AppData\Local\SketchDesk\settings.json"),
                Sample(@"AppData\Local\SketchDesk\Cache\thumb.bin", 9000, 16384),
                Sample(@"AppData\Local\SketchDesk\Cache\Maps\Original.umap"),
                Sample(@"AppData\Local\SketchDesk\Cache\Traces\report.etl", 65536, 4096),
                Sample(@"Downloads\game-setup.EXE"), Sample(@"Downloads\release.msi"),
                Sample(@"Epic\VaultCache\bundle\part.pak", 6000, 8192),
                Sample(@"Epic\UE_5.4\Engine\Binaries\editor.dll"),
                Sample(@"Unreal Projects\Scene\Content\Maps\World.uasset"),
                Sample(@"Saved Games\Adventure\Slot1.sav"),
                Sample(@".nuget\packages\component\package.zip"),
                Sample(@"project\node_modules\module\file.js")
            };
            foreach (var file in samples) review.Observe(file);
            review.Observe(Sample(@"Windows\Installer\system.msi"));
            review.Observe(Sample(@"$Recycle.Bin\Downloads\previous.msi"));
            review.Observe(Sample(@"ProgramData\Package Cache\old.msi"));
            review.Observe(Sample(@"CacheBackup\other.txt"));
            var link = Sample(@"models\alias.gguf");
            link.Linked = true;
            review.Observe(link);
            var skipped = Sample(@"Downloads\unavailable.msi");
            skipped.Skipped = true;
            review.Observe(skipped);

            var rows = review.Findings();
            t.Equal((long)samples.Length, rows.Sum(x => x.Count), "only classified ordinary files contribute once");
            t.Equal(samples.Sum(x => x.Bytes), rows.Sum(x => x.Bytes), "nested groups have disjoint logical totals");
            t.Equal(samples.Sum(x => x.Allocated), rows.Sum(x => x.Allocated), "nested groups have disjoint physical totals");
            t.Equal(1L, review.Linked, "linked names excluded from estimates");
            t.Check(rows.All(x => x.Example != null && x.Reason.Length > 0), "each finding has a path and rationale");
            t.Check(rows.First().Kind == "Generated app cache" && rows.First().Rank == 16384, "rank by allocation before logical length");
            t.Check(rows.Where(x => x.Protected).All(x => x.Rank == 0), "protected items have no reclaim estimate");
            t.Check(rows.Single(x => x.Kind == "Virtual disks / VM state").Protected, "even old Temp VM disks stay protected");
            t.Check(rows.Single(x => x.Kind == "Temp / unknown").Protected, "an old timestamp alone is insufficient");
            t.Check(rows.Single(x => x.Kind == "Engine / project").Protected, "keep engines distinct from downloaded assets");
            t.Equal(6000L, rows.Single(x => x.Kind == "Downloaded assets").Bytes, "download library identified separately");
            t.Equal(3L, rows.Where(x => x.Protected && x.Kind == "Project originals / saves").Sum(x => x.Count), "keep originals and saves in mixed locations");
            t.Equal(2L, rows.Single(x => x.Kind == "Installer downloads").Count, "installer extensions and names");
            t.Check(rows.Any(x => x.Kind == "Package cache") && rows.Any(x => x.Kind == "Build / dependencies" && x.Protected),
                "package caches separated from installed dependencies");
            t.Equal(65536L, rows.Single(x => x.Kind == "Dumps / diagnostic traces").Bytes, "trace excluded from parent cache");
            var profile = rows.Single(x => x.Kind == "App data / profiles");
            t.Check(profile.Protected && profile.Count == 1 && profile.Owner == "SketchDesk", "possible leftover profile stays separate and protected");
            t.Check(LensReview.Ownership(profile, Array.Empty<LensApp>()).Contains("may"), "absence of a registry name is inconclusive");
            t.Check(LensReview.Ownership(profile, new[] { new LensApp { Name = "SketchDesk Suite", Running = true } }).Contains("running"),
                "possible running owner called out");
            t.Check(!review.Choices.Any() && !review.HashCandidates.Any(), "review labels never grant cleanup and VM disks stay out of hashing");
            var fast = new LensReview();
            fast.Observe(Sample(@"Downloads\setup.exe", 1234, -1));
            t.Check(fast.Findings().Single().UnknownAllocation, "fast mode does not claim to know allocation");

            var protectedTree = new LensReview();
            protectedTree.Observe(Sample(@"Saved Games\Adventure\Cache\state.bin"));
            protectedTree.Observe(Sample(@"Unreal Projects\Scene\Traces\session.etl"));
            protectedTree.Observe(Sample(@"Epic\UE_5.4\Engine\Cache\index.dat"));
            t.Check(protectedTree.Findings().Sum(g => g.Count) == 3 &&
                protectedTree.Findings().All(g => g.Protected && g.Rank == 0),
                "cache and trace names never undo protection for projects, engines or saves");

            var mixed = new LensReview();
            mixed.Observe(Sample(@"Temp\models\machine.vmdk", 512L << 20));
            mixed.Observe(Sample(@"models\world.uasset", 150L << 20));
            mixed.Observe(Sample(@"models\weights.bin", 7L << 20));
            t.Check(mixed.HashCandidates.Select(x => x.Name).SequenceEqual(new[] { "weights.bin" }) &&
                mixed.ReferenceCandidates.Select(x => x.Name).SequenceEqual(new[] { "weights.bin" }),
                "a model folder cannot enroll VM disks or project originals in content checks");
        }

        static void Duplicates(T t)
        {
            string root = Directory.CreateDirectory(Path.Combine(t.TempFolder(), "models")).FullName;
            var bytes = new byte[1024 * 1024 + 317];
            bytes[0] = 1;
            string digest;
            using (var sha = SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            File.WriteAllBytes(Path.Combine(root, "one.gguf"), bytes);
            File.WriteAllBytes(Path.Combine(root, "two.safetensors"), bytes);
            bytes[bytes.Length - 1] = 1; // matches the entire first MiB
            File.WriteAllBytes(Path.Combine(root, "different.pt"), bytes);
            File.WriteAllBytes(Path.Combine(root, "unique.onnx"), new byte[999]);
            var review = new LensReview();
            new LensScan(root, true).Run(CancellationToken.None, review.Observe);
            t.Check(review.Findings().Single().Protected && !review.Choices.Any(), "models remain protected");
            var candidates = review.HashCandidates;
            t.Equal(4, candidates.Length, "models are hash candidates even at small sizes");
            var evidence = new LensEvidence();
            evidence.FindDuplicates(candidates, CancellationToken.None);
            t.Equal(3, evidence.Checked, "only equal-size candidates read");
            t.Equal(3L * bytes.Length, evidence.ReadBytes, "hash covers every byte including final partial block");
            t.Equal(2, evidence.Matches.Count, "different tail excludes a same-size file");
            t.Check(evidence.Matches.All(x => x.Evidence == digest && x.Copies == 2 && x.Allocated > 0), "full SHA-256 and copy counts");
            var a = candidates.Single(x => x.Name == "one.gguf");
            var b = candidates.Single(x => x.Name == "two.safetensors");
            var alias = new LensEvidence();
            alias.FindDuplicates(new[] { a, a }, CancellationToken.None);
            t.Check(!alias.Matches.Any(), "repeated file identity is not a copy");
            using (var stop = new CancellationTokenSource())
            {
                var cancelled = new LensEvidence();
                t.Throws<OperationCanceledException>(() => cancelled.FindDuplicates(candidates, stop.Token, _ => stop.Cancel()),
                    "cancel running hash pass");
                t.Check(!cancelled.Matches.Any(), "partial hashes never reported");
            }
            using (File.Open(b.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var busy = new LensEvidence();
                busy.FindDuplicates(new[] { a, b }, CancellationToken.None);
                t.Check(!busy.Matches.Any() && busy.Skipped == 1 && busy.Problems.Single().Contains(b.Path), "locked candidate reported");
            }
            if (new DriveInfo(root).DriveFormat == "NTFS")
            {
                string another = Path.Combine(root, "link.gguf");
                t.Check(CreateHardLinkW(another, a.Path, IntPtr.Zero), "create a new link after scanning");
                var linked = new LensEvidence();
                linked.FindDuplicates(new[] { a, b }, CancellationToken.None);
                t.Check(linked.Skipped == 1 && !linked.Matches.Any(), "new links detected at hash time");
                File.Delete(another);
            }
            File.SetLastWriteTimeUtc(b.Path, b.ModifiedUtc.AddDays(-1));
            var stale = new LensEvidence();
            stale.FindDuplicates(new[] { a, b }, CancellationToken.None);
            t.Check(stale.Skipped == 1 && !stale.Matches.Any(), "reject changed metadata even when bytes still match");
        }

        static void References(T t)
        {
            string root = t.TempFolder();
            string capture = Directory.CreateDirectory(Path.Combine(root, "Screenshots")).FullName;
            foreach (string relative in new[] { @"Saved\frame_123.png", @"Crops\crop_003.png", @"Bot\auto_101.png",
                @"Bot\auto_102.png", @"Previous\AUTO_102.PNG", @"Other\Landscape.png", @"Other\Ångström.png" })
            {
                string path = Path.Combine(capture, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, new byte[32]);
            }
            var review = new LensReview();
            new LensScan(capture, false).Run(CancellationToken.None, review.Observe);
            var rows = review.Findings();
            t.Check(rows.All(x => x.Protected) && !review.Choices.Any(), "no automatic cleanup of possible captures");
            t.Equal(1L, rows.Single(x => x.Kind == "Saved captures").Count, "manual folder overrides auto-looking file name");
            t.Equal(1L, rows.Single(x => x.Kind == "Possible generated crops").Count, "possible crops distinguished");
            t.Equal(3L, rows.Single(x => x.Kind == "Repeated capture pattern").Count, "repeated naming pattern");
            t.Equal(2L, rows.Single(x => x.Kind == "Captures / unknown").Count, "unknown screenshots stay unknown");
            var candidates = review.ReferenceCandidates;
            t.Equal(7, candidates.Length, "all candidates inspected for dependencies");
            // Split a multibyte UTF-8 character at 64 KiB and another name at 64 KiB + 1024.
            string db = Path.Combine(root, "catalog.db"), settings = Path.Combine(root, "paths.dat");
            using (var data = File.Create(db))
            {
                data.Write(new byte[65535], 0, 65535);
                byte[] wide = Encoding.UTF8.GetBytes("åNGSTRÖM.PNG\0");
                data.Write(wide, 0, wide.Length);
                data.Position = 66555;
                byte[] value = Encoding.UTF8.GetBytes("AUTO_102.png\0frame_123.png\0AUTO_100.PNG\0");
                data.Write(value, 0, value.Length);
            }
            File.WriteAllBytes(settings, new byte[] { 255 }.Concat(Encoding.Unicode.GetBytes(@"Crops\CROP_003.PNG")).ToArray());
            var evidence = new LensEvidence();
            evidence.CheckReferences(candidates, new[] { db, settings, db, Path.Combine(root, "missing") }, CancellationToken.None);
            t.Check(evidence.Checked == 2 && evidence.Skipped == 1, "source deduplication and missing source report");
            t.Equal(new FileInfo(db).Length + new FileInfo(settings).Length, evidence.ReadBytes, "overlap does not inflate reads");
            t.Equal(4, evidence.Matches.Count(x => x.Evidence == db), "binary text catches both ambiguous names and manual capture");
            t.Check(evidence.Matches.Any(x => x.File.Name == "Ångström.png" && x.Evidence == db), "case-insensitive UTF-8 names across buffers");
            t.Equal("crop_003.png", evidence.Matches.Single(x => x.Evidence == settings).File.Name, "odd-aligned UTF-16LE settings");
            t.Check(!evidence.Matches.Any(x => x.File.Name == "Landscape.png" || x.File.Name == "auto_101.png"),
                "unmatched files stay outside possible references");
            t.Check(review.Findings().All(x => x.Protected) && !review.Choices.Any(), "lack of matches never enables cleanup");

            string suffix = Path.Combine(root, "suffix.txt");
            File.WriteAllText(suffix, "long-x.png");
            var ambiguous = new LensEvidence();
            ambiguous.CheckReferences(new[] { Sample("x.png"), Sample("long-x.png"), Sample("z.png") }, new[] { suffix }, CancellationToken.None);
            t.Check(ambiguous.Matches.Select(x => x.File.Name).OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(new[] { "long-x.png", "x.png" }), "include ambiguous suffixes and exclude unrelated filenames");
            using (var stop = new CancellationTokenSource())
            {
                stop.Cancel();
                t.Throws<OperationCanceledException>(() => new LensEvidence().CheckReferences(candidates, new[] { db }, stop.Token),
                    "stop a reference check");
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string name, string existing, IntPtr security);
    }
}
