using System;
using System.Collections.Generic;
using System.Linq;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>Rear USB ports: the hub's raw answers, device against port speed, names, corrections and every "do not guess" case. Made-up readings only.</summary>
    public static class RearPortTests
    {
        public static void Run(T t)
        {
            Layout(t);
            Decoding(t);
            Speeds(t);
            Unsure(t);
            Names(t);
            Corrections(t);
            Other(t);
        }

        static BoardProfile Hero { get { return BoardProfiles.All[0]; } }
        static BoardView With(Action<BoardSnapshot> change = null) { BoardSnapshot s = BoardSamples.Hero(); if (change != null) change(s); return BoardMap.Resolve(s); }
        static RearPortView Port(BoardView v, string id) { return v.Rear.Single(x => x.Id == id); }
        static RearPortView Put(string id, UsbDevice d) { return Port(With(s => BoardSamples.Plug(s.UsbPorts, id, d)), id); }

        static void Layout(T t)
        {
            t.Check(Hero.RearPorts.Count == 10, "ten USB ports on the back");
            t.Check(Hero.RearPorts.Select(p => p.Id).Distinct().Count() == 10 && Hero.RearPorts.Select(p => p.Key).Distinct().Count() == 10, "no port listed twice");
            var boxes = Hero.RearPorts.Select(p => p.Rect).Concat(Hero.RearShapes.Select(s => s.Rect)).ToList();
            t.Check(boxes.All(r => r.X >= 0 && r.Y >= 0 && r.X + r.Width <= Hero.RearWidth && r.Y + r.Height <= Hero.RearHeight), "everything is inside the panel");
            t.Check(!boxes.Where((a, i) => boxes.Skip(i + 1).Any(b => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height)).Any(), "nothing overlaps");
            t.Check(Hero.RearPorts.Count(p => p.TypeC) == 4 && Hero.RearPorts.Count(p => p.Usb4) == 2, "four C ports, two of them USB4");
        }

        static byte[] Bytes(int size, params int[] pairs)
        {
            var b = new byte[size];
            for (int i = 0; i < pairs.Length; i += 2) BitConverter.GetBytes(pairs[i + 1]).CopyTo(b, pairs[i]);
            return b;
        }

        static byte[] Connection(int speed, int status, bool hub = false) { byte[] b = Bytes(600, 31, status); b[23] = (byte)speed; b[24] = (byte)(hub ? 1 : 0); return b; }
        static byte[] Version(int protocols, int flags) { return Bytes(16, 8, protocols, 12, flags); }

        static void Decoding(T t)
        {
            UsbPort p = UsbReader.Decode(3, Connection(0, 0), Version(3, 0), Bytes(1200, 8, 9, 14, 7), null);
            t.Check(p.Number == 3 && !p.Usb3 && p.TypeC == true && p.Reachable && p.Companion == 7 && p.Device == null, "an empty C port");
            p = UsbReader.Decode(1, Connection(1, 1), Version(3, 0), Bytes(1200, 8, 1), null);
            t.Check(p.TypeC == false && p.Device.Mbps == 12 && p.Device.CanGoFaster == false, "a full speed device");
            t.Check(UsbReader.Decode(1, Connection(0, 1), null, null, null).Device.Mbps == 1.5, "a low speed device");
            p = UsbReader.Decode(1, Connection(2, 1), Version(3, 2), null, null);
            t.Check(p.Device.Mbps == 480 && p.Device.CanGoFaster == true && p.TypeC == null && !p.Reachable, "USB 3 device on a USB 2.0 connection");
            t.Check(UsbReader.Decode(1, Connection(2, 1), null, null, null).Device.CanGoFaster == null, "no answer about faster speeds stays unknown");
            t.Check(UsbReader.Decode(1, Connection(9, 1), Version(3, 0), null, null).Device.Mbps == 0, "an unknown speed code stays unknown");
            p = UsbReader.Decode(1, Connection(3, 1, true), Version(4, 3), null, null);
            t.Check(p.Usb3 && p.Device.Mbps == 5000 && p.Device.IsHub && p.Device.CanGoFaster == false, "a 5 Gbps hub");
            t.Check(UsbReader.Decode(1, Connection(3, 1), Version(4, 11), null, null).Device.CanGoFaster == true, "a 10 Gbps device running at 5");
            int ten = (10 << 16) | (3 << 4);
            t.Check(UsbReader.Decode(1, Connection(2, 1), Version(4, 15), null, Bytes(24, 8, ten)).Device.Mbps == 10000, "10 Gbps");
            t.Check(UsbReader.Decode(1, Connection(2, 1), Version(4, 15), null, Bytes(24, 8, ten, 12, 1)).Device.Mbps == 20000, "two lanes of 10 Gbps");
            t.Check(UsbReader.Decode(1, Connection(2, 1), Version(4, 15), null, null).Device.Mbps == 10000, "10 Gbps without the lane details");
            t.Check(UsbReader.Decode(1, Connection(0, 2), Version(3, 0), null, null).Device.Fault.Length > 0, "a device that did not start");
        }

        static void Speeds(T t)
        {
            RearPortView x = Port(With(), "EC2");
            t.Check(x.State == RearPortState.Slower, "display slower than it could be");
            t.Equal("USB4 C port \u00b7 Desk Display", x.Heading, "approved heading");
            t.Equal("Runs at 480 Mbps here. The display and this port can both go faster.", x.Detail, "approved text for a slower device");
            x = Port(With(), "20");
            t.Check(x.State == RearPortState.InUse, "a slow device in a fast port is normal");
            t.Equal("USB A port \u00b7 Keyboard Receiver", x.Heading, "approved heading, A port");
            t.Equal("A 12 Mbps receiver in a 10 Gbps port. That is all it needs.", x.Detail, "approved text for a slow device");
            t.Equal("Runs at 10 Gbps, this port's top speed.", Port(With(), "C23").Detail, "at the top speed");
            t.Equal("A 480 Mbps webcam in a 10 Gbps port. That is as fast as it goes.", Port(With(), "4").Detail, "USB 2.0 webcam");
            t.Check(Port(With(), "22").State == RearPortState.Free && Port(With(), "22").Detail == "Up to 10 Gbps.", "free A port");
            t.Check(Put("C3", null).Detail.Contains("video or charging"), "a free C port admits what it cannot see");
            t.Check(Put("22", BoardSamples.Device("Disk", 10000, true)).State == RearPortState.InUse, "not slower when the port is the limit");
            t.Check(Put("22", BoardSamples.Device("Disk", 5000, true)).State == RearPortState.Slower, "5 of 10 Gbps is slower");
            x = Put("22", BoardSamples.Device("Thing", 480, null));
            t.Check(x.State == RearPortState.InUse && x.Detail.Contains("unknown"), "unknown ability is not called slower");
            x = Port(With(), "9");
            t.Equal("RGB Mousepad", x.Heading.Split('\u00b7')[1].Trim(), "a hub is named after what is on it");
            t.Check(x.State == RearPortState.InUse && x.Detail.Contains("Flash Drive could go faster plugged straight into the PC. The hub is USB 2.0."), "a hub that holds a drive back: " + x.Detail);
            x = Put("22", new UsbDevice { Name = "Stick", Fault = "Windows could not start it." });
            t.Check(x.State == RearPortState.Fault && x.StateWord == "Not working" && x.Detail.StartsWith("Windows could not start it."), "a failed device");

            // A USB 3 hub sits on both halves. Its USB 2.0 half must not make it look slow.
            BoardView v = With(s =>
            {
                RearPort at = Hero.RearPorts.Single(p => p.Id == "22");
                UsbPort two = s.UsbPorts.Single(p => p.Controller == at.Controller && p.Number == at.Number);
                two.Device = BoardSamples.Device("", 480, true, BoardSamples.Device("Mouse", 12));
                s.UsbPorts.Single(p => p.Controller == at.Controller && p.Number == two.Companion).Device = BoardSamples.Device("", 5000, false, BoardSamples.Device("Card Reader", 5000));
            });
            x = Port(v, "22");
            t.Check(x.State == RearPortState.InUse && x.Device.Mbps == 5000 && x.Device.Devices.Count == 2, "both halves of a USB 3 hub are one device");
        }

        static void Unsure(T t)
        {
            t.Check(With(s => { s.UsbPorts.Clear(); s.UsbRead = false; }).Rear.All(x => x.State == RearPortState.Unknown && x.Detail.Contains("could not be read")), "nothing read = all unknown");
            t.Check(With(s => s.UsbPorts.RemoveAll(p => p.Controller == Hero.RearPorts[0].Controller)).Rear.Count(x => x.State == RearPortState.Unknown) == 2, "a missing controller only hides its own ports");
            BoardView v = With(s => { foreach (UsbPort p in s.UsbPorts) p.TypeC = !p.TypeC; });
            t.Check(v.Rear.All(x => x.State == RearPortState.Unknown), "another connector than the manual says = unknown");
            v = With(s => { foreach (UsbPort p in s.UsbPorts) p.TypeC = null; });
            t.Check(v.Rear.All(x => x.State != RearPortState.Unknown), "a missing connector type is fine");
            v = With(s => s.Product = "Another board");
            t.Check(v.Rear.Count == 0 && v.OtherUsb.Count == 9, "a board without a picture lists its devices");
        }

        static void Names(T t)
        {
            t.Equal("CT4000X8SSD9", UsbNames.Pick(new[] { "USB Attached SCSI (UAS) Mass Storage Device", "CT4000X8SSD9" }), "drive");
            t.Equal("HD Webcam", UsbNames.Pick(new[] { "", "USB Composite Device", "HD Webcam" }), "composite");
            t.Equal("Kingston DataTraveler 3.0", UsbNames.Pick(new[] { "USB Mass Storage Device", "Kingston DataTraveler 3.0 USB Device" }), "drive suffix");
            t.Equal("", UsbNames.Pick(new[] { "Generic USB Hub", "USB2.1 Hub", "USB 2.0 Hub", "ASM107x", "Generic SuperSpeed USB Hub", "Unknown USB Device (Port Reset Failed)", "USB Receiver", null }), "names that say nothing");
            t.Equal("USB hub", UsbNames.Full(new UsbDevice { IsHub = true, Devices = { new UsbDevice() } }), "a hub without names");
            t.Equal("ROG Display", UsbNames.Short(new UsbDevice { Name = "ROG Gaming Display" }), "short name");
            t.Equal("USB Gaming", UsbNames.Short(new UsbDevice { Name = "USB Gaming" }), "a short name is kept");
            t.Equal("display", UsbNames.Noun(new UsbDevice { Name = "Big Monitor" }), "noun");
            t.Equal("device", UsbNames.Noun(new UsbDevice { Name = "Mousetrap" }), "whole words only");
        }

        static void Corrections(T t)
        {
            var saved = new Dictionary<string, string>();
            string key20 = Hero.RearPorts.Single(p => p.Id == "20").Key, key22 = Hero.RearPorts.Single(p => p.Id == "22").Key;
            t.Check(!RearPorts.Correct(Hero, saved, key20, "20") && saved.Count == 0, "a right guess saves nothing");
            t.Check(RearPorts.Correct(Hero, saved, key20, "22") && saved.Count == 2 && RearPorts.HasCorrections(Hero, saved), "a correction swaps two ports");
            BoardView v = With();
            RearPorts.Resolve(v, saved);
            t.Check(Port(v, "22").Heading.EndsWith("Keyboard Receiver") && Port(v, "20").State == RearPortState.Free, "the picture follows the correction");
            var copy = new AppSettings { RearPorts = saved };
            t.Check(Json.Deserialize<AppSettings>(Json.Serialize(copy)).RearPorts.Count == 2, "it is kept in the settings");
            t.Check(RearPorts.Correct(Hero, saved, key20, "20") && saved.Count == 0, "swapping back forgets it");
            RearPorts.Correct(Hero, saved, "Front#6", "C3");
            v = With();
            RearPorts.Resolve(v, saved);
            t.Check(Port(v, "C3").Heading.EndsWith("Phone") && v.OtherUsb.Single().Device.Name == "Podcast Microphone", "a port taken for a front port can be put on the back");
            RearPorts.Forget(Hero, saved);
            t.Check(saved.Count == 0, "undo");
            saved[Hero.Id + "/20"] = key22;
            t.Check(RearPorts.Places(Hero, saved)["20"] == key20, "corrections that clash are ignored");
            var old = new AppSettings { RearPorts = null };
            old.Normalize();
            t.Check(old.RearPorts != null, "settings from an older version");
        }

        static void Other(T t)
        {
            BoardView v = With();
            t.Check(v.OtherUsb.Count == 1 && v.OtherUsb[0].Device.Name == "Phone", "front ports are listed, built-in devices are not");
            string report = BoardMap.Report(v, "x");
            t.Check(report.Contains("Rear USB ports") && report.Contains("EC2 (C \u00b7 40G): Slower, Desk Display") && report.Contains("Phone: USB C port, runs at 480 Mbps"), "the text report has the ports");
            t.Check(!report.Contains("PCIROOT"), "no controller paths in the report");
            List<UsbPort> before = BoardSamples.Usb(), now = BoardSamples.Usb();
            BoardSamples.Plug(now, "22", BoardSamples.Device("New", 480));
            t.Check(RearPorts.Arrived(before, now).Single().Device.Name == "New" && RearPorts.Arrived(now, before).Count == 0, "something new on a port");
        }
    }
}
