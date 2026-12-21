using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>Use synthetic registrations, launcher files and a simulated process list only.</summary>
    public static class LensAppsTests
    {
        static string Folder(string path) => Directory.CreateDirectory(path).FullName;
        static string Vdf(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        static void SteamRecord(string library, int id, string name, string install, string last, string size)
        {
            string apps = Folder(Path.Combine(library, "steamapps"));
            File.WriteAllText(Path.Combine(apps, "appmanifest_" + id + ".acf"),
                "\"AppState\" {\n \"appid\" \"" + id + "\" \"name\" " + Vdf(name) + " \"installdir\" " + Vdf(install) +
                " \"LastPlayed\" " + Vdf(last) + " \"LastUpdated\" \"1800000000\" \"SizeOnDisk\" " + Vdf(size) +
                " \"nested\" {\"LastPlayed\" \"1666666666\"} }");
        }

        public static void Run(T t)
        {
            string root = t.TempFolder(), steam = Folder(Path.Combine(root, "Client")), other = Folder(Path.Combine(root, "Other library"));
            string race = Folder(Path.Combine(other, @"steamapps\common\Racing"));
            string music = Folder(Path.Combine(steam, @"steamapps\common\Soundtrack"));
            string legacy = Folder(Path.Combine(root, @"Legacy"));
            Folder(Path.Combine(legacy, @"steamapps\common\Planets"));
            File.WriteAllText(Path.Combine(steam, @"steamapps\libraryfolders.vdf"),
                "// current and legacy\n\"libraryfolders\" {\"0\" {\"path\" " + Vdf(steam) + "}\n" +
                "\"1\" { \"path\" " + Vdf(other) + " \"apps\" { \"123\" \"300\" }} \"2\" " + Vdf(legacy) + " }");
            SteamRecord(other, 123, "Race \"Now\"", "Racing", "1500000000", "50000000000");
            SteamRecord(steam, 124, "Music", "Soundtrack", "0", "bad");
            SteamRecord(legacy, 125, "Planets", "Planets", "1630000000", "234567890");
            SteamRecord(steam, 120, "Traversal", @"..\common\Soundtrack", "1400000000", "10");
            SteamRecord(steam, 121, "Stale", "Absent", "1500000000", "456");
            File.WriteAllText(Path.Combine(steam, @"steamapps\appmanifest_122.acf"), "\"AppState\" {");
            string profile = Folder(Path.Combine(steam, @"userdata\333\config"));
            File.WriteAllText(Path.Combine(profile, "localconfig.vdf"),
                "UserLocalConfigStore { Software { VALVE { Steam { apps { 123 { LastPlayed 1600000000 } 124 { LastPlayed 99999999999 } " +
                "125 { LastPlayed 1420000000 } } } } } }");

            string epic = Folder(Path.Combine(root, "Launcher")), title = Folder(Path.Combine(root, "Arcade"));
            var json = new JavaScriptSerializer();
            File.WriteAllText(Path.Combine(epic, "game.item"), json.Serialize(new {
                DisplayName = "Arcade", InstallLocation = title, InstallSize = 8123456789L, bIsIncompleteInstall = false,
                LastUpdated = 1500000000, LaunchExecutable = "not-a-command.exe"
            }));
            File.WriteAllText(Path.Combine(epic, "engine.item"), json.Serialize(new {
                DisplayName = "Editor", AppName = "UE_5.0", InstallLocation = Folder(Path.Combine(root, "Engine")), InstallSize = 8145
            }));
            File.WriteAllText(Path.Combine(epic, "partial.item"), json.Serialize(new {
                DisplayName = "Partial", InstallLocation = title, InstallSize = 3000, bIsIncompleteInstall = true
            }));
            File.WriteAllText(Path.Combine(epic, "malformed.item"), "{");
            File.WriteAllText(Path.Combine(epic, "huge.item"), new string('a', (2 << 20) + 1));

            var warnings = new List<string>();
            var data = new LensApps.Inventory(CancellationToken.None, warnings.Add);
            data.AddSteamRoot(steam);
            data.AddSteamRoot(steam.ToUpperInvariant());
            data.Windows.Add(LensApps.Registered("Steam App 123", "Race", race, "12", false));
            data.Windows.Add(LensApps.Registered("Steam App 124", "Music", music, "44", false));
            data.Windows.Add(LensApps.Registered("demo1", "Arcade", title, "200", false));
            data.Windows.Add(LensApps.Registered("demo2", "Component", title, "500", false));
            data.Windows.Add(LensApps.Registered("demo2", "Component", title, "500", false));
            data.Windows.Add(LensApps.Registered("demo3", "Restricted", "", "9223372036854775807", true));
            var result = data.Finish(epic, new[] { Path.Combine(race, @"bin\game.exe"), music + @"-tools\helpers.exe" });

            t.Equal(7, result.Length, "bad, stale, incomplete and duplicate records omitted");
            t.Equal(1, warnings.Count, "coverage warning aggregated");
            t.Equal("Race \"Now\"", result.First().Name, "escaped name and descending size");
            var game = result.Single(x => x.SteamId == "123");
            t.Equal(50000000000L, game.Bytes, "manifest preferred over registration estimate");
            t.Check(game.LastPlayedUtc == DateTimeOffset.FromUnixTimeSeconds(1600000000).UtcDateTime &&
                    game.Activity.Contains("Steam last play") && game.Activity.Contains("game.exe") && game.Running, "profile play and running evidence combined");
            t.Check(game.Manage.Contains("Steam Library"), "manage game in launcher");
            var track = result.Single(x => x.SteamId == "124");
            t.Check(track.LastPlayedUtc == null && track.Activity.Contains("unknown") && !track.Running, "zero, future, nested fields and sibling processes do not count");
            t.Check(track.Bytes == 44 * 1024 && track.SizeSource == "Windows estimate", "Windows estimate only if manifest size missing");
            t.Check(result.Single(x => x.SteamId == "125").LastPlayedUtc == DateTimeOffset.FromUnixTimeSeconds(1630000000).UtcDateTime, "ACF play date wins over older profile");
            var arcade = result.Single(x => x.Name == "Arcade");
            t.Check(arcade.Source == "Epic" && arcade.Bytes == 8123456789L && arcade.Manage.Contains("Launcher") &&
                    arcade.Activity.Contains("unknown"), "Epic metadata never implies use");
            t.Check(result.Single(x => x.Name == "Editor").Manage.Contains("projects"), "engine installs flagged");
            t.Check(result.Single(x => x.Name == "Component").Bytes == 500 * 1024, "different shared-folder component retained");
            var locked = result.Single(x => x.Name == "Restricted");
            t.Check(locked.Bytes == -1 && locked.Path == "" && locked.Manage.Contains("non-removable"), "overflow, missing location and restricted apps");
            t.Check(LensApps.Registered("Fake", "Fake", @"relative\path", "0", false).Path == "", "relative locations unavailable");
            t.Throws<OperationCanceledException>(() => LensApps.Read(new CancellationToken(true)), "pre-cancelled operation reads no registry or live processes");
            t.Throws<OperationCanceledException>(() => LensDrive.Read(new CancellationToken(true)), "pre-cancelled volume query reads no drives");
            var unknown = new LensDrive();
            t.Check(unknown.Total == -1 && unknown.Free == -1 && unknown.BinBytes == -1 && unknown.BinCount == -1, "unavailable readings never treated as an empty bin or drive");
            DriveChanges(t);
            ExplorerActivity(t, root);
        }

        static void DriveChanges(T t)
        {
            string id = Guid.NewGuid().ToString("D"), other = Guid.NewGuid().ToString("D");
            t.Equal(id, LensDrive.ParseId(@"\\?\Volume{" + id.ToUpperInvariant() + @"}\"), "normalize Windows volume GUID path");
            t.Check(LensDrive.ParseId(@"Q:\") == "" && LensDrive.ParseId(@"\\?\Volume{" + Guid.Empty + @"}\") == "",
                "a letter or empty GUID is not a volume identity");
            var earlier = new LensDrive { Root = @"Q:\", VolumeId = id, Free = 100, BinBytes = 500, BinCount = 5 };
            var later = new LensDrive { Root = @"q:\", VolumeId = id.ToUpperInvariant(), Free = 210, BinBytes = 400, BinCount = 4 };
            var alias = new LensDrive { Root = @"R:\", VolumeId = id, Free = 97 };
            var reused = new LensDrive { Root = @"Q:\", VolumeId = other, Free = 600 };
            string report = LensDrive.Compare(new[] { earlier, alias }, new[] { alias, later });
            t.Check(report.Contains("100 → 210 (net +110)") && report.Contains("500 → 400") && report.Contains("5 → 4"),
                "compare free bytes, bin contents and item counts using volume and letter");
            t.Check(report.Contains("Same volume as") && report.Contains("concurrent activity"), "avoid duplicate drive changes and attribution");
            t.Check(LensDrive.Compare(new[] { later }, new[] { earlier }).Contains("net -110"), "show negative free-space delta");
            t.Check(LensDrive.Compare(new[] { earlier }, new[] { reused }).Contains("Change unknown"), "drive letter reused");
            t.Check(LensDrive.Compare(new[] { earlier }, Array.Empty<LensDrive>()).Contains("Change unknown"), "volume unavailable after removal");
            var unavailable = new LensDrive { Root = @"Q:\", VolumeId = id };
            t.Check(LensDrive.Compare(new[] { earlier }, new[] { unavailable }).Contains("net unknown"), "failed free-space query is not zero");
            unavailable.VolumeId = "";
            t.Check(LensDrive.Compare(new[] { unavailable }, new[] { unavailable }).Contains("Change unknown"), "missing identities never compare equal");
        }

        static void ExplorerActivity(T t, string root)
        {
            var data = new LensApps.Inventory(CancellationToken.None, null);
            string product = Folder(Path.Combine(root, @"Suite\Editor")), exe = Path.Combine(product, "Editor.exe");
            File.WriteAllText(exe, "fixture data");
            data.Windows.Add(LensApps.Registered("Suite", "Suite", Path.GetDirectoryName(product), "", false));
            data.Windows.Add(LensApps.Registered("Editor", "Editor", product, "100", false));
            var seen = new DateTime(2023, 9, 1, 11, 30, 0, DateTimeKind.Utc);
            var entry = new byte[72];
            entry[4] = 1;
            BitConverter.GetBytes(seen.ToFileTimeUtc()).CopyTo(entry, 60);
            t.Equal("Editor.exe", LensApps.Inventory.Decode("Rqvgbe.rkr"), "Explorer executable name decoded");
            data.RememberExplorer(LensApps.Inventory.Decode(exe), entry);
            BitConverter.GetBytes(seen.AddDays(1).ToFileTimeUtc()).CopyTo(entry, 60);
            data.RememberExplorer(LensApps.Inventory.Decode(Path.Combine(product, "Gone.exe")), entry);
            data.RememberExplorer(LensApps.Inventory.Decode(exe), entry.Take(68).ToArray());
            entry[4] = 0;
            data.RememberExplorer(LensApps.Inventory.Decode(exe), entry);
            var apps = data.Finish("", new[] { exe });
            var editor = apps.Single(a => a.Name == "Editor");
            t.Check(editor.Running && editor.ExplorerRecordUtc == seen && editor.Activity.Contains("UserAssist") &&
                    editor.Activity.Contains("uncertain"), "only plausible Explorer evidence with a matching executable, labelled as uncertain");
            var suite = apps.Single(a => a.Name == "Suite");
            t.Check(!suite.Running && !suite.ExplorerRecordUtc.HasValue, "the parent install does not inherit nested application activity");
        }
    }
}
