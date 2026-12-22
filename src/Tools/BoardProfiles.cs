using System.Collections.Generic;
using System.Linq;

namespace TweakBench.Tools
{
    /// <summary>
    /// The motherboards Tweak Bench can draw. To add one, add a profile with its own coordinates, exact firmware names and rules from the
    /// manufacturer's manual. Nothing else changes. Raise <see cref="BoardProfile.Version"/> when a published profile is corrected.
    /// </summary>
    public static class BoardProfiles
    {
        public static readonly List<BoardProfile> All = new List<BoardProfile> { CrosshairX870EHero() };

        /// <summary>The profile for exactly this board, or null.</summary>
        public static BoardProfile Match(BoardSnapshot s, IEnumerable<BoardProfile> profiles = null) { return (profiles ?? All).FirstOrDefault(p => p.Matches(s)); }

        static BoardSlot Memory(string id, double x, string bank, string locator)
        {
            return new BoardSlot { Id = id, Kind = BoardSlotKind.Memory, Rect = new BoardRect(x, 290, 88, 530), FirmwareBank = bank, FirmwareLocator = locator };
        }

        static BoardSlot Drive(string id, BoardRect rect, bool cpu, int generation, params int[] lengths)
        {
            return new BoardSlot { Id = id, Kind = BoardSlotKind.Drive, Rect = rect, FirmwareNames = new[] { id, id + "(SOCKET3)" }, OnCpu = cpu, PcieGeneration = generation, Lanes = 4, LengthsMm = lengths };
        }

        static BoardProfile CrosshairX870EHero()
        {
            var p = new BoardProfile
            {
                Id = "asus-rog-crosshair-x870e-hero", Version = 1, Title = "ROG CROSSHAIR X870E HERO",
                Manufacturers = new[] { "ASUSTeK COMPUTER INC." }, Products = new[] { "ROG CROSSHAIR X870E HERO" }, Revisions = new[] { "Rev 1.xx" },
                // Desktop Ryzen 9000 only. The G models and the mobile HX parts have other lane counts.
                CpuPattern = @"^AMD Ryzen [3579] (PRO )?9\d{3}(X3D2?|X|F)?$", CpuScope = "desktop Ryzen 9000 processors",
                Width = 1500, Height = 1880, MemoryTitleX = 1224, MemoryTitleY = 116, TitleX = 749, TitleY = 1307,
                IgnoredFirmwareNames = new[] { "M.2(WIFI)" },
                Rules = new LaneRules
                {
                    Cards = new[] { "PCIEX16_1", "PCIEX16_2" }, Sockets = new[] { "M.2_2", "M.2_3" }, Independent = new[] { "M.2_1", "M.2_4", "M.2_5" },
                    Rows =
                    {
                        new LaneRule { InUse = new[] { false, false }, Width = new[] { 8, 8 } },
                        new LaneRule { InUse = new[] { false, true }, Width = new[] { 8, 4 } },
                        new LaneRule { InUse = new[] { true, false }, Width = new[] { 8, 0 } },
                        new LaneRule { InUse = new[] { true, true }, Width = new[] { 8, 0 } },
                    }
                },
                References =
                {
                    new KeyValuePair<string, string>("ASUS manual: board drawing (PDF page 18)", "https://dlcdnets.asus.com/pub/ASUS/mb/SocketAM5/ROG_CROSSHAIR_X870E_HERO/E25711_ROG_CROSSHAIR_X870E_HERO_EM_V3_WEB.pdf#page=18"),
                    new KeyValuePair<string, string>("ASUS specifications: which sockets share lanes", "https://rog.asus.com/motherboards/rog-crosshair/rog-crosshair-x870e-hero/spec/"),
                },
                Notes = { "The firmware numbers the memory sockets per channel (DIMM 0 and DIMM 1). Their names A1 to B2 come from the ASUS drawing." }
            };
            p.Shapes.Add(new BoardShape { Label = "I/O", Rect = new BoardRect(48, 110, 206, 739), Radius = 24 });
            p.Shapes.Add(new BoardShape { Rect = new BoardRect(332, 108, 627, 126) });
            p.Shapes.Add(new BoardShape { Rect = new BoardRect(330, 278, 116, 566) });

            p.Slots.Add(new BoardSlot { Id = "CPU", Kind = BoardSlotKind.Cpu, Rect = new BoardRect(503, 337, 446, 446) });
            p.Slots.Add(Memory("A1", 1016, "P0 CHANNEL A", "DIMM 0"));
            p.Slots.Add(Memory("A2", 1126, "P0 CHANNEL A", "DIMM 1"));
            p.Slots.Add(Memory("B1", 1236, "P0 CHANNEL B", "DIMM 0"));
            p.Slots.Add(Memory("B2", 1346, "P0 CHANNEL B", "DIMM 1"));
            p.Slots.Add(Drive("M.2_1", new BoardRect(366, 949, 575, 106), true, 5, 42, 60, 80));
            p.Slots.Add(new BoardSlot { Id = "PCIEX16_1", Kind = BoardSlotKind.Pcie, Rect = new BoardRect(233, 1079, 678, 98), FirmwareNames = new[] { "PCIEX16_1" }, OnCpu = true });
            p.Slots.Add(Drive("M.2_2", new BoardRect(292, 1438, 536, 106), true, 5, 42, 60, 80));
            p.Slots.Add(Drive("M.2_3", new BoardRect(854, 1438, 520, 106), true, 5, 42, 60, 80));
            p.Slots.Add(new BoardSlot { Id = "PCIEX16_2", Kind = BoardSlotKind.Pcie, Rect = new BoardRect(233, 1571, 678, 98), FirmwareNames = new[] { "PCIEX16_2" }, OnCpu = true });
            p.Slots.Add(Drive("M.2_4", new BoardRect(940, 1596, 528, 106), false, 4, 42, 60, 80));
            p.Slots.Add(Drive("M.2_5", new BoardRect(291, 1696, 537, 106), false, 4, 80));
            return p;
        }
    }
}
