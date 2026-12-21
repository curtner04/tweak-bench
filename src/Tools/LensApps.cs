using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace TweakBench.Tools
{
    /// <summary>Inventory evidence only. Never an instruction to run an uninstaller or delete a directory.</summary>
    public sealed class LensApp
    {
        public string Name = "", Path = "", Source = "Windows", SteamId = "";
        public string Manage = "Windows Settings → Apps → Installed apps. Check the publisher before uninstalling.";
        public string Activity = "Last use unknown", SizeSource = "Unknown";
        public DateTime? LastPlayedUtc, ExplorerRecordUtc;
        public long Bytes = -1;
        public bool Running;
    }

    public static class LensApps
    {
        const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        const string SteamManage = "Steam Library → right-click the game → Manage → Uninstall. Check saves and mods first.";
        const string EpicManage = "Epic Games Launcher → Library → … → Uninstall. Check saves and mods first.";
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

        public static LensApp[] Read(CancellationToken token, Action<string> warning = null)
        {
            var data = new Inventory(token, warning);
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    data.Try(() => data.ReadRegistry(hive, view));
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (programs.Length != 0) data.AddSteamRoot(Path.Combine(programs, "Steam"));
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var images = new List<string>();
            data.Try(() => ReadImages(token, images));
            data.Try(data.ReadExplorerActivity);
            return data.Finish(common.Length == 0 ? "" : Path.Combine(common, @"Epic\EpicGamesLauncher\Data\Manifests"), images);
        }

        // Use limited query rights. Protected processes and processes that already exited may be missing.
        [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int size);

        static void ReadImages(CancellationToken token, List<string> images)
        {
            var processes = Process.GetProcesses();
            try
            {
                var buffer = new StringBuilder(32768);
                foreach (var process in processes)
                {
                    token.ThrowIfCancellationRequested();
                    using (var handle = OpenProcess(0x1000, false, process.Id))
                    {
                        int size = buffer.Capacity;
                        if (!handle.IsInvalid && QueryFullProcessImageName(handle, 0, buffer, ref size))
                            images.Add(buffer.ToString());
                    }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        // Never expand a relative path from a manifest or use an executable, URI or command line supplied by it.
        static string DirectoryPath(string value, bool library = false)
        {
            string path = (value ?? "").Trim().Trim('"').Replace('/', '\\');
            // A Steam library can be a volume root. Never attribute all activities on a drive to an app.
            if (library && path.Length == 3 && LensScan.IsLocalPath(path, true)) return path;
            path = path.TrimEnd('\\');
            return path.Length > 3 && LensScan.IsLocalPath(path, true) ? path : "";
        }

        static bool Number(string value) => !string.IsNullOrEmpty(value) && value.Length <= 10 && value.All(c => c >= '0' && c <= '9');

        static long Size(string value, long multiplier = 1)
        {
            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long n) &&
                n > 0 && n <= long.MaxValue / multiplier ? n * multiplier : -1;
        }

        internal static LensApp Registered(string key, string name, string location, string estimatedKb, bool locked)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var app = new LensApp { Name = name.Trim(), Path = DirectoryPath(location), Bytes = Size(estimatedKb, 1024) };
            if (app.Bytes >= 0) app.SizeSource = "Windows estimate";
            const string prefix = "Steam App ";
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Number(key.Substring(prefix.Length)))
            {
                app.SteamId = key.Substring(prefix.Length);
                app.Source = "Steam";
                app.Manage = SteamManage;
            }
            else if (locked) app.Manage = "Windows marks this component as non-removable. Check with its publisher.";
            else if (IgnoreCase.Equals(name, "Steam"))
                app.Manage = "Review games in the Steam Library first. Uninstalling Steam itself can remove installed games.";
            return app;
        }

        internal sealed class Inventory
        {
            readonly CancellationToken token;
            readonly Action<string> warning;
            readonly HashSet<string> roots = new HashSet<string>(IgnoreCase);
            readonly HashSet<string> libraries = new HashSet<string>(IgnoreCase);
            readonly Dictionary<string, DateTime> plays = new Dictionary<string, DateTime>();
            readonly Dictionary<string, DateTime> explorer = new Dictionary<string, DateTime>(IgnoreCase);
            readonly List<LensApp> games = new List<LensApp>();
            internal readonly List<LensApp> Windows = new List<LensApp>();
            int missed;
            long remaining = 256L << 20;

            internal Inventory(CancellationToken token, Action<string> warning)
            {
                this.token = token;
                this.warning = warning;
            }

            internal void Try(Action read)
            {
                token.ThrowIfCancellationRequested();
                try { read(); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { missed++; }
            }

            internal void ReadRegistry(RegistryHive hive, RegistryView view)
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                {
                    Try(() => {
                        using (var steam = root.OpenSubKey(@"Software\Valve\Steam"))
                            if (steam != null) AddSteamRoot((steam.GetValue("SteamPath") ?? steam.GetValue("InstallPath")) as string);
                    });
                    using (var keys = root.OpenSubKey(Uninstall))
                    {
                        if (keys == null) return;
                        foreach (string id in keys.GetSubKeyNames())
                            Try(() => {
                                using (var k = keys.OpenSubKey(id))
                                {
                                    if (k == null || Convert.ToString(k.GetValue("SystemComponent")) == "1") return;
                                    var item = Registered(id, k.GetValue("DisplayName") as string, k.GetValue("InstallLocation") as string,
                                        Convert.ToString(k.GetValue("EstimatedSize")), Convert.ToString(k.GetValue("NoRemove")) == "1");
                                    if (item != null) Windows.Add(item);
                                }
                            });
                    }
                }
            }

            internal void AddSteamRoot(string value)
            {
                string path = DirectoryPath(value, library: true);
                if (path.Length != 0) roots.Add(path);
            }

            // UserAssist is a partial shell activity log. Even "Open file location" can update a record.
            // Never interpret it as proof of a launch or use the absence of a record as a reason to remove an app.
            internal void ReadExplorerActivity()
            {
                const string location = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count";
                using (var key = Registry.CurrentUser.OpenSubKey(location))
                {
                    if (key == null) return;
                    foreach (string encoded in key.GetValueNames())
                        Try(() => RememberExplorer(encoded, key.GetValue(encoded) as byte[]));
                }
            }

            internal static string Decode(string name)
            {
                var chars = name.ToCharArray();
                for (int i = 0; i < chars.Length; i++)
                {
                    char c = chars[i];
                    if (c >= 'A' && c <= 'Z') chars[i] = (char)('A' + (c - 'A' + 13) % 26);
                    if (c >= 'a' && c <= 'z') chars[i] = (char)('a' + (c - 'a' + 13) % 26);
                }
                return new string(chars);
            }

            internal void RememberExplorer(string encoded, byte[] bytes)
            {
                if (bytes == null || bytes.Length != 72 || BitConverter.ToUInt32(bytes, 4) == 0) return;
                long fileTime = BitConverter.ToInt64(bytes, 60);
                if (fileTime < 125911584000000000L || fileTime > DateTime.UtcNow.ToFileTimeUtc()) return;
                string path = Decode(encoded);
                if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
                if (path.StartsWith("{") && path.IndexOf('\\') == 38)
                {
                    Environment.SpecialFolder folder;
                    switch (path.Substring(0, 38).ToUpperInvariant())
                    {
                        case "{905E63B6-C1BF-494E-B29C-65B732D3D21A}": folder = Environment.SpecialFolder.ProgramFiles; break;
                        case "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}": folder = Environment.SpecialFolder.ProgramFilesX86; break;
                        case "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}": folder = Environment.SpecialFolder.LocalApplicationData; break;
                        default: return;
                    }
                    path = Environment.GetFolderPath(folder) + path.Substring(38);
                }
                if (path.Length < 4 || path[1] != ':' || path[2] != '\\') return;
                var date = DateTime.FromFileTimeUtc(fileTime);
                if (!explorer.TryGetValue(path, out var old) || date > old) explorer[path] = date;
            }

            // Prefer the most specific match, e.g. a game rather than the launcher which owns its parent folder.
            static string OwningFolder(string image, HashSet<string> installs)
            {
                int end = image.LastIndexOf('\\');
                while (end > 2)
                {
                    string dir = image.Substring(0, end);
                    if (installs.Contains(dir)) return dir;
                    end = image.LastIndexOf('\\', end - 1);
                }
                return "";
            }

            internal LensApp[] Finish(string epic, IEnumerable<string> images)
            {
                token.ThrowIfCancellationRequested();
                foreach (string root in roots)
                {
                    libraries.Add(root);
                    foreach (string folder in new[] { "steamapps", "config" })
                        Try(() => {
                            string text = Manifest(Path.Combine(root, folder, "libraryfolders.vdf"), optional: true);
                            if (text != null) ReadLibraries(text);
                        });

                    // ACF LastPlayed may be missing. Also look at local Steam profiles, taking the latest
                    // matching app record. Retain only app IDs and timestamps, never profile information.
                    Try(() => {
                        string users = Path.Combine(root, "userdata");
                        if (!LensScan.IsLocalPath(users, true)) return;
                        int profiles = 0;
                        foreach (var profile in LensScan.Children(users, token))
                        {
                            if (!profile.IsDirectory || profile.Skipped || !Number(profile.Name)) continue;
                            if (++profiles > 32) { missed++; break; }
                            Try(() => {
                                string text = Manifest(Path.Combine(profile.Path, @"config\localconfig.vdf"), optional: true, limit: 16 << 20);
                                if (text != null) ReadProfile(text);
                            });
                        }
                    });
                }
                foreach (string library in libraries)
                    Try(() => ReadFiles(Path.Combine(library, "steamapps"), "appmanifest_", ".acf", ReadSteam));
                if (epic.Length != 0) Try(() => ReadFiles(epic, "", ".item", ReadEpic));

                var bySteamId = games.Where(x => x.SteamId.Length != 0).ToLookup(x => x.SteamId);
                var byPath = games.Where(x => x.Path.Length != 0).ToLookup(x => x.Path + "\n" + x.Name, IgnoreCase);
                var result = new List<LensApp>(games);
                // Preserve distinct installs and components that happen to share a directory.
                foreach (var group in Windows.GroupBy(x => x.Name + "\n" + x.Path + "\n" + x.SteamId, IgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    var app = group.OrderByDescending(x => x.Bytes).First();
                    var match = app.SteamId != "" ? bySteamId[app.SteamId].FirstOrDefault() : byPath[app.Path + "\n" + app.Name].FirstOrDefault();
                    if (match == null) result.Add(app);
                    else if (match.Bytes < 0 && app.Bytes >= 0)
                    {
                        match.Bytes = app.Bytes;
                        match.SizeSource = app.SizeSource;
                    }
                }
                var running = new Dictionary<string, string>(IgnoreCase);
                var installs = new HashSet<string>(result.Select(a => a.Path).Where(p => p.Length != 0), IgnoreCase);
                foreach (var image in images)
                {
                    string dir = OwningFolder(image, installs);
                    if (dir.Length != 0) running[dir] = image.Substring(image.LastIndexOf('\\') + 1);
                }
                var recent = new Dictionary<string, string>(IgnoreCase);
                foreach (var image in explorer.OrderByDescending(p => p.Value))
                {
                    token.ThrowIfCancellationRequested();
                    string dir = OwningFolder(image.Key, installs);
                    if (dir.Length != 0 && !recent.ContainsKey(dir) && LensScan.IsLocalPath(image.Key, false))
                        recent[dir] = image.Key;
                }

                var merged = result.GroupBy(a => a.Path + "\n" + a.Name + "\n" + a.SteamId, IgnoreCase)
                    .Select(g => g.OrderByDescending(a => a.Bytes).First()).ToArray();
                foreach (var app in merged)
                {
                    token.ThrowIfCancellationRequested();
                    if (plays.TryGetValue(app.SteamId, out DateTime played))
                    {
                        app.LastPlayedUtc = played;
                        app.Activity = "Steam last play recorded " + played.ToLocalTime().ToString("g") + " (may include other profiles)";
                    }
                    else if (recent.TryGetValue(app.Path, out string exe))
                    {
                        app.ExplorerRecordUtc = explorer[exe];
                        app.Activity = "Explorer activity for " + exe.Substring(exe.LastIndexOf('\\') + 1) + " on " +
                            explorer[exe].ToLocalTime().ToString("g") + " (UserAssist, launch uncertain)";
                    }
                    if (running.TryGetValue(app.Path, out string process))
                    {
                        app.Running = true;
                        app.Activity = "Running from this folder at check: " + process + ". " + app.Activity;
                    }
                }
                if (missed > 0) warning?.Invoke("App inventory is partial. Some records were unreadable, too large, outdated or unavailable.");
                return merged.OrderByDescending(x => x.Bytes).ThenBy(x => x.Name, IgnoreCase).ToArray();
            }

            void ReadFiles(string directory, string prefix, string suffix, Action<string, string> parse)
            {
                if (!LensScan.IsLocalPath(directory, true)) return;
                int count = 0;
                foreach (var item in LensScan.Children(directory, token))
                {
                    if (item.IsDirectory || item.Skipped || !item.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                        !item.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (++count > 10000 || remaining <= 0) { missed++; break; }
                    Try(() => parse(item.Path, Manifest(item.Path)));
                }
            }

            string Manifest(string path, bool optional = false, int limit = 2 << 20)
            {
                if (!LensScan.IsLocalPath(path, false))
                {
                    if (optional) return null;
                    throw new IOException();
                }
                const uint OpenReparse = 0x00200000, NoRecall = 0x00100000;
                using (var h = CreateFileW(@"\\?\" + path, 0x80000000, 7, IntPtr.Zero, 3, OpenReparse | NoRecall, IntPtr.Zero))
                {
                    var final = new StringBuilder(32768);
                    if (h.IsInvalid || GetFinalPathNameByHandleW(h, final, final.Capacity, 0) == 0 ||
                        !IgnoreCase.Equals(final.ToString(), @"\\?\" + path) ||
                        !GetFileInformationByHandleEx(h, 9, out var info, 8) ||
                        (info.Attributes & (0x10 | 0x400 | 0x1000 | 0x40000 | 0x400000)) != 0)
                        throw new IOException();
                    using (var stream = new FileStream(h, FileAccess.Read))
                    {
                        long length = stream.Length;
                        if (length < 1 || length > limit || length > remaining) throw new InvalidDataException();
                        remaining -= length;
                        var data = new byte[(int)length];
                        for (int i = 0; i < data.Length;)
                        {
                            token.ThrowIfCancellationRequested();
                            int read = stream.Read(data, i, Math.Min(65536, data.Length - i));
                            if (read <= 0) throw new EndOfStreamException();
                            i += read;
                        }
                        return Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
                    }
                }
            }

            [StructLayout(LayoutKind.Sequential)] struct AttributeTag { public uint Attributes, Tag; }
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, int creation, uint flags, IntPtr template);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder name, int length, int flags);
            [DllImport("kernel32.dll")]
            static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out AttributeTag info, int size);

            void ReadLibraries(string text)
            {
                var found = new List<string>();
                KeyValues(text, (path, key, value) => {
                    if (path.Count == 0 || !IgnoreCase.Equals(path[0], "libraryfolders")) return;
                    if ((path.Count == 2 && Number(path[1]) && IgnoreCase.Equals(key, "path")) ||
                        (path.Count == 1 && Number(key))) found.Add(value);
                });
                foreach (string location in found)
                {
                    token.ThrowIfCancellationRequested();
                    if (libraries.Count >= 128) { missed++; break; }
                    string path = DirectoryPath(location, library: true);
                    if (path != "") libraries.Add(path);
                    else missed++;
                }
            }

            void ReadProfile(string text)
            {
                var found = new Dictionary<string, string>();
                KeyValues(text, (path, key, value) => {
                    if (path.Count == 6 && IgnoreCase.Equals(path[0], "UserLocalConfigStore") &&
                        IgnoreCase.Equals(path[1], "Software") && IgnoreCase.Equals(path[2], "Valve") &&
                        IgnoreCase.Equals(path[3], "Steam") && IgnoreCase.Equals(path[4], "apps") &&
                        Number(path[5]) && IgnoreCase.Equals(key, "LastPlayed")) found[path[5]] = value;
                });
                foreach (var pair in found) RememberPlay(pair.Key, pair.Value);
            }

            void RememberPlay(string id, string raw)
            {
                // Missing, zero, malformed and future times are unknown, never evidence of disuse.
                long seconds = Size(raw);
                if (seconds < 946684800 || seconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return;
                var date = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
                if (!plays.TryGetValue(id, out DateTime old) || date > old) plays[id] = date;
            }

            void ReadSteam(string manifest, string text)
            {
                var fields = new Dictionary<string, string>(IgnoreCase);
                KeyValues(text, (path, key, value) => {
                    if (path.Count == 1 && IgnoreCase.Equals(path[0], "AppState")) fields[key] = value;
                });
                string id = fields["appid"], folder = fields["installdir"], name = fields["name"].Trim();
                if (!Number(id) || !IgnoreCase.Equals(Path.GetFileName(manifest), "appmanifest_" + id + ".acf") ||
                    folder.Length == 0 || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    folder.EndsWith(".") || folder != folder.Trim() || name.Length == 0) throw new InvalidDataException();
                string location = DirectoryPath(Path.Combine(Path.GetDirectoryName(manifest), "common", folder));
                if (location.Length == 0) throw new InvalidDataException();
                fields.TryGetValue("SizeOnDisk", out string rawSize);
                long size = Size(rawSize);
                if (fields.TryGetValue("LastPlayed", out string played)) RememberPlay(id, played);
                games.Add(new LensApp {
                    Name = name, Source = "Steam", SteamId = id, Path = location, Bytes = size,
                    SizeSource = size < 0 ? "Unknown" : "Steam manifest", Manage = SteamManage
                });
            }

            void ReadEpic(string manifest, string text)
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 2 << 20, RecursionLimit = 24 };
                var fields = serializer.DeserializeObject(text) as Dictionary<string, object>;
                if (fields == null || !IgnoreCase.Equals(Path.GetExtension(manifest), ".item")) throw new InvalidDataException();
                if (fields.TryGetValue("bIsIncompleteInstall", out object partial) && !IgnoreCase.Equals(Convert.ToString(partial), "false"))
                    return;
                string name = (fields["DisplayName"] as string ?? "").Trim();
                string location = DirectoryPath(fields["InstallLocation"] as string);
                if (name.Length == 0 || location.Length == 0) throw new InvalidDataException();
                fields.TryGetValue("InstallSize", out object rawSize);
                long size = Size(Convert.ToString(rawSize, CultureInfo.InvariantCulture));
                bool engine = name.StartsWith("Unreal Engine", StringComparison.OrdinalIgnoreCase) ||
                    (fields.TryGetValue("AppName", out object code) && (code as string ?? "").StartsWith("UE_", StringComparison.OrdinalIgnoreCase));
                games.Add(new LensApp {
                    Name = name, Source = "Epic", Path = location, Bytes = size,
                    SizeSource = size < 0 ? "Unknown" : "Epic manifest",
                    Manage = engine ? "Epic Games Launcher → Unreal Engine → Library. Check projects and plugins before removing an engine." : EpicManage
                });
            }

            // Steam's text KeyValues format. Keep only the exact fields needed, preserving nesting so a
            // LastPlayed entry inside an unrelated section can't be mistaken for game activity.
            void KeyValues(string text, Action<List<string>, string, string> field)
            {
                int i = 0;
                var path = new List<string>();
                string key = null;
                while (i < text.Length)
                {
                    token.ThrowIfCancellationRequested();
                    char c = text[i++];
                    if (char.IsWhiteSpace(c)) continue;
                    if (c == '/' && i < text.Length && text[i] == '/')
                    {
                        while (i < text.Length && text[i] != '\n') i++;
                        continue;
                    }
                    if (c == '{')
                    {
                        if (key == null || path.Count >= 64) throw new InvalidDataException();
                        path.Add(key);
                        key = null;
                        continue;
                    }
                    if (c == '}')
                    {
                        if (key != null || path.Count == 0) throw new InvalidDataException();
                        path.RemoveAt(path.Count - 1);
                        continue;
                    }
                    string value;
                    if (c == '"')
                    {
                        var buffer = new StringBuilder();
                        while (i < text.Length && text[i] != '"')
                        {
                            char ch = text[i++];
                            if (ch == '\\' && i < text.Length && (text[i] == '\\' || text[i] == '"')) ch = text[i++];
                            buffer.Append(ch);
                        }
                        if (i >= text.Length) throw new InvalidDataException();
                        i++;
                        value = buffer.ToString();
                    }
                    else
                    {
                        int start = i - 1;
                        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}') i++;
                        value = text.Substring(start, i - start);
                    }
                    if (key == null) key = value;
                    else { field(path, key, value); key = null; }
                }
                if (path.Count != 0 || key != null) throw new InvalidDataException();
            }
        }
    }
}
