using System;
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
                Id = "asus-rog-crosshair-x870e-hero", Version = 2, Title = "ROG CROSSHAIR X870E HERO",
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
                    new KeyValuePair<string, string>("ASUS manual: rear ports (PDF page 34)", "https://dlcdnets.asus.com/pub/ASUS/mb/SocketAM5/ROG_CROSSHAIR_X870E_HERO/E25711_ROG_CROSSHAIR_X870E_HERO_EM_V3_WEB.pdf#page=34"),
                    new KeyValuePair<string, string>("ASUS specifications: which sockets share lanes", "https://rog.asus.com/motherboards/rog-crosshair/rog-crosshair-x870e-hero/spec/"),
                },
                Notes = { "The firmware numbers the memory sockets per channel (DIMM 0 and DIMM 1). Their names A1 to B2 come from the ASUS drawing." }
            };
            AddRear(p);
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

        /// <summary>
        /// The back of the board, turned so that its first column is next to the board. The manual gives the layout and top speeds. Which controller
        /// port is behind which socket comes from the firmware's connector names and each controller's port order.
        /// </summary>
        static void AddRear(BoardProfile p)
        {
            const string Cpu = "PCIROOT(0)#PCI(0801)#PCI(0004)", Usb4 = "PCIROOT(0)#PCI(0202)#PCI(0000)#PCI(0200)#PCI(0000)",
                ChipsetA = "PCIROOT(0)#PCI(0201)#PCI(0000)#PCI(0C00)#PCI(0000)", ChipsetB = "PCIROOT(0)#PCI(0201)#PCI(0000)#PCI(0800)#PCI(0000)#PCI(0C00)#PCI(0000)";
            const double Left = 28, Between = 10, Column = 128.5, Low = 112, Tall = 200;
            p.RearWidth = 600;
            p.RearHeight = 1504;
            p.RearNote = "Windows does not say where a port is. The layout and top speeds come from the ASUS manual, and the match to Windows comes from the firmware's port names and order. If a port shows the wrong device, use \"Identify a port\".";
            Func<double, double, double, double, BoardRect> at = (column, span, y, height) => new BoardRect(Left + column * (Column + Between), y, span * Column + (span - 1) * Between, height);
            Action<string, double, double, double, double> label = (text, column, span, y, height) => p.RearShapes.Add(new BoardShape { Label = text, Rect = at(column, span, y, height), Radius = 12 });
            Action<string, int, double, bool, double, string, int> usb = (id, column, y, c, max, controller, number) => p.RearPorts.Add(new RearPort { Id = id, Rect = at(column, 1, y, Tall), TypeC = c, Usb4 = max > 20000, MaxMbps = max, Controller = controller, Number = number });
            label("Clear CMOS", 0, 2, 28, 82);
            label("BIOS", 2, 2, 28, 82);
            label("HDMI", 0, 2, 148, Low);
            usb("EC1", 0, 292, true, 40000, Usb4, 3);
            usb("4", 1, 292, false, 10000, Cpu, 2);
            usb("EC2", 0, 525, true, 40000, Usb4, 4);
            usb("20", 1, 525, false, 10000, ChipsetB, 7);
            usb("21", 2, 525, false, 10000, ChipsetB, 8);
            usb("22", 3, 525, false, 10000, ChipsetB, 9);
            usb("C3", 0, 757, true, 10000, Cpu, 1);
            usb("10", 1, 757, false, 10000, ChipsetA, 9);
            label("LAN 5G", 2, 2, 757, Tall);
            usb("C23", 0, 989, true, 10000, ChipsetB, 10);
            usb("9", 1, 989, false, 10000, ChipsetA, 8);
            label("LAN 2.5G", 2, 2, 989, Tall);
            label("Wi-Fi antenna", 0, 4, 1222, Low);
            label("Audio", 0, 4, 1366, Low);
        }
    }
}
