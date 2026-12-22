using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>
    /// Reads what the motherboard map needs: the firmware tables, the graphics cards and drives Windows sees, and their link widths.
    /// Read-only, needs no administrator rights, and never keeps a serial number or a device id. Each part fails on its own.
    /// </summary>
    public static class BoardReader
    {
        const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}", DiskClass = "{4d36e967-e325-11ce-bfc1-08002be10318}";

        public static BoardSnapshot Read(ISystem sys)
        {
            var s = new BoardSnapshot();
            Part(s, "the firmware's slot and memory tables", () => ReadFirmware(s));
            if (s.Manufacturer.Length == 0 || s.Product.Length == 0) Part(s, "the motherboard's name", () => ReadBoardName(s));
            Part(s, "the processor's name", () => s.Cpu = MachineText(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString"));
            s.GraphicsRead = Part(s, "the graphics cards", () => ReadGraphics(s));
            s.DrivesRead = Part(s, "the drives", () => ReadDrives(s));
            if (s.Graphics.Any(g => g.Name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)) Part(s, "the lane width from the NVIDIA driver", () => ReadDriverWidths(sys, s));

            s.UsbRead = Part(s, "the USB ports", () => s.UsbPorts = UsbReader.Read(s.Problems));

            Source(s, "Motherboard, slots and memory", "Firmware tables (SMBIOS types 2, 9 and 17)");
            Source(s, "Processor", "Windows registry");
            Source(s, "Graphics cards and drives", "Windows device list");
            Source(s, "Which device is in which slot", "The slot's PCI address in the firmware, compared with the device's own path");
            Source(s, "Lane width", s.Graphics.Any(g => g.DriverWidth.HasValue) ? "Windows and the NVIDIA driver" : "Windows");
            Source(s, "USB devices and their speed", "The USB hubs in Windows");
            return s;
        }

        static void Source(BoardSnapshot s, string what, string from) { s.Sources.Add(new KeyValuePair<string, string>(what, from)); }

        static bool Part(BoardSnapshot s, string what, Action read)
        {
            try { read(); return true; }
            catch (Exception ex) { s.Problems.Add(what + " (" + ex.Message.Trim().TrimEnd('.') + ")"); return false; }
        }

        static string MachineText(string key, string value)
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(key))
                return (Convert.ToString(k?.GetValue(value), CultureInfo.InvariantCulture) ?? "").Trim();
        }

        // ------------------------------------------------------------------ firmware

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint GetSystemFirmwareTable(uint provider, uint table, byte[] buffer, uint size);

        static void ReadFirmware(BoardSnapshot s)
        {
            const uint Rsmb = 0x52534D42;
            uint size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
            if (size <= 8) throw new InvalidOperationException("Windows returned no table");
            var raw = new byte[size];
            if (GetSystemFirmwareTable(Rsmb, 0, raw, size) != size) throw new InvalidOperationException("Windows returned an incomplete table");
            BoardFirmware.Parse(raw.Skip(8).ToArray(), s);
        }

        static void ReadBoardName(BoardSnapshot s)
        {
            const string Key = @"HARDWARE\DESCRIPTION\System\BIOS";
            if (s.Manufacturer.Length == 0) s.Manufacturer = MachineText(Key, "BaseBoardManufacturer");
            if (s.Product.Length == 0) s.Product = MachineText(Key, "BaseBoardProduct");
            if (s.Revision.Length == 0) s.Revision = MachineText(Key, "BaseBoardVersion");
        }

        // ------------------------------------------------------------------ the Windows device list

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropertyKey { public Guid Format; public uint Id; public PropertyKey(string format, uint id) { Format = new Guid(format); Id = id; } }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        internal static extern int CM_Get_Device_IDW(uint node, StringBuilder buffer, int length, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, byte[] buffer, ref uint size, uint flags);

        const string PciKeys = "{3AB22E31-8264-4b4e-9AF5-A8D2D8E33E62}", DeviceKeys = "{a45c254e-df1c-4efd-8020-67d146a850e0}";
        internal static readonly PropertyKey BaseClass = new PropertyKey(PciKeys, 3), SubClass = new PropertyKey(PciKeys, 4), LinkWidth = new PropertyKey(PciKeys, 10), MaxLinkWidth = new PropertyKey(PciKeys, 12),
            Description = new PropertyKey(DeviceKeys, 2), FriendlyName = new PropertyKey(DeviceKeys, 14), BusNumber = new PropertyKey(DeviceKeys, 23), DeviceAddress = new PropertyKey(DeviceKeys, 30);

        static byte[] Property(uint node, PropertyKey key)
        {
            uint type, size = 0;
            CM_Get_DevNode_PropertyW(node, ref key, out type, null, ref size, 0);
            if (size == 0) return null;
            var buffer = new byte[size];
            return CM_Get_DevNode_PropertyW(node, ref key, out type, buffer, ref size, 0) == 0 ? buffer : null;
        }

        internal static int? Number(uint node, PropertyKey key)
        {
            byte[] b = Property(node, key);
            return b == null ? (int?)null : b.Length >= 4 ? BitConverter.ToInt32(b, 0) : b.Length > 0 ? b[0] : (int?)null;
        }

        internal static string Text(uint node, PropertyKey key)
        {
            byte[] b = Property(node, key);
            return b == null ? "" : Encoding.Unicode.GetString(b).TrimEnd('\0').Trim();
        }

        internal static List<string> PresentDevices(string deviceClass)
        {
            const uint Class = 0x200, Present = 0x100;
            uint length;
            int code = CM_Get_Device_ID_List_SizeW(out length, deviceClass, Class | Present);
            if (code != 0) throw new InvalidOperationException("Windows returned code " + code);
            var buffer = new char[Math.Max(1, length)];
            code = CM_Get_Device_ID_ListW(deviceClass, buffer, (uint)buffer.Length, Class | Present);
            if (code != 0) throw new InvalidOperationException("Windows returned code " + code);
            return new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        sealed class Node { public uint Handle; public string Id; }

        /// <summary>The device, then its parents up to the root.</summary>
        static List<Node> Chain(string id)
        {
            var list = new List<Node>();
            uint node;
            if (CM_Locate_DevNodeW(out node, id, 0) != 0) return list;
            for (int i = 0; i < 40; i++)
            {
                var name = new StringBuilder(512);
                if (CM_Get_Device_IDW(node, name, name.Capacity, 0) != 0) break;
                list.Add(new Node { Handle = node, Id = name.ToString() });
                uint parent;
                if (CM_Get_Parent(out parent, node, 0) != 0) break;
                node = parent;
            }
            return list;
        }

        static bool On(Node n, string bus) { return n.Id.StartsWith(bus + "\\", StringComparison.OrdinalIgnoreCase); }

        static List<PciStep> Steps(IEnumerable<Node> chain)
        {
            var list = new List<PciStep>();
            foreach (Node n in chain.Where(n => On(n, "PCI")))
            {
                int? bus = Number(n.Handle, BusNumber), at = Number(n.Handle, DeviceAddress);
                // A gap would make the path misleading, so it ends where an address is missing.
                if (!bus.HasValue || !at.HasValue) break;
                // Windows keeps the PCI segment above the bus number.
                list.Add(new PciStep(new PciAddress(bus.Value >> 8, bus.Value & 0xFF, (at.Value >> 16) & 0xFFFF, at.Value & 0xFFFF), Positive(Number(n.Handle, LinkWidth)), Positive(Number(n.Handle, MaxLinkWidth))));
            }
            return list;
        }

        static int? Positive(int? n) { return n > 0 ? n : null; }

        static void ReadGraphics(BoardSnapshot s)
        {
            foreach (string id in PresentDevices(DisplayClass))
            {
                List<Node> chain = Chain(id);
                // Virtual and remote displays are not on the PCI bus.
                if (chain.Count == 0 || !On(chain[0], "PCI")) continue;
                string name = Text(chain[0].Handle, FriendlyName);
                if (name.Length == 0) name = Text(chain[0].Handle, Description);
                s.Devices.Add(new BoardDevice { Kind = BoardDeviceKind.Graphics, Name = name.Length > 0 ? name : "Graphics card", Bus = "PCIe", Path = Steps(chain) });
            }
        }

        static void ReadDrives(BoardSnapshot s)
        {
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Part(s, "the drives' sizes", () => ReadDriveSizes(sizes));
            foreach (string id in PresentDevices(DiskClass))
            {
                List<Node> chain = Chain(id);
                if (chain.Count == 0) continue;
                string name = Text(chain[0].Handle, FriendlyName);
                if (name.Length == 0) name = Text(chain[0].Handle, Description);
                var d = new BoardDevice { Kind = BoardDeviceKind.Drive, Name = name.Length > 0 ? name : "Drive" };
                Node controller = chain.FirstOrDefault(n => On(n, "PCI"));
                if (chain.Any(n => On(n, "USB") || On(n, "USBSTOR"))) d.Bus = "USB";
                else if (controller == null) continue; // a virtual disk or a storage pool
                else
                {
                    int? kind = Number(controller.Handle, BaseClass) == 1 ? Number(controller.Handle, SubClass) : null;
                    d.Bus = kind == 8 ? "NVMe" : kind == 6 || kind == 1 ? "SATA" : kind == 4 ? "RAID" : "PCIe";
                    // A SATA or USB drive is on a cable. Its controller's path would point at a slot it is not in.
                    if (d.Bus != "SATA") d.Path = Steps(chain.SkipWhile(n => n != controller));
                }
                long size;
                if (sizes.TryGetValue(id, out size)) d.SizeBytes = size;
                s.Devices.Add(d);
            }
        }

        static void ReadDriveSizes(Dictionary<string, long> sizes)
        {
            var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(10), ReturnImmediately = true };
            using (var q = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"), new ObjectQuery("SELECT PNPDeviceID, Size FROM Win32_DiskDrive"), options))
            using (ManagementObjectCollection rows = q.Get())
                foreach (ManagementBaseObject m in rows)
                    using (m)
                    {
                        string id = Convert.ToString(m["PNPDeviceID"], CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(id) && m["Size"] != null) sizes[id] = Convert.ToInt64(m["Size"], CultureInfo.InvariantCulture);
                    }
        }

        // ------------------------------------------------------------------ the NVIDIA driver

        static void ReadDriverWidths(ISystem sys, BoardSnapshot s)
        {
            string smi = GpuPower.FindSmi();
            if (smi == null) return;
            ProcessResult r = sys.Run(smi, "--query-gpu=pci.bus_id,pcie.link.width.current --format=csv,noheader,nounits", 15000);
            if (r.TimedOut) throw new TimeoutException("nvidia-smi did not answer within 15 seconds");
            if (!r.Ok) throw new InvalidOperationException("nvidia-smi failed with code " + r.ExitCode);
            ApplyDriverWidths(r.Output, s);
        }

        /// <summary>Adds the widths from nvidia-smi's "00000000:01:00.0, 8" lines to the cards at those addresses.</summary>
        public static void ApplyDriverWidths(string output, BoardSnapshot s)
        {
            foreach (string line in (output ?? "").Split('\n'))
            {
                string[] f = line.Split(',');
                PciAddress? at = PciAddress.Parse(f[0]);
                int width;
                if (f.Length < 2 || !at.HasValue || !int.TryParse(f[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out width) || width <= 0) continue;
                BoardDevice card = s.Graphics.FirstOrDefault(g => g.Path.Count > 0 && g.Path[0].Address.Equals(at.Value));
                if (card != null) card.DriverWidth = width;
            }
        }
    }
}
