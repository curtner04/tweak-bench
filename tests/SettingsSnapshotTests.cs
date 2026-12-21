using System;
using System.IO;
using System.Linq;
using TweakBench.Core;

namespace TweakBench.Tests
{
    public static class SettingsSnapshotTests
    {
        public static void Run(T t)
        {
            int i = 0;
            var payload = SettingsSnapshot.Capture(item =>
            {
                int next = i++;
                if (next == 5) throw new IOException("private-path");
                if (next == 6) return null;
                return new TweakStatus {
                    State = (TweakState)next, Reason = "private-path", HasUndo = true,
                    Tweak = new Tweak { Id = "private-id" },
                    Changes = { new ChangeStatus { Current = "private-value" } }
                };
            });
            var rows = payload.TrimEnd('\n').Split('\n');
            t.Equal("Tweak Bench snapshot v1", rows[0], "versioned header");
            t.Equal("End\t" + Catalog.All.Count, rows.Last(), "complete footer");
            t.Equal(Catalog.All.Count + 2, rows.Length, "one line per setting");
            t.Check(!payload.Contains("private"), "no raw values, status data or errors");
            for (int k = 0; k < Catalog.All.Count; ++k)
                t.Equal(Catalog.All[k].Id + "\t" + (k < 5 ? (TweakState)k : TweakState.Unknown),
                    rows[k + 1], "allowlisted id and state " + k);
            var path = Path.Combine(t.TempFolder(), "before.txt");
            var reader = new Engine(new MemorySystem(), null);
            SettingsSnapshot.SaveNew(path, reader.Status);
            var before = File.ReadAllText(path);
            t.Check(before.Contains("\tOff\n") || before.Contains("\tOn\n"), "in-memory PC returned known states");
            t.Throws<IOException>(() => SettingsSnapshot.SaveNew(path, unused => null), "cannot overwrite baseline");
            t.Equal(before, File.ReadAllText(path), "first snapshot intact");
            t.Throws<ArgumentException>(() => SettingsSnapshot.SaveNew(path + ".exe", reader.Status), "text only");
        }
    }
}
