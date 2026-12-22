using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>Motherboard map: firmware parsing, matching devices to slots, the lane rules and every "do not guess" case. Made-up readings only.</summary>
    public static class BoardTests
    {
        public static void Run(T t)
        {
            Approved(t);
            Acceptance(t);
            Identity(t);
            Unsure(t);
            OtherBoards(t);
            Firmware(t);
            Names(t);
        }

        static BoardView With(Action<BoardSnapshot> change) { BoardSnapshot s = BoardSamples.Hero(); change(s); return BoardMap.Resolve(s); }
        static FirmwareSlot Row(BoardSnapshot s, string name) { return s.Slots.First(x => x.Name.StartsWith(name, StringComparison.Ordinal)); }
        static string[] Sockets { get { return new[] { "M.2_2", "M.2_3", "M.2_4", "M.2_5" }; } }

        /// <summary>The wording of the approved design.</summary>
        static void Approved(T t)
        {
            BoardView v = BoardMap.Resolve(BoardSamples.Hero());
            Action<string, string, string> tip = (id, heading, detail) =>
            {
                t.Equal(heading, v.Find(id).Heading, id + " heading");
                t.Equal(detail, v.Find(id).Detail, id + " text");
            };
            tip("M.2_2", "M.2_2 \u00b7 Empty \u00b7 Shared lanes", "Adding a drive here would disable your RTX 3070.");
            tip("M.2_3", "M.2_3 \u00b7 Empty \u00b7 Shared lanes", "Your RTX 3070 would drop from 8 lanes to 4.");
            tip("M.2_4", "M.2_4 \u00b7 Available", "Both GPUs would stay at 8 lanes each.");
            tip("A2", "A2 \u00b7 Installed", "64 GB DDR5");
            tip("A1", "A1 \u00b7 Empty", "No memory module installed.");
            tip("PCIEX16_1", "RTX 5090 \u00b7 Installed", "Using 8 PCIe lanes with both cards installed.");
            t.Equal("9100 PRO  4 TB", v.Find("M.2_1").Label, "installed drive label");
            t.Equal("128 GB  DDR5", BoardMap.MemoryTotal(v), "memory total");
            t.Equal(2, v.Slots.Count(x => x.Slot.Kind == BoardSlotKind.Memory && x.State == BoardSlotState.Installed), "two memory sticks");
            t.Equal(2, v.Slots.Count(x => x.Slot.Kind == BoardSlotKind.Memory && x.State == BoardSlotState.Empty), "two empty memory sockets");
            t.Equal(1, v.Slots.Count(x => x.Slot.Kind == BoardSlotKind.Drive && x.State == BoardSlotState.Installed), "one internal drive");
            t.Check(v.Elsewhere.Count == 1 && v.Elsewhere[0].Bus == "USB", "the USB drive is not in a socket");
            t.Check(v.RulesProblem == null, "lane rules apply");
        }

        /// <summary>The five drive cases of acceptance-cases.json, and that trying one never changes the readings.</summary>
        static void Acceptance(T t)
        {
            BoardView v = BoardMap.Resolve(BoardSamples.Hero());
            string before = BoardMap.Report(v, "x");
            Action<string, BoardSlotState, bool, int, int> check = (id, state, allowed, upper, lower) =>
            {
                BoardPreview p = BoardMap.Preview(v, id);
                t.Equal(state, v.Find(id).State, id + " state");
                t.Equal(allowed, p.Allowed, id + " can be tried");
                if (!allowed) return;
                t.Check(p.Cards.Count == 2 && p.Cards[0].After == upper && p.Cards[1].After == lower, id + " widths " + upper + "/" + lower);
                t.Check(p.Cards.All(c => c.Now == 8 && c.Before == 8), id + " keeps the current widths");
            };
            check("M.2_1", BoardSlotState.Installed, false, 8, 8);
            check("M.2_2", BoardSlotState.Shared, true, 8, 0);
            check("M.2_3", BoardSlotState.Shared, true, 8, 4);
            check("M.2_4", BoardSlotState.Free, true, 8, 8);
            check("M.2_5", BoardSlotState.Free, true, 8, 8);
            t.Equal(before, BoardMap.Report(v, "x"), "previews leave the readings alone");
            t.Check(!BoardMap.Preview(v, "A1").Allowed && !BoardMap.Preview(v, "PCIEX16_2").Allowed && !BoardMap.Preview(v, "nope").Allowed, "only drive sockets can be tried");
            Dictionary<string, int> both = v.Profile.Rules.Evaluate(new HashSet<string> { "M.2_1", "M.2_2", "M.2_3" });
            t.Check(both["PCIEX16_1"] == 8 && both["PCIEX16_2"] == 0, "both shared sockets together: 8/0");
        }

        /// <summary>Names and warnings follow the detected devices, never the profile.</summary>
        static void Identity(T t)
        {
            BoardView v = With(s =>
            {
                s.Devices.RemoveAll(d => d.Kind == BoardDeviceKind.Graphics);
                s.Devices.Add(BoardSamples.Card("AMD Radeon RX 9070 XT", 1, 1));
                s.Devices.Add(BoardSamples.Card("Intel(R) Arc(TM) B580 Graphics", 3, 3));
            });
            t.Equal("RX 9070 XT", v.Find("PCIEX16_1").Label, "swapped upper card");
            t.Equal("Adding a drive here would disable your Arc B580.", v.Find("M.2_2").Detail, "warning names the detected card");

            v = With(s => { var g = s.Graphics.ToList(); string n = g[0].Name; g[0].Name = g[1].Name; g[1].Name = n; });
            t.Equal("Adding a drive here would disable your RTX 5090.", v.Find("M.2_2").Detail, "cards swapped between slots");

            v = With(s => { foreach (BoardDevice g in s.Graphics) g.Name = "NVIDIA GeForce RTX 3070"; });
            t.Equal("Adding a drive here would disable the card in PCIEX16_2.", v.Find("M.2_2").Detail, "two equal cards: the connector is named");

            v = With(s => s.Devices.First(d => d.Bus == "NVMe").Name = "WD_BLACK SN850X 4000GB");
            t.Check(v.Find("M.2_1").Label.StartsWith("WD_BLACK SN850X", StringComparison.Ordinal), "another drive's name");
        }

        static void AllUnknown(T t, BoardView v, string what)
        {
            foreach (string id in Sockets)
            {
                t.Equal(BoardSlotState.Unknown, v.Find(id).State, what + ": " + id + " is unknown");
                t.Check(!BoardMap.Preview(v, id).Allowed && v.Find(id).Detail.Length > 0, what + ": " + id + " cannot be tried and says why");
            }
        }

        static void Unsure(T t)
        {
            BoardView v = With(s => { foreach (BoardDevice g in s.Graphics) { g.DriverWidth = null; g.Path[0].Width = null; } });
            t.Equal("\u00d7?", v.Find("PCIEX16_2").WidthText, "an unread width is not guessed");
            t.Equal("Its current lane width could not be read.", v.Find("PCIEX16_2").Detail, "an unread width says so");
            t.Equal("Your RTX 3070 would be limited to 4 lanes.", v.Find("M.2_3").Detail, "no made-up starting width");
            t.Check(BoardMap.Preview(v, "M.2_3").Cards.All(c => !c.Now.HasValue), "no made-up width in the preview");

            v = With(s => s.Graphics.First().DriverWidth = 4);
            t.Check(!v.Find("PCIEX16_1").Width.HasValue, "two sources that disagree give no width");
            v = With(s => { foreach (BoardDevice g in s.Graphics) { g.DriverWidth = null; } });
            t.Equal<int?>(8, v.Find("PCIEX16_1").Width, "Windows alone is enough");

            AllUnknown(t, With(s => s.Cpu = "AMD Ryzen 7 8700G w/ Radeon 780M Graphics"), "unsupported processor");
            AllUnknown(t, With(s => s.Cpu = ""), "no processor name");
            AllUnknown(t, With(s => { s.Devices.RemoveAll(d => d.Name.Contains("3070")); Row(s, "PCIEX16_2").Usage = SlotUsage.Available; Row(s, "PCIEX16_2").Address = null; }), "one graphics card");
            AllUnknown(t, With(s => { foreach (BoardDevice g in s.Graphics) { g.DriverWidth = 16; g.Path[0].Width = 16; } }), "widths the manual does not give");
            AllUnknown(t, With(s => s.DrivesRead = false), "drives not listed");
            AllUnknown(t, With(s => s.Devices.Add(BoardSamples.Nvme("Mystery NVMe 1TB", 1000204886016, 9, 7))), "a drive without a socket");

            v = With(s => s.Slots.Remove(Row(s, "M.2_4")));
            t.Equal(BoardSlotState.Unknown, v.Find("M.2_4").State, "missing firmware row");
            t.Equal(BoardSlotState.Free, v.Find("M.2_5").State, "a missing row leaves the others alone");
            v = With(s => s.Slots.Remove(Row(s, "M.2_2")));
            t.Equal(BoardSlotState.Unknown, v.Find("M.2_3").State, "a missing shared socket makes the effect unknown");
            v = With(s => s.Slots.Add(BoardSamples.Slot("M.2_5(SOCKET3)", SlotUsage.InUse)));
            t.Equal(BoardSlotState.Unknown, v.Find("M.2_5").State, "listed twice");
            v = With(s => Row(s, "M.2_1").Usage = SlotUsage.Available);
            t.Check(v.Find("M.2_1").State == BoardSlotState.Unknown && v.Find("M.2_1").Detail.Contains("9100 PRO"), "firmware says empty, Windows finds a drive");
            v = With(s => Row(s, "M.2_4").Usage = SlotUsage.Unavailable);
            t.Equal(BoardSlotState.Disabled, v.Find("M.2_4").State, "firmware says unavailable");
            v = With(s => { s.Devices.RemoveAll(d => d.Name.Contains("3070")); Row(s, "M.2_2").Usage = SlotUsage.InUse; });
            t.Equal(BoardSlotState.Disabled, v.Find("PCIEX16_2").State, "a card turned off by a drive");
            v = With(s => s.Dimms.Clear());
            t.Check(v.Find("A1").State == BoardSlotState.Unknown && BoardMap.MemoryTotal(v) == "", "no memory table, no total");
            v = With(s => s.Dimms[0].SizeBytes = -1);
            t.Equal(BoardSlotState.Unknown, v.Find("A1").State, "memory size not known");
            BoardView none = BoardMap.Resolve(new BoardSnapshot());
            t.Check(none.Profile == null && BoardMap.Report(none, "x").Length > 0, "an empty reading does not fail");
        }

        static void OtherBoards(T t)
        {
            foreach (var change in new Action<BoardSnapshot>[] { s => s.Product = "ROG CROSSHAIR X870E HERO BTF", s => s.Product = "ROG CROSSHAIR X670E HERO", s => s.Manufacturer = "Other Maker", s => s.Revision = "Rev 2.xx" })
            {
                BoardView v = With(change);
                t.Check(v.Profile == null && v.Slots.Count == 0, "only an exact match gets the drawing");
                t.Check(BoardMap.Unmatched(v.Snapshot).Any(r => r.Key.StartsWith("M.2_4", StringComparison.Ordinal) && r.Value.Contains("effect of using it unknown")), "an unmatched board never calls a socket free");
            }
            t.Equal(1, BoardProfiles.All.Count, "no made-up board ships");

            // A second, made-up layout with its own coordinates and rules.
            var p = new BoardProfile { Id = "test", Title = "TEST", Manufacturers = new[] { "Example" }, Products = new[] { "Two Slot" }, Revisions = new[] { "1" }, CpuPattern = "^Example 100$", CpuScope = "the test processor", Width = 800, Height = 600 };
            p.Slots.Add(new BoardSlot { Id = "GPU", Kind = BoardSlotKind.Pcie, Rect = new BoardRect(20, 400, 500, 60), FirmwareNames = new[] { "SLOT 1" } });
            p.Slots.Add(new BoardSlot { Id = "NVME", Kind = BoardSlotKind.Drive, Rect = new BoardRect(20, 500, 300, 60), FirmwareNames = new[] { "SLOT 2" } });
            p.Rules = new LaneRules { Cards = new[] { "GPU" }, Sockets = new[] { "NVME" }, Independent = new string[0], Rows = { new LaneRule { InUse = new[] { false }, Width = new[] { 16 } }, new LaneRule { InUse = new[] { true }, Width = new[] { 8 } } } };
            var other = new BoardSnapshot { Manufacturer = "EXAMPLE ", Product = "two  slot", Revision = "1", Cpu = "Example 100" };
            other.Slots.Add(BoardSamples.Slot("SLOT 1", SlotUsage.InUse, new PciAddress(0, 0, 1, 1)));
            other.Slots.Add(BoardSamples.Slot("SLOT 2", SlotUsage.Available));
            other.Devices.Add(BoardSamples.Card("NVIDIA GeForce RTX 4080", 1, 1, 16));
            BoardView w = BoardMap.Resolve(other, new[] { p });
            t.Equal("Your RTX 4080 would drop from 16 lanes to 8.", w.Find("NVME").Detail, "second layout: its own rule");
            t.Equal("Using 16 PCIe lanes.", w.Find("GPU").Detail, "second layout: one card");

            foreach (BoardProfile q in BoardProfiles.All.Concat(new[] { p }))
            {
                t.Equal(q.Slots.Count, q.Slots.Select(x => x.Id).Distinct().Count(), q.Id + ": unique slot names");
                t.Check(q.Slots.All(x => x.Rect.X >= 0 && x.Rect.Y >= 0 && x.Rect.X + x.Rect.Width <= q.Width && x.Rect.Y + x.Rect.Height <= q.Height), q.Id + ": slots inside the board");
                t.Check(!q.Slots.Any(a => q.Slots.Any(b => a != b && a.Rect.X < b.Rect.X + b.Rect.Width && b.Rect.X < a.Rect.X + a.Rect.Width && a.Rect.Y < b.Rect.Y + b.Rect.Height && b.Rect.Y < a.Rect.Y + a.Rect.Height)), q.Id + ": slots do not overlap");
                t.Check(q.Rules.Rows.Count == 1 << q.Rules.Sockets.Length && q.Rules.Rows.All(r => r.InUse.Length == q.Rules.Sockets.Length && r.Width.Length == q.Rules.Cards.Length), q.Id + ": complete lane table");
            }
        }

        static byte[] Structure(int type, byte[] body, params string[] strings)
        {
            var b = new List<byte> { (byte)type, (byte)(body.Length + 4), 0, 0 };
            b.AddRange(body);
            foreach (string s in strings) { b.AddRange(Encoding.ASCII.GetBytes(s)); b.Add(0); }
            b.Add(0);
            if (strings.Length == 0) b.Add(0);
            return b.ToArray();
        }

        static void Firmware(T t)
        {
            var slot = new byte[13]; // offsets 4 to 16
            slot[0] = 1; slot[3] = 4; slot[11] = 0; slot[12] = 0x0B;
            var free = (byte[])slot.Clone();
            free[3] = 3; free[9] = free[10] = 0xFF; free[11] = 0xFF; free[12] = 0xFF;
            var dimm = new byte[0x24]; // offsets 4 to 0x27
            dimm[0x0C - 4] = 0xFF; dimm[0x0D - 4] = 0x7F; dimm[0x10 - 4] = 1; dimm[0x11 - 4] = 2; dimm[0x12 - 4] = 0x22;
            BitConverter.GetBytes(65536).CopyTo(dimm, 0x1C - 4);
            byte[] table = Structure(2, new byte[] { 1, 2, 3, 4 }, "Maker", "Board", "Rev 1", "SECRET-SERIAL")
                .Concat(Structure(9, slot, "SLOT A")).Concat(Structure(9, free, "SLOT B")).Concat(Structure(17, dimm, "DIMM 1", "P0 CHANNEL A")).Concat(Structure(127, new byte[0])).ToArray();
            var s = new BoardSnapshot();
            BoardFirmware.Parse(table, s);
            t.Check(s.Manufacturer == "Maker" && s.Product == "Board" && s.Revision == "Rev 1", "board row");
            t.Check(s.Slots.Count == 2 && s.Slots[0].Usage == SlotUsage.InUse && s.Slots[0].Address.Value.ToString() == "0000:00:01.3", "slot row and its address");
            t.Check(s.Slots[1].Usage == SlotUsage.Available && !s.Slots[1].Address.HasValue, "empty slot without an address");
            t.Check(s.Dimms.Count == 1 && s.Dimms[0].SizeBytes == 68719476736L && s.Dimms[0].Type == "DDR5" && s.Dimms[0].Bank == "P0 CHANNEL A", "memory row with the extended size");
            t.Check(!BoardMap.Report(BoardMap.Resolve(s), "x").Contains("SECRET"), "no serial number in the report");
            for (int cut = 0; cut < table.Length; cut++) BoardFirmware.Parse(table.Take(cut).ToArray(), new BoardSnapshot());
            t.Check(true, "a table cut short does not fail");

            BoardSnapshot h = BoardSamples.Hero();
            foreach (BoardDevice g in h.Graphics) g.DriverWidth = null;
            BoardReader.ApplyDriverWidths("00000000:01:00.0, 8\r\n00000000:03:00.0, [N/A]\r\ngarbage\r\n", h);
            t.Check(h.Graphics.First().DriverWidth == 8 && h.Graphics.Last().DriverWidth == null, "nvidia-smi widths by address");
        }

        static void Names(T t)
        {
            string family, model;
            BoardNames.SplitCpu("AMD Ryzen 9 9950X3D 16-Core Processor", out family, out model);
            t.Check(family == "Ryzen 9" && model == "9950X3D", "processor name in two lines");
            t.Equal("RTX 5090", BoardNames.ShortGpu("NVIDIA GeForce RTX 5090"), "short card name");
            t.Equal("Samsung 9100 PRO \u00b7 4 TB", BoardNames.FullDrive(BoardSamples.Hero().Drives.First()), "full drive name");
            t.Equal("64 GB", BoardNames.Gib(68719476736L), "memory size");
        }
    }
}
