using System;
using System.Collections.Generic;

namespace TweakBench.Tools
{
    /// <summary>A made-up reading for the demo mode, the screenshots and the tests: the supported board with two graphics cards and one internal drive.</summary>
    public static class BoardSamples
    {
        static PciAddress At(int bus, int device, int function) { return new PciAddress(0, bus, device, function); }

        /// <summary>One row of the slot table. No address = the firmware gives none, as for an empty M.2 socket.</summary>
        public static FirmwareSlot Slot(string name, SlotUsage usage, PciAddress? address = null) { return new FirmwareSlot { Name = name, Usage = usage, Address = address }; }

        public static FirmwareDimm Dimm(string channel, int number, int gib)
        {
            return new FirmwareDimm { Bank = "P0 CHANNEL " + channel, Locator = "DIMM " + number, SizeBytes = gib * 1073741824L, Type = gib > 0 ? "DDR5" : "" };
        }

        /// <summary>A graphics card under the root port 00:01.<paramref name="port"/>.</summary>
        public static BoardDevice Card(string name, int bus, int port, int? width = 8, int maxWidth = 16)
        {
            return new BoardDevice { Kind = BoardDeviceKind.Graphics, Name = name, Bus = "PCIe", DriverWidth = width, Path = { new PciStep(At(bus, 0, 0), width, maxWidth), new PciStep(At(0, 1, port), width, 16) } };
        }

        public static BoardDevice Nvme(string name, long bytes, int bus, int port)
        {
            return new BoardDevice { Kind = BoardDeviceKind.Drive, Name = name, Bus = "NVMe", SizeBytes = bytes, Path = { new PciStep(At(bus, 0, 0), 4, 4), new PciStep(At(0, 1, port), 4, 4) } };
        }

        public static UsbDevice Device(string name, double mbps, bool? faster = false, params UsbDevice[] onHub)
        {
            return new UsbDevice { Name = name, Mbps = mbps, CanGoFaster = faster, IsHub = onHub.Length > 0, Devices = new List<UsbDevice>(onHub) };
        }

        /// <summary>Puts a device on a rear port (null takes it off). A device at 5 Gbps or more goes on the USB 3 half.</summary>
        public static void Plug(List<UsbPort> ports, string rearId, UsbDevice device)
        {
            RearPort at = BoardProfiles.All[0].RearPorts.Find(p => p.Id == rearId);
            UsbPort two = ports.Find(p => p.Controller == at.Controller && p.Number == at.Number), three = ports.Find(p => p.Controller == at.Controller && p.Number == two.Companion);
            two.Device = device != null && device.Mbps < 5000 ? device : null;
            three.Device = device != null && device.Mbps >= 5000 ? device : null;
        }

        /// <summary>The supported board's USB ports with made-up devices: one that could go faster, one hub that holds a drive back, and two free ports.</summary>
        public static List<UsbPort> Usb()
        {
            var ports = new List<UsbPort>();
            foreach (RearPort p in BoardProfiles.All[0].RearPorts)
            {
                ports.Add(new UsbPort { Controller = p.Controller, Number = p.Number, Companion = p.Number + 100, TypeC = p.TypeC, Reachable = true });
                ports.Add(new UsbPort { Controller = p.Controller, Number = p.Number + 100, Companion = p.Number, Usb3 = true, TypeC = p.TypeC, Reachable = true });
            }
            Plug(ports, "EC1", Device("Studio Dock", 10000));
            Plug(ports, "4", Device("HD Webcam", 480));
            Plug(ports, "EC2", Device("Desk Display", 480, true));
            Plug(ports, "20", Device("Keyboard Receiver", 12));
            Plug(ports, "21", Device("Wireless Mouse", 12));
            Plug(ports, "C3", Device("Podcast Microphone", 480));
            Plug(ports, "C23", Device("Portable SSD", 10000));
            Plug(ports, "9", Device("", 480, false, Device("RGB Mousepad", 12), Device("Flash Drive", 480, true)));
            ports.Add(new UsbPort { Controller = "Front", Number = 6, TypeC = true, Reachable = true, Device = Device("Phone", 480) });
            ports.Add(new UsbPort { Controller = "Front", Number = 11, TypeC = false, Device = Device("Bluetooth Adapter", 480) });
            return ports;
        }

        public static BoardSnapshot Hero()
        {
            var s = new BoardSnapshot
            {
                Manufacturer = "ASUSTeK COMPUTER INC.", Product = "ROG CROSSHAIR X870E HERO", Revision = "Rev 1.xx", Cpu = "AMD Ryzen 9 9950X3D 16-Core Processor",
                Slots =
                {
                    Slot("PCIEX16_1", SlotUsage.InUse, At(0, 1, 1)), Slot("PCIEX16_2", SlotUsage.InUse, At(0, 1, 3)), Slot("M.2_1(SOCKET3)", SlotUsage.InUse, At(2, 0, 0)),
                    Slot("M.2_2(SOCKET3)", SlotUsage.Available), Slot("M.2_3(SOCKET3)", SlotUsage.Available), Slot("M.2_4(SOCKET3)", SlotUsage.Available), Slot("M.2_5(SOCKET3)", SlotUsage.Available),
                    Slot("M.2(WIFI)", SlotUsage.InUse, At(10, 0, 0)),
                },
                Dimms = { Dimm("A", 0, 0), Dimm("A", 1, 64), Dimm("B", 0, 0), Dimm("B", 1, 64) },
                Devices =
                {
                    Card("NVIDIA GeForce RTX 5090", 1, 1), Card("NVIDIA GeForce RTX 3070", 3, 3), Nvme("Samsung SSD 9100 PRO 4TB", 4000787030016, 2, 2),
                    new BoardDevice { Kind = BoardDeviceKind.Drive, Name = "Micron CT4000X8SSD9", Bus = "USB", SizeBytes = 4000787030016 },
                },
            };
            s.UsbPorts = Usb();
            s.Sources.Add(new KeyValuePair<string, string>("All of it", "Sample data, not this PC"));
            return s;
        }
    }
}
