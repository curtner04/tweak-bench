using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    // A review group owns a disjoint set of files, never the recursive total of its folder.
    // Even the strongest hint is not permission to delete. Only LensCleanup can approve an individual path.
    public sealed class LensFinding
    {
        public string Kind, Path, Example, Reason, Owner;
        public long Bytes, Allocated, Count;
        public bool UnknownAllocation, Protected;
        public DateTime Newest;
        public long Footprint { get { return UnknownAllocation ? Bytes : Allocated; } }
        public long Rank { get { return Protected ? 0 : Footprint; } }
    }

    public sealed class LensReview
    {
        public const int MaxTracked = 100000, MaxActions = 10000, MaxGroups = 30000;
        readonly Dictionary<string, LensFinding> groups = new Dictionary<string, LensFinding>(StringComparer.OrdinalIgnoreCase);
        readonly List<LensEntry> hashes = new List<LensEntry>(), references = new List<LensEntry>();
        readonly SortedSet<LensEntry> choices = new SortedSet<LensEntry>(Comparer<LensEntry>.Create((a, b) =>
            a.Bytes != b.Bytes ? a.Bytes.CompareTo(b.Bytes) : StringComparer.Ordinal.Compare(a.Path, b.Path)));
        public long OmittedGroups, OmittedHashes, OmittedReferences, OmittedActions, Linked;
        public LensEntry[] Choices { get { return choices.Reverse().ToArray(); } }
        public LensEntry[] HashCandidates { get { return hashes.ToArray(); } }
        public LensEntry[] ReferenceCandidates { get { return references.ToArray(); } }

        static readonly HashSet<string> Vms = Extensions("vhd vhdx avhd avhdx vdi vmdk vmem vmsn vmrs qcow qcow2 hdd vhdset vsv");
        static readonly HashSet<string> Models = Extensions("safetensors gguf ckpt onnx pt pth tflite ggml");
        static readonly HashSet<string> Images = Extensions("png jpg jpeg webp bmp");
        static readonly HashSet<string> Originals = Extensions("uproject uasset umap unity blend psd sln csproj uplugin sav save");
        static readonly HashSet<string> Packages = Extensions("msi msix msixbundle appx appxbundle");
        static HashSet<string> Extensions(string names) { return new HashSet<string>(names.Split(' ').Select(n => "." + n), StringComparer.OrdinalIgnoreCase); }

        sealed class Rule
        {
            public string Kind, Tip, Folder;
            public bool Protect;
            public Rule(string kind, string tip, string folder = null, bool protect = false)
            { Kind = kind; Tip = tip; Folder = folder; Protect = protect; }
        }

        // Once per directory, not once per file. More specific folders win over profile and Temp roots.
        static readonly Regex Segments = new Regex(
            @"(?:\\(?<asset>VaultCache|FabLibrary|FabCache|Megascans Library|Fab\\Cache|Fab\\Downloads)|\\(?<derived>DerivedDataCache|ShaderCache|D3DSCache|DXCache|GLCache)" +
            @"|\\(?<engine>UE_\d+\.\d+|Unreal Engine\\Engine|Epic Games\\Launcher|Unity\\Hub\\Editor)" +
            @"|\\(?<project>Unreal Projects\\[^\\]+|Content\\Maps|Saved\\SaveGames|Saved Games|Assets\\Scenes)" +
            @"|\\(?<pkg>npm-cache\\_cacache|pip\\Cache|\.nuget\\packages|\.gradle\\caches|\.cargo\\registry|\.m2\\repository|\.yarn\\cache|yarn\\cache|pnpm\\store|go\\pkg\\mod)" +
            @"|\\(?<build>node_modules|\.next\\cache|\.gradle\\buildOutputCleanup|obj|target\\(?:debug|release)|Intermediate\\Build|Library\\Bee)" +
            @"|\\(?<trace>CrashDumps|WER\\(?:ReportArchive|ReportQueue)|Minidump|Traces|Diagnostics\\Logs)" +
            @"|\\(?<models>models|checkpoints|loras|\.ollama\\models|\.cache\\huggingface|huggingface\\hub)" +
            @"|\\(?<captures>screenshots?|captures?|auto[-_ ]?shots|crops?|ocr[-_ ]?crops|screen[-_ ]?shots|snaps)" +
            @"|\\(?<downloads>Downloads)|\\(?<generated>Code Cache|GPUCache|CachedData|CachedExtensions|CachedExtensionVSIXs|AssetCache|CachedAssets|DownloadCache|Cache\\Cache_Data|webcache[_0-9]*|Cache|Service Worker\\CacheStorage)" +
            @"|\\(?<temp>Temp|Tmp)|\\(?<bin>\$Recycle\.Bin)|\\(?<system>Windows\\(?:Installer|WinSxS|System32|SoftwareDistribution)|System Volume Information|ProgramData\\Package Cache)" +
            @")(?=\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        static readonly Regex Profile = new Regex(@"\\(?:AppData\\(?:Local|LocalLow|Roaming)|ProgramData)\\[^\\]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Auto = new Regex(@"(?:^|[-_ ])(?:auto|ocr|frame|scan|bot|debug|capture|detect|snapshot|screen(?:shot)?)[-_ ]*\d{3,}|^\d{8}[-_ ]\d{6}[-_]\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Crop = new Regex(@"(?:^|[\\_. -])(?:crops?|cropped|roi|ocr[-_ ]?crops?)(?:$|[\\_. -]|\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Manual = new Regex(@"(?:^|[\\_. -])(?:manual|saved|favorites?|pinned|keep|exported|originals?)(?:$|[\\_. -])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        sealed class Context
        {
            public string Path, Owner, CaptureRoot, ModelRoot;
            public Rule Default;
            public bool Downloads, Skip, ProtectedArea;
        }

        static Context Describe(string dir)
        {
            var c = new Context { Path = dir };
            Match profile = Profile.Match(dir);
            if (profile.Success)
            {
                string root = dir.Substring(0, profile.Index + profile.Length);
                c.Owner = Path.GetFileName(root);
                c.Default = new Rule("App data / profiles", "May remain after uninstall. Back up saves, accounts, licenses and settings. Check the publisher and reinstall plans first.", root, true);
            }
            // The positive boundary check keeps e.g. "CacheBackup" out of "Cache".
            foreach (Match m in Segments.Matches(dir))
            {
                int end = m.Index + m.Length;
                string root = dir.Substring(0, end);
                if (m.Groups["bin"].Success || m.Groups["system"].Success) { c.Skip = true; break; }
                if (m.Groups["temp"].Success && (c.Default == null || c.Default.Kind == "App data / profiles"))
                {
                    c.Default = Temp(root);
                    c.Owner = null;
                }
                if (m.Groups["downloads"].Success) c.Downloads = true;
                if (m.Groups["captures"].Success && c.CaptureRoot == null) c.CaptureRoot = root;
                if (m.Groups["models"].Success && c.ModelRoot == null) c.ModelRoot = root;
                if (m.Groups["engine"].Success || m.Groups["project"].Success)
                {
                    c.ProtectedArea = true;
                    c.Default = new Rule("Engine / project", "Keep editor installs, originals, source and saves. Use the launcher's version manager for engines.", root, true);
                }
                if (m.Groups["asset"].Success)
                    c.Default = new Rule("Downloaded assets", "Check your launcher's download library and re-download rights. Remove only verified downloads in its manager. Keep imported assets, edits and engine folders.", root);
                if (m.Groups["pkg"].Success)
                    c.Default = new Rule("Package cache", "Check the package manager's cache settings. Builds may need to restore packages online. Preserve private and offline dependencies.", root);
                if (m.Groups["build"].Success)
                    c.Default = new Rule("Build / dependencies", "Use the project's clean command after verifying the source, lockfile and restore process. Local edits or offline packages may be unique.", root, true);
                if (m.Groups["derived"].Success || m.Groups["generated"].Success)
                    c.Default = new Rule("Generated app cache", "Confirm which app owns it. Close the app and use its cache controls. Expect downloads or recompilation. Keep adjacent profiles.", root);
                if (m.Groups["trace"].Success) c.Default = Diagnostics(root);
            }
            return c;
        }
        static Rule Temp(string root) { return new Rule("Temp / unknown", "Location and dates cannot identify disposable files. Check Windows Storage for managed categories. Keep app state and virtual disks.", root, true); }
        static Rule Diagnostics(string root) { return new Rule("Dumps / diagnostic traces", "Keep evidence for open support cases. Stop any recording first. Use the originating tool or Windows Storage to manage diagnostics.", root); }

        // Workers visit one directory at a time. This single-entry cache never holds the scan tree.
        [ThreadStatic] static Context last;
        public void Observe(LensEntry file)
        {
            if (file.Skipped || file.IsDirectory || file.Bytes <= 0) return;
            if (file.Linked) { System.Threading.Interlocked.Increment(ref Linked); return; }
            string dir = file.Parent == null ? Path.GetDirectoryName(file.Path) : file.Parent.Path;
            var c = last != null && last.Path == dir ? last : (last = Describe(dir));
            if (c.Skip) return;
            string ext = Path.GetExtension(file.Name);
            bool model = !Vms.Contains(ext) && !Originals.Contains(ext) &&
                (Models.Contains(ext) || (c.ModelRoot != null && file.Bytes >= 1024 * 1024));
            bool shot = Images.Contains(ext) && (c.CaptureRoot != null || Crop.IsMatch(file.Name) || Auto.IsMatch(file.Name));
            bool eligible = (ext.Length == 0 || ext.Equals(".dmp", StringComparison.OrdinalIgnoreCase)) && LensCleanup.Eligible(file.Path);
            Rule r = c.Default;
            if (Vms.Contains(ext))
                r = new Rule("Virtual disks / VM state", "May be a live VM, emulator, container or WSL disk, even in Temp. Manage through the host after backing up.", dir, true);
            else if (Originals.Contains(ext))
                r = new Rule("Project originals / saves", "Keep source assets, projects and saves. Check version control, backups and the owning app.", dir, true);
            else if (model)
                r = new Rule("Model library", "Check configured model and workflow paths. Even identical copies may serve separate apps. Repoint and test both before considering a move.", c.ModelRoot ?? dir, true);
            else if (shot)
            {
                bool manual = Manual.IsMatch(file.Path);
                string kind = manual ? "Saved captures" : Crop.IsMatch(file.Path) ? "Possible generated crops" :
                    Auto.IsMatch(file.Name) ? "Repeated capture pattern" : "Captures / unknown";
                r = new Rule(kind, "Names only. Check references against the tool's database, manifests and settings. Manual captures and training data may be unique. No matches cannot establish safety.", c.CaptureRoot ?? dir, true);
            }
            else if (ext.Equals(".dmp", StringComparison.OrdinalIgnoreCase) || ext.Equals(".etl", StringComparison.OrdinalIgnoreCase) || ext.Equals(".mdmp", StringComparison.OrdinalIgnoreCase))
                r = Diagnostics(dir);
            else if (c.Downloads && (Packages.Contains(ext) || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(file.Name, "(setup|install|update)", RegexOptions.IgnoreCase)))
                r = new Rule("Installer downloads", "Confirm the installed version and a replacement download first. Keep offline installers and recovery media. Modified date does not prove use.", dir);
            if (c.ProtectedArea && r != null && !r.Protect)
                r = new Rule(r.Kind, "Inside a project, save or engine directory. Preserve it unless the owner confirms otherwise.", r.Folder, true);
            if (eligible && !c.ProtectedArea)
                r = new Rule("Cleanup candidates", "Open Cleanup for individual files. Preview verifies content, age, identity, links and access. A candidate may still be skipped.", c.Default?.Folder ?? dir);

            bool hash = model || (file.Bytes >= 100L * 1024 * 1024 && !Vms.Contains(ext) && !c.ProtectedArea && r?.Protect != true);
            if (r == null && !hash) return;
            string folder = r?.Folder;
            if (folder != null && file.Parent != null)
            {
                var root = file.Parent;
                while (root.Parent != null) root = root.Parent;
                if (root.Path.Length > folder.Length) folder = root.Path;
            }
            lock (groups)
            {
                if (hash)
                {
                    if (hashes.Count < MaxTracked) hashes.Add(file); else OmittedHashes++;
                }
                if (shot || model)
                {
                    file.ReviewKind = r.Kind;
                    if (references.Count < MaxTracked) references.Add(file); else OmittedReferences++;
                }
                if (eligible && r?.Kind == "Cleanup candidates")
                {
                    choices.Add(file);
                    if (choices.Count > MaxActions) { choices.Remove(choices.Min); OmittedActions++; }
                }
                if (r == null) return;
                string key = r.Kind + "|" + r.Protect + "|" + folder;
                LensFinding g;
                if (!groups.TryGetValue(key, out g))
                {
                    if (groups.Count >= MaxGroups) { OmittedGroups++; return; }
                    groups[key] = g = new LensFinding { Kind = r.Kind, Reason = r.Tip, Path = folder, Owner = c.Owner, Protected = r.Protect };
                }
                if (file.ModifiedUtc >= g.Newest) { g.Newest = file.ModifiedUtc; g.Example = file.Path; }
                g.Count++;
                g.Bytes += file.Bytes;
                if (file.Allocated < 0) g.UnknownAllocation = true;
                else g.Allocated += file.Allocated;
            }
        }

        public LensFinding[] Findings()
        {
            return groups.Values.OrderBy(g => g.Protected).ThenByDescending(g => g.Rank).ThenByDescending(g => g.Footprint).ThenBy(g => g.Path).ToArray();
        }

        public static string Ownership(LensFinding g, IEnumerable<LensApp> apps)
        {
            if (string.IsNullOrEmpty(g.Owner) || g.Owner.Length < 3) return "";
            var match = apps.FirstOrDefault(a => a.Name.IndexOf(g.Owner, StringComparison.OrdinalIgnoreCase) >= 0);
            return match == null ? "No installed name matched “" + g.Owner + "”. This may be a leftover or a portable, shared or differently named app."
                : "Possible owner by name only: " + match.Name + (match.Running ? " (running)." : ".");
        }
    }
}
