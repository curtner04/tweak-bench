using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>GPU power limit: parsing, ranges, the nvidia-smi commands and the startup task, all against MemorySystem (no real card is touched).</summary>
    public static class GpuPowerTests
    {
        const string Smi = @"C:\Windows\System32\nvidia-smi.exe";
        const string U5090 = "GPU-0a1b2c3d-1111-4222-8333-444455556666", U3070 = "GPU-7e8f9a0b-aaaa-4bbb-8ccc-ddddeeeeffff";
        const string Csv = "0, NVIDIA GeForce RTX 5090, " + U5090 + ", 72.58, 600.00, 600.00, 400.00, 600.00\r\n"
            + "1, NVIDIA GeForce RTX 3070, " + U3070 + ", 21.24, 150.00, 220.00, 100.00, 240.00\r\n";

        public static void Run(T t)
        {
            var cards = GpuPower.Parse(Csv);
            t.Equal(2, cards.Count, "two cards parsed");
            t.Equal(U3070, cards[1].Uuid, "uuid");
            t.Equal(400, cards[0].LowestW, "5090 lowest");
            t.Equal(240, cards[1].HighestW, "3070 highest");
            t.Check(!cards[0].IsLimited && cards[1].IsLimited, "limited flag");
            t.Check(cards[0].CanLimit, "range known");
            var na = GpuPower.Parse("0, NVIDIA Quadro, GPU-11111111-2222-3333-4444-555555555555, [N/A], [N/A], [N/A], [N/A], [N/A]\r\n");
            t.Check(na.Count == 1 && !na[0].CanLimit && double.IsNaN(na[0].DrawW), "N/A values");
            t.Equal(0, GpuPower.Parse("garbage\r\nNo devices were found").Count, "garbage ignored");

            t.Equal(400, GpuPower.PercentOfDefault(cards[0], 50), "50% of the 5090 stops at its lowest");
            t.Equal(450, GpuPower.PercentOfDefault(cards[0], 75), "75% of 600");
            t.Equal(165, GpuPower.PercentOfDefault(cards[1], 75), "75% of 220");
            t.Equal(240, GpuPower.Clamp(cards[1], 999), "clamped to highest");
            t.Equal("-i " + U5090 + " -pl 450", GpuPower.LimitArgs(U5090, 450), "limit arguments");
            t.Throws<ArgumentException>(() => GpuPower.LimitArgs("0 & del x", 300), "malformed id refused");

            var keep = GpuPower.LimitsToKeep(cards);
            t.Check(keep.Count == 1 && keep[U3070] == 150, "only limited cards are kept");

            // Startup task round trip.
            string xml = GpuPower.TaskXml(Smi, new Dictionary<string, int> { { U5090, 400 }, { U3070, 150 } });
            t.Check(xml.Contains("<UserId>S-1-5-18</UserId>") && xml.Contains("<BootTrigger>") && xml.Contains("<LogonTrigger>"), "task runs as SYSTEM at start-up and sign-in");
            var back = GpuPower.ParseTaskXml(xml);
            t.Check(back.Count == 2 && back[U5090] == 400 && back[U3070] == 150, "task XML round trip");
            t.Equal(0, GpuPower.ParseTaskXml("<not xml").Count, "bad XML is empty");

            // Commands, through a fake PC.
            var sys = new MemorySystem();
            string taskXml = null;
            var created = new List<string>();
            sys.RunHandler = (file, args) =>
            {
                if (file == Smi && args.StartsWith("--query-gpu=")) return new ProcessResult { Output = Csv };
                if (file == Smi && args.Contains(" -pl ")) return new ProcessResult { Output = "Power limit for GPU 00000000:01:00.0 was set to 450.00 W from 600.00 W.\r\nAll done.\r\n" };
                if (file.EndsWith("schtasks.exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.StartsWith("/query") && args.Contains("/xml")) return taskXml == null ? new ProcessResult { ExitCode = 1, Error = "ERROR: The system cannot find the file specified." } : new ProcessResult { Output = taskXml };
                    if (args.StartsWith("/query")) return new ProcessResult { ExitCode = taskXml == null ? 1 : 0 };
                    if (args.StartsWith("/create"))
                    {
                        created.Add(args);
                        string path = args.Substring(args.IndexOf("/xml \"", StringComparison.Ordinal) + 6);
                        path = path.Substring(0, path.IndexOf('"'));
                        taskXml = File.ReadAllText(path);
                        return new ProcessResult();
                    }
                    if (args.StartsWith("/delete")) { taskXml = null; return new ProcessResult(); }
                }
                return new ProcessResult { ExitCode = 9, Error = "unexpected" };
            };
            var state = GpuPower.Read(sys, Smi, new[] { "AMD Radeon(TM) Graphics" });
            t.Check(state.Error == null && state.Cards.Count == 2 && state.Startup.Count == 0, "read through the fake PC");
            t.Equal(750.0, Math.Round(state.TotalLimit), "limits add up");
            t.Equal(820.0, Math.Round(state.TotalDefault), "defaults add up");
            var res = GpuPower.SetLimit(sys, Smi, state.Cards[0], 450);
            t.Check(res.Ok, "limit set");
            t.Check(sys.Commands.Any(c => c == Smi + " -i " + U5090 + " -pl 450"), "exact nvidia-smi command");
            t.Check(!GpuPower.SetLimit(sys, Smi, state.Cards[0], 300).Ok, "below the lowest is refused before running anything");
            t.Check(!sys.Commands.Any(c => c.Contains("-pl 300")), "refused limit never ran");
            t.Check(!GpuPower.SetLimit(sys, null, state.Cards[0], 450).Ok, "no nvidia-smi, no change");

            t.Equal(null, GpuPower.SaveStartup(sys, Smi, new Dictionary<string, int> { { U5090, 450 } }), "task saved");
            t.Equal(1, created.Count, "one schtasks /create");
            t.Check(GpuPower.ReadStartup(sys)[U5090] == 450, "task read back");
            t.Equal(null, GpuPower.SaveStartup(sys, Smi, new Dictionary<string, int>()), "task removed");
            t.Equal(0, GpuPower.ReadStartup(sys).Count, "no task after removal");
            int before = sys.Commands.Count(c => c.Contains("/delete"));
            t.Equal(null, GpuPower.SaveStartup(sys, Smi, new Dictionary<string, int>()), "removing a missing task is fine");
            t.Equal(before, sys.Commands.Count(c => c.Contains("/delete")), "no delete when there is no task");

            // Refusals in plain words.
            t.Check(GpuPower.Explain("Failed to set power management limit for GPU 00000000:01:00.0: Insufficient Permissions").Contains("administrator"), "permissions explained");
            sys.RunHandler = (file, args) => file == Smi && args.Contains(" -pl ") ? new ProcessResult { ExitCode = 4, Output = "Failed to set power management limit for GPU 00000000:01:00.0: Insufficient Permissions\r\nTerminating early due to previous errors." } : new ProcessResult { Output = Csv };
            var denied = GpuPower.SetLimit(sys, Smi, state.Cards[0], 450);
            t.Check(!denied.Ok && denied.Message.Contains("administrator"), "refusal reported");

            var demo = GpuPower.Demo();
            t.Check(demo.Cards.Count == 2 && GpuPower.Report(demo).Contains("Together"), "demo report");
            t.Check(new AppSettings().GpuPowerAtStartup == false, "startup off by default");
        }
    }
}
