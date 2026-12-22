using System;
using System.Collections.Generic;
using System.Linq;

namespace TweakBench.Tools
{
    /// <summary>A USB socket on the back of a known board: where it is, how fast it can go, and which controller port Windows should list it as.</summary>
    public sealed class RearPort
    {
        public string Id = "";
        public BoardRect Rect;
        public bool TypeC, Usb4;
        /// <summary>The top speed in the board's manual.</summary>
        public double MaxMbps;
        public string Controller = "";
        /// <summary>The USB 2.0 port number on that controller.</summary>
        public int Number;

        public string Key { get { return RearPorts.Key(Controller, Number); } }
        public string Kind { get { return (Usb4 ? "USB4" : "USB") + (TypeC ? " C port" : " A port"); } }
        public string SpeedText { get { return (TypeC ? "C" : "A") + " \u00b7 " + (MaxMbps / 1000).ToString("0") + "G"; } }
    }

    /// <summary>One socket a person sees: a USB 2.0 port together with its USB 3 companion.</summary>
    public sealed class UsbSocket
    {
        public string Controller = "";
        public int Number;
        public bool? TypeC;
        public bool Reachable;
        public UsbDevice Device;
        public string Key { get { return RearPorts.Key(Controller, Number); } }
    }

    public enum RearPortState { InUse, Free, Slower, Fault, Unknown }

    public sealed class RearPortView : MapSpot
    {
        public RearPort Port;
        public RearPortState State = RearPortState.Unknown;
        public UsbDevice Device;
        /// <summary>The port as Windows numbers it, after any correction the person made.</summary>
        public string Key = "";
        public string Label = "";
        public string Id { get { return Port.Id; } }
        public string StateWord { get { return State == RearPortState.InUse ? "In use" : State == RearPortState.Fault ? "Not working" : State.ToString(); } }
    }

    /// <summary>
    /// Puts what Windows reports for each USB port on the picture of the back of the PC, and compares the device's speed with the port's.
    /// Windows does not say where a port is, so the places come from the board's profile and the person can correct them (Identify a port).
    /// </summary>
    public static class RearPorts
    {
        const string Dot = " \u00b7 ";

        public static string Key(string controller, int number) { return controller + "#" + number; }

        /// <summary>Joins the two halves of each socket.</summary>
        public static List<UsbSocket> Sockets(IEnumerable<UsbPort> ports)
        {
            var all = ports.ToList();
            var list = new List<UsbSocket>();
            foreach (UsbPort p in all)
            {
                UsbPort other = p.Companion == 0 ? null : all.FirstOrDefault(x => x.Controller == p.Controller && x.Number == p.Companion && x.Usb3 != p.Usb3);
                if (p.Usb3 && other != null) continue; // listed with its USB 2.0 half
                list.Add(new UsbSocket { Controller = p.Controller, Number = p.Number, TypeC = p.TypeC, Reachable = p.Reachable, Device = Join(p.Device, other == null ? null : other.Device) });
            }
            return list;
        }

        /// <summary>A USB 3 hub is on both halves at once. Then the USB 3 half says how fast it runs.</summary>
        static UsbDevice Join(UsbDevice two, UsbDevice three)
        {
            if (two == null || three == null) return two ?? three;
            if (three.Fault.Length > 0) return two;
            return new UsbDevice { Name = three.Name.Length > 0 ? three.Name : two.Name, Mbps = three.Mbps, CanGoFaster = three.CanGoFaster, IsHub = two.IsHub || three.IsHub, Fault = two.Fault, Devices = three.Devices.Concat(two.Devices).ToList() };
        }

        // ------------------------------------------------------------------ places

        static string Setting(BoardProfile p, string id) { return p.Id + "/" + id; }

        /// <summary>Rear port id to controller port, with the person's corrections. Corrections that contradict each other are all ignored.</summary>
        public static Dictionary<string, string> Places(BoardProfile profile, IDictionary<string, string> saved)
        {
            var places = profile.RearPorts.ToDictionary(p => p.Id, p => p.Key);
            if (saved == null) return places;
            var changed = new Dictionary<string, string>(places);
            string key;
            foreach (RearPort p in profile.RearPorts) if (saved.TryGetValue(Setting(profile, p.Id), out key) && !string.IsNullOrEmpty(key)) changed[p.Id] = key;
            return changed.Values.Distinct().Count() == changed.Count ? changed : places;
        }

        public static bool HasCorrections(BoardProfile profile, IDictionary<string, string> saved) { return Places(profile, saved).Any(x => profile.RearPorts.First(p => p.Id == x.Key).Key != x.Value); }

        /// <summary>Says that the controller port <paramref name="key"/> is really at <paramref name="id"/>. The two places swap, so nothing is listed twice. False = it already was.</summary>
        public static bool Correct(BoardProfile profile, IDictionary<string, string> saved, string key, string id)
        {
            Dictionary<string, string> places = Places(profile, saved);
            if (places[id] == key) return false;
            string before = places.Where(x => x.Value == key).Select(x => x.Key).FirstOrDefault();
            if (before != null) places[before] = places[id];
            places[id] = key;
            Forget(profile, saved);
            foreach (RearPort p in profile.RearPorts) if (places[p.Id] != p.Key) saved[Setting(profile, p.Id)] = places[p.Id];
            return true;
        }

        public static void Forget(BoardProfile profile, IDictionary<string, string> saved) { foreach (RearPort p in profile.RearPorts) saved.Remove(Setting(profile, p.Id)); }

        // ------------------------------------------------------------------ the view

        /// <summary>Fills <see cref="BoardView.Rear"/> and <see cref="BoardView.OtherUsb"/> from the reading.</summary>
        public static void Resolve(BoardView v, IDictionary<string, string> saved = null)
        {
            v.Rear.Clear();
            List<UsbSocket> sockets = Sockets(v.Snapshot.UsbPorts);
            var used = new HashSet<string>();
            if (v.Profile != null)
            {
                Dictionary<string, string> places = Places(v.Profile, saved);
                foreach (RearPort p in v.Profile.RearPorts)
                {
                    var x = new RearPortView { Port = p, Key = places[p.Id] };
                    used.Add(x.Key);
                    Describe(x, sockets.FirstOrDefault(s => s.Key == x.Key), v.Snapshot.UsbRead);
                    v.Rear.Add(x);
                }
            }
            v.OtherUsb = sockets.Where(s => s.Reachable && s.Device != null && !used.Contains(s.Key)).ToList();
        }

        static void Describe(RearPortView x, UsbSocket s, bool read)
        {
            string max = UsbNames.Speed(x.Port.MaxMbps);
            if (s == null || s.TypeC.HasValue && s.TypeC != x.Port.TypeC)
            {
                x.Label = "Unknown";
                x.Heading = x.Port.Kind + Dot + "Unknown";
                x.Detail = !read ? "The USB ports could not be read." : s == null ? "Windows does not list this port." : "Windows describes this port differently from the board's manual.";
                return;
            }
            if (s.Device == null)
            {
                x.State = RearPortState.Free;
                x.Label = "Free";
                x.Heading = x.Port.Kind + Dot + "Free";
                x.Detail = "Up to " + max + "." + (x.Port.TypeC ? " Something that uses only video or charging here would not show." : "");
                return;
            }
            UsbDevice d = x.Device = s.Device;
            x.Label = UsbNames.Short(d);
            x.Heading = x.Port.Kind + Dot + UsbNames.Full(d);
            if (d.Fault.Length > 0) { x.State = RearPortState.Fault; x.Detail = d.Fault + " Try another port or cable."; return; }
            bool slower = d.CanGoFaster == true && d.Mbps > 0 && d.Mbps < x.Port.MaxMbps;
            x.State = slower ? RearPortState.Slower : RearPortState.InUse;
            x.Detail = Compare(d, x.Port.MaxMbps, slower) + Behind(d);
        }

        static string Compare(UsbDevice d, double max, bool slower)
        {
            string speed = UsbNames.Speed(d.Mbps), noun = UsbNames.Noun(d);
            if (slower) return "Runs at " + speed + " here. The " + noun + " and this port can both go faster.";
            if (d.Mbps >= max) return "Runs at " + speed + ", this port's top speed.";
            if (d.Mbps <= 0 || d.CanGoFaster == null) return "Runs at " + speed + " in a " + UsbNames.Speed(max) + " port. Whether it could go faster is unknown.";
            return "A " + speed + " " + noun + " in a " + UsbNames.Speed(max) + " port. " + (d.Mbps <= 12 ? "That is all it needs." : "That is as fast as it goes.");
        }

        /// <summary>What is on a hub, and what the hub holds back. Hubs inside hubs are left out: their two halves look slower than they are.</summary>
        static string Behind(UsbDevice hub)
        {
            var all = Flat(hub.Devices).ToList();
            if (all.Count == 0) return "";
            string s = "";
            var working = all.Where(d => d.Fault.Length == 0 && !d.IsHub).Select(UsbNames.Full).Distinct().ToList();
            if (working.Count > 1 || working.Count == 1 && working[0] != UsbNames.Full(hub)) s += " On its hub: " + UsbNames.List(working) + ".";
            var held = all.Where(d => !d.IsHub && d.CanGoFaster == true).Select(UsbNames.Full).Distinct().ToList();
            if (held.Count > 0) s += " " + UsbNames.List(held) + " could go faster" + (hub.CanGoFaster == false && hub.Mbps <= 480 ? " plugged straight into the PC. The hub is USB 2.0." : " than " + UsbNames.Speed(480) + ".");
            int broken = all.Count(d => d.Fault.Length > 0);
            if (broken > 0) s += broken == 1 ? " One more device on it is not working." : " " + broken + " more devices on it are not working.";
            return s;
        }

        static IEnumerable<UsbDevice> Flat(IEnumerable<UsbDevice> devices) { foreach (UsbDevice d in devices) { yield return d; foreach (UsbDevice x in Flat(d.Devices)) yield return x; } }

        /// <summary>One line for a socket that is not on the picture (or for a board without one).</summary>
        public static string Line(UsbSocket s)
        {
            string kind = s.TypeC == true ? "USB C port" : s.TypeC == false ? "USB A port or header" : "USB port";
            return s.Device == null ? kind : kind + ", " + (s.Device.Fault.Length > 0 ? "not working" : "runs at " + UsbNames.Speed(s.Device.Mbps));
        }

        // ------------------------------------------------------------------ Identify a port

        /// <summary>The sockets that had nothing on them before and have something now.</summary>
        public static List<UsbSocket> Arrived(IEnumerable<UsbPort> before, IEnumerable<UsbPort> now)
        {
            var had = new HashSet<string>(Sockets(before).Where(s => s.Device != null).Select(s => s.Key));
            return Sockets(now).Where(s => s.Device != null && !had.Contains(s.Key)).ToList();
        }
    }
}
