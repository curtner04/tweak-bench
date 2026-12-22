using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TweakBench.Tools
{
    /// <summary>Something plugged into a USB port, as Windows' hub reports it. No serial number, no device id.</summary>
    public sealed class UsbDevice
    {
        public string Name = "";
        /// <summary>The speed of the connection. 0 = unknown.</summary>
        public double Mbps;
        /// <summary>The device says it supports a faster USB generation than this connection uses. Null = not reported.</summary>
        public bool? CanGoFaster;
        public bool IsHub;
        /// <summary>Why Windows could not start it, or "".</summary>
        public string Fault = "";
        /// <summary>What is plugged into it, when it is a hub.</summary>
        public List<UsbDevice> Devices = new List<UsbDevice>();
    }

    /// <summary>One port of a USB controller. A blue or C socket is two of these: a USB 2.0 port and its USB 3 companion.</summary>
    public sealed class UsbPort
    {
        /// <summary>The controller's place on the PCI tree ("PCIROOT(0)#PCI(0801)#PCI(0004)"), the same on every PC with this board.</summary>
        public string Controller = "";
        public int Number;
        /// <summary>The other half of the same socket, or 0.</summary>
        public int Companion;
        public bool Usb3;
        /// <summary>Null = the firmware does not say.</summary>
        public bool? TypeC;
        /// <summary>A person can plug something in (built-in devices use ports nobody can reach).</summary>
        public bool Reachable;
        public UsbDevice Device;
    }

    /// <summary>
    /// Asks every USB hub what is on its ports. Read-only, no administrator rights. The hub answers from what it already knows, so nothing is
    /// restarted and no device is written to.
    /// </summary>
    public static class UsbReader
    {
        const string UsbClass = "{36fc9e60-c465-11cf-8056-444553540000}";
        const string DeviceKeys = "{a45c254e-df1c-4efd-8020-67d146a850e0}";
        const int MaxDepth = 7;
        static readonly BoardReader.PropertyKey LocationPaths = new BoardReader.PropertyKey(DeviceKeys, 37), ReportedName = new BoardReader.PropertyKey("{540b947e-8b40-45bc-a8a2-6a0b894cbda2}", 4);
        static Guid hubInterface = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8");

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Child(out uint child, uint node, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Sibling(out uint sibling, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid kind, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_ListW(ref Guid kind, string id, [Out] char[] buffer, uint length, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputLength, byte[] output, int outputLength, out int returned, IntPtr overlapped);

        /// <summary>Every port of every USB controller, with what is on it. A hub that cannot be asked goes to <paramref name="problems"/>.</summary>
        public static List<UsbPort> Read(List<string> problems)
        {
            var ports = new List<UsbPort>();
            foreach (string id in BoardReader.PresentDevices(UsbClass).Where(i => i.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase)))
            {
                uint node;
                if (BoardReader.CM_Locate_DevNodeW(out node, id, 0) != 0) continue; // it went away in between
                string place = BoardReader.Text(node, LocationPaths).Split('\0')[0];
                int end = place.IndexOf("#USBROOT", StringComparison.OrdinalIgnoreCase);
                string controller = end > 0 ? place.Substring(0, end) : place;
                foreach (UsbPort p in ReadHub(node, id, problems, 0)) { p.Controller = controller; ports.Add(p); }
            }
            if (ports.Count == 0 && problems.Count == 0) throw new InvalidOperationException("Windows listed none");
            return ports;
        }

        static string HubPath(string id)
        {
            uint length;
            if (CM_Get_Device_Interface_List_SizeW(out length, ref hubInterface, id, 0) != 0 || length < 2) return null;
            var buffer = new char[length];
            return CM_Get_Device_Interface_ListW(ref hubInterface, id, buffer, length, 0) == 0 ? new string(buffer).Split('\0')[0] : null;
        }

        static IEnumerable<uint> Children(uint node)
        {
            uint child;
            if (CM_Get_Child(out child, node, 0) != 0) yield break;
            do yield return child; while (CM_Get_Sibling(out child, child, 0) == 0);
        }

        static bool Ask(SafeFileHandle hub, int function, byte[] buffer)
        {
            int returned;
            return DeviceIoControl(hub, (uint)(0x220000 | (function << 2)), buffer, buffer.Length, buffer, buffer.Length, out returned, IntPtr.Zero);
        }

        static byte[] Request(int port, int size) { var b = new byte[size]; BitConverter.GetBytes(port).CopyTo(b, 0); return b; }

        static List<UsbPort> ReadHub(uint node, string id, List<string> problems, int depth)
        {
            var list = new List<UsbPort>();
            string path = HubPath(id);
            if (path == null || depth > MaxDepth) return list;
            using (SafeFileHandle hub = CreateFileW(path, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                var info = new byte[80];
                if (hub.IsInvalid || !Ask(hub, 277, info)) { problems.Add("a USB hub's ports (Windows returned code " + Marshal.GetLastWin32Error() + ")"); return list; }
                List<uint> children = Children(node).ToList();
                int count = BitConverter.ToUInt16(info, 4);
                for (int number = 1; number <= count; number++)
                {
                    byte[] connection = Request(number, 600), version = Request(number, 16), connector = Request(number, 1200), lanes = Request(number, 24);
                    BitConverter.GetBytes(16).CopyTo(version, 4);
                    BitConverter.GetBytes(7).CopyTo(version, 8);
                    BitConverter.GetBytes(24).CopyTo(lanes, 4);
                    if (!Ask(hub, 274, connection)) { problems.Add("a USB port (Windows returned code " + Marshal.GetLastWin32Error() + ")"); continue; }
                    UsbPort p = Decode(number, connection, Ask(hub, 279, version) ? version : null, Ask(hub, 278, connector) ? connector : null, BitConverter.ToInt32(connection, 31) == 1 && Ask(hub, 289, lanes) ? lanes : null);
                    list.Add(p);
                    if (p.Device == null) continue;
                    foreach (uint child in children.Where(c => BoardReader.Number(c, BoardReader.DeviceAddress) == number))
                    {
                        if (p.Device.IsHub)
                        {
                            var name = new StringBuilder(512);
                            if (BoardReader.CM_Get_Device_IDW(child, name, name.Capacity, 0) == 0) p.Device.Devices = ReadHub(child, name.ToString(), problems, depth + 1).Where(x => x.Device != null).Select(x => x.Device).ToList();
                        }
                        p.Device.Name = UsbNames.Pick(NamesOf(child, p.Device.IsHub));
                        break;
                    }
                }
            }
            return list;
        }

        /// <summary>The names Windows and the device give, best first: its own, then those of its parts (a drive's model is on its disk).</summary>
        static IEnumerable<string> NamesOf(uint node, bool hub)
        {
            yield return BoardReader.Text(node, BoardReader.FriendlyName);
            yield return BoardReader.Text(node, ReportedName);
            if (!hub) foreach (uint part in Children(node)) yield return BoardReader.Text(part, BoardReader.FriendlyName);
            yield return BoardReader.Text(node, BoardReader.Description);
        }

        /// <summary>
        /// Turns the hub's answers for one port into words and numbers. <paramref name="version"/>, <paramref name="connector"/> and
        /// <paramref name="lanes"/> are null when the hub did not answer.
        /// </summary>
        public static UsbPort Decode(int number, byte[] connection, byte[] version, byte[] connector, byte[] lanes)
        {
            var p = new UsbPort { Number = number };
            int flags = version == null ? 0 : BitConverter.ToInt32(version, 12);
            p.Usb3 = version != null && (BitConverter.ToInt32(version, 8) & 4) != 0;
            if (connector != null)
            {
                int properties = BitConverter.ToInt32(connector, 8);
                p.Reachable = (properties & 1) != 0;
                p.TypeC = (properties & 8) != 0;
                p.Companion = BitConverter.ToUInt16(connector, 14);
            }
            int status = BitConverter.ToInt32(connection, 31);
            if (status == 0) return p;
            var d = p.Device = new UsbDevice { IsHub = connection[24] == 1 };
            if (status != 1)
            {
                d.Fault = status == 4 ? "It drew too much power." : status == 5 ? "The port has too little power for it." : status == 6 ? "The controller has no bandwidth left for it." : status == 9 || status == 10 ? "Windows is still starting it." : "Windows could not start it.";
                return p;
            }
            if (p.Usb3)
            {
                d.Mbps = 5000;
                bool plus = (flags & 4) != 0;
                if (plus) d.Mbps = Math.Max(10000, lanes == null ? 0 : LaneMbps(lanes));
                d.CanGoFaster = !plus && (flags & 8) != 0;
            }
            else
            {
                d.Mbps = connection[23] == 0 ? 1.5 : connection[23] == 1 ? 12 : connection[23] == 2 ? 480 : 0;
                d.CanGoFaster = version == null ? (bool?)null : (flags & 2) != 0;
            }
            return p;
        }

        /// <summary>Speed per lane (a number, and a power of 1000 for its unit) times the number of lanes.</summary>
        static double LaneMbps(byte[] b)
        {
            uint speed = BitConverter.ToUInt32(b, 8);
            return (speed >> 16) * Math.Pow(1000, (speed >> 4) & 3) / 1e6 * (BitConverter.ToUInt32(b, 12) + 1);
        }
    }
}
