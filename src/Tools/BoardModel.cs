using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    // ------------------------------------------------------------------ what was read from the PC

    /// <summary>A PCI address (segment:bus:device.function). It says where a device is wired, not which physical slot it is in.</summary>
    public struct PciAddress : IEquatable<PciAddress>
    {
        public readonly int Segment, Bus, Device, Function;
        public PciAddress(int segment, int bus, int device, int function) { Segment = segment; Bus = bus; Device = device; Function = function; }

        public bool Equals(PciAddress o) { return Segment == o.Segment && Bus == o.Bus && Device == o.Device && Function == o.Function; }
        public override bool Equals(object o) { return o is PciAddress && Equals((PciAddress)o); }
        public override int GetHashCode() { return (Segment << 16) ^ (Bus << 8) ^ (Device << 3) ^ Function; }
        public override string ToString() { return Segment.ToString("x4") + ":" + Bus.ToString("x2") + ":" + Device.ToString("x2") + "." + Function.ToString("x"); }

        /// <summary>Parses nvidia-smi's "00000000:01:00.0".</summary>
        public static PciAddress? Parse(string text)
        {
            var m = Regex.Match((text ?? "").Trim(), @"^(?:([0-9a-fA-F]{4,8}):)?([0-9a-fA-F]{2}):([0-9a-fA-F]{2})\.([0-7])$");
            if (!m.Success) return null;
            Func<string, int> hex = s => s.Length == 0 ? 0 : int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new PciAddress(hex(m.Groups[1].Value), hex(m.Groups[2].Value), hex(m.Groups[3].Value), hex(m.Groups[4].Value));
        }
    }

    /// <summary>What the firmware's slot table (SMBIOS type 9) says about a slot.</summary>
    public enum SlotUsage { Unknown = 2, Available = 3, InUse = 4, Unavailable = 5 }

    /// <summary>One row of the firmware's slot table.</summary>
    public sealed class FirmwareSlot
    {
        public string Name = "";
        public SlotUsage Usage = SlotUsage.Unknown;
        /// <summary>The slot's own address: the device in it or the port it hangs from. Null when the firmware gives none.</summary>
        public PciAddress? Address;
    }

    /// <summary>One row of the firmware's memory table (SMBIOS type 17), empty positions included.</summary>
    public sealed class FirmwareDimm
    {
        public string Bank = "", Locator = "", Type = "";
        /// <summary>0 = empty, -1 = the firmware does not know.</summary>
        public long SizeBytes = -1;
    }

    /// <summary>One step on the way from a device up to the processor.</summary>
    public sealed class PciStep
    {
        public PciAddress Address;
        /// <summary>The link width measured at this step, or null when Windows does not report it.</summary>
        public int? Width, MaxWidth;
        public PciStep() { }
        public PciStep(PciAddress address, int? width = null, int? maxWidth = null) { Address = address; Width = width; MaxWidth = maxWidth; }
    }

    public enum BoardDeviceKind { Graphics, Drive }

    /// <summary>A graphics card or a drive. Serial numbers and device ids are never kept.</summary>
    public sealed class BoardDevice
    {
        public BoardDeviceKind Kind;
        public string Name = "";
        /// <summary>"PCIe", "NVMe", "SATA", "RAID", "USB" or "" when unknown.</summary>
        public string Bus = "";
        /// <summary>Drives: capacity in bytes, or 0.</summary>
        public long SizeBytes;
        /// <summary>The device's own address first, then each bridge up to the root. Empty when it could not be traced.</summary>
        public List<PciStep> Path = new List<PciStep>();
        /// <summary>The width the graphics driver reports itself (nvidia-smi), or null.</summary>
        public int? DriverWidth;

        /// <summary>A drive on the PCI bus itself, so it sits in a socket or on an adapter card inside the PC.</summary>
        public bool IsPcieDrive { get { return Kind == BoardDeviceKind.Drive && (Bus == "NVMe" || Bus == "RAID" || Bus == "PCIe"); } }
    }

    /// <summary>Everything the motherboard map knows about the PC, as read. Nothing here is a guess, and nothing is ever written back.</summary>
    public sealed class BoardSnapshot
    {
        public string Manufacturer = "", Product = "", Revision = "", Cpu = "";
        public List<FirmwareSlot> Slots = new List<FirmwareSlot>();
        public List<FirmwareDimm> Dimms = new List<FirmwareDimm>();
        public List<BoardDevice> Devices = new List<BoardDevice>();
        /// <summary>False when the drives (or graphics cards) could not be listed, so a missing device proves nothing.</summary>
        public bool DrivesRead = true, GraphicsRead = true, UsbRead = true;
        /// <summary>Every port of every USB controller, with what is on it.</summary>
        public List<UsbPort> UsbPorts = new List<UsbPort>();
        /// <summary>Where each fact came from, for the details section ("Lane width" = "Windows and nvidia-smi").</summary>
        public List<KeyValuePair<string, string>> Sources = new List<KeyValuePair<string, string>>();
        /// <summary>What could not be read, in plain words.</summary>
        public List<string> Problems = new List<string>();
        public DateTime Read = DateTime.Now;

        public IEnumerable<BoardDevice> Graphics { get { return Devices.Where(d => d.Kind == BoardDeviceKind.Graphics); } }
        public IEnumerable<BoardDevice> Drives { get { return Devices.Where(d => d.Kind == BoardDeviceKind.Drive); } }
    }

    // ------------------------------------------------------------------ the firmware tables

    /// <summary>Reads the board, slot and memory rows out of a raw SMBIOS table. Serial numbers and asset tags in it are skipped.</summary>
    public static class BoardFirmware
    {
        /// <summary>
        /// Parses the structures of a raw SMBIOS table (without the 8-byte RawSMBIOSData header) into <paramref name="s"/>. Win32_SystemSlot is not used
        /// because it reads the address bytes one position off (bus 0x0900 for 00:01.1), and the address is what ties a device to its slot.
        /// </summary>
        public static void Parse(byte[] table, BoardSnapshot s)
        {
            if (table == null) return;
            int at = 0;
            bool board = false;
            while (at + 4 <= table.Length)
            {
                int type = table[at], length = table[at + 1];
                if (length < 4 || at + length > table.Length) break;
                int start = at;
                var strings = new List<string>();
                int p = at + length;
                while (p < table.Length && table[p] != 0)
                {
                    int end = p;
                    while (end < table.Length && table[end] != 0) end++;
                    strings.Add(Encoding.ASCII.GetString(table, p, end - p).Trim());
                    p = end + 1;
                }
                // A structure without strings ends in two zeros, one with strings in one more zero after the last string.
                at = strings.Count == 0 ? p + 2 : p + 1;

                Func<int, int> b = o => o < length ? table[start + o] : -1;
                Func<int, int> w = o => o + 1 < length ? table[start + o] | table[start + o + 1] << 8 : -1;
                Func<int, string> str = o => { int i = b(o); return i > 0 && i <= strings.Count ? strings[i - 1] : ""; };
                if (type == 127) break;
                if (type == 2 && !board)
                {
                    board = true;
                    s.Manufacturer = str(4); s.Product = str(5); s.Revision = str(6);
                }
                else if (type == 9)
                {
                    int usage = b(7), segment = w(0x0D), bus = b(0x0F), devfn = b(0x10);
                    s.Slots.Add(new FirmwareSlot
                    {
                        Name = str(4),
                        Usage = usage == 3 ? SlotUsage.Available : usage == 4 ? SlotUsage.InUse : usage == 5 ? SlotUsage.Unavailable : SlotUsage.Unknown,
                        // FF means "no device here" (seen as 00:FF for an empty socket) or "not applicable".
                        Address = segment < 0 || segment == 0xFFFF || bus < 0 || devfn < 0 || devfn == 0xFF ? (PciAddress?)null : new PciAddress(segment, bus, devfn >> 3, devfn & 7),
                    });
                }
                else if (type == 17)
                {
                    int size = w(0x0C);
                    long bytes = -1;
                    if (size == 0) bytes = 0;
                    else if (size == 0x7FFF && length >= 0x20) bytes = (long)(BitConverter.ToUInt32(table, start + 0x1C) & 0x7FFFFFFF) << 20;
                    else if (size > 0 && size != 0xFFFF) bytes = (size & 0x8000) != 0 ? (long)(size & 0x7FFF) << 10 : (long)size << 20;
                    s.Dimms.Add(new FirmwareDimm { Locator = str(0x10), Bank = str(0x11), SizeBytes = bytes, Type = MemoryType(b(0x12)) });
                }
            }
        }

        static string MemoryType(int code)
        {
            switch (code)
            {
                case 0x18: return "DDR3";
                case 0x1A: return "DDR4";
                case 0x1D: return "LPDDR3";
                case 0x1E: return "LPDDR4";
                case 0x22: return "DDR5";
                case 0x23: return "LPDDR5";
                default: return "";
            }
        }
    }

    // ------------------------------------------------------------------ board profiles

    public enum BoardSlotKind { Cpu, Memory, Pcie, Drive }

    /// <summary>A rectangle in the profile's drawing coordinates.</summary>
    public struct BoardRect
    {
        public readonly double X, Y, Width, Height;
        public BoardRect(double x, double y, double width, double height) { X = x; Y = y; Width = width; Height = height; }
    }

    /// <summary>A part of the drawing that is not a slot: heatsinks and the I/O block.</summary>
    public sealed class BoardShape
    {
        public string Label = "";
        public BoardRect Rect;
        public double Radius = 18;
    }

    /// <summary>One slot of a board: its place in the drawing, its names in the firmware, and what fits.</summary>
    public sealed class BoardSlot
    {
        public string Id = "";
        public BoardSlotKind Kind;
        public BoardRect Rect;
        /// <summary>Exact names in the firmware's slot table (PCIe and drive sockets).</summary>
        public string[] FirmwareNames = new string[0];
        /// <summary>Exact bank and locator in the firmware's memory table (memory sockets).</summary>
        public string FirmwareBank = "", FirmwareLocator = "";
        /// <summary>Drive sockets.</summary>
        public int PcieGeneration, Lanes;
        public int[] LengthsMm = new int[0];
        /// <summary>True when the socket is wired to the processor, false for the chipset.</summary>
        public bool OnCpu;
    }

    /// <summary>One row of a <see cref="LaneRules"/> table. Arrays follow the order of its Sockets and Cards. Width 0 = the slot is turned off.</summary>
    public sealed class LaneRule
    {
        public bool[] InUse;
        public int[] Width;
    }

    /// <summary>
    /// The lane allocation the manufacturer documents for one situation: every slot in <see cref="Cards"/> holds a graphics card. Anything else
    /// (one card, another processor) has no rule here, and the map then says Unknown.
    /// </summary>
    public sealed class LaneRules
    {
        public string[] Cards = new string[0];
        public string[] Sockets = new string[0];
        public List<LaneRule> Rows = new List<LaneRule>();
        /// <summary>Drive sockets documented to take nothing from the cards.</summary>
        public string[] Independent = new string[0];

        /// <summary>Slot id = width with these sockets in use, or null when the table has no such row.</summary>
        public Dictionary<string, int> Evaluate(ICollection<string> socketsInUse)
        {
            var row = Rows.FirstOrDefault(r => !Sockets.Where((id, i) => socketsInUse.Contains(id) != r.InUse[i]).Any());
            return row == null ? null : Cards.Select((id, i) => new KeyValuePair<string, int>(id, row.Width[i])).ToDictionary(p => p.Key, p => p.Value);
        }
    }

    /// <summary>One exact motherboard: drawing, slot names, connectors, lane rules and where they came from. The renderer knows no board by name.</summary>
    public sealed class BoardProfile
    {
        public string Id = "", Title = "";
        public int Version = 1;
        /// <summary>Exact names after <see cref="Normalize"/>. No partial or similar matches: "… HERO BTF" is another board.</summary>
        public string[] Manufacturers = new string[0], Products = new string[0], Revisions = new string[0];
        /// <summary>Whole-name pattern of the processors the lane rules were checked for, and how to say it.</summary>
        public string CpuPattern = "", CpuScope = "";
        public double Width, Height;
        public List<BoardShape> Shapes = new List<BoardShape>();
        public List<BoardSlot> Slots = new List<BoardSlot>();
        /// <summary>Centre of the memory total and of the board's name in the drawing.</summary>
        public double MemoryTitleX, MemoryTitleY, TitleX, TitleY;
        public LaneRules Rules;
        /// <summary>The back of the PC, in its own units and seen from behind. Empty = not drawn.</summary>
        public double RearWidth, RearHeight;
        public List<BoardShape> RearShapes = new List<BoardShape>();
        public List<RearPort> RearPorts = new List<RearPort>();
        /// <summary>How sure the places of the rear ports are.</summary>
        public string RearNote = "";
        /// <summary>Firmware slots that are not on the map on purpose (the Wi-Fi socket).</summary>
        public string[] IgnoredFirmwareNames = new string[0];
        /// <summary>Title = address.</summary>
        public List<KeyValuePair<string, string>> References = new List<KeyValuePair<string, string>>();
        /// <summary>What was inferred when the profile was made, in plain words.</summary>
        public List<string> Notes = new List<string>();

        public BoardSlot Find(string id) { return Slots.FirstOrDefault(s => s.Id == id); }

        /// <summary>Trims, joins runs of white space and ignores case. Nothing else is forgiven.</summary>
        public static string Normalize(string text) { return Regex.Replace((text ?? "").Trim(), @"\s+", " ").ToUpperInvariant(); }

        static bool Any(string[] names, string value) { string v = Normalize(value); return names.Any(n => Normalize(n) == v); }

        public bool Matches(BoardSnapshot s) { return Any(Manufacturers, s.Manufacturer) && Any(Products, s.Product) && Any(Revisions, s.Revision); }

        public bool SupportsCpu(string cpu) { return Regex.IsMatch(BoardNames.CleanCpu(cpu), CpuPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }
    }
}
