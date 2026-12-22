using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TweakBench.Tools
{
    /// <summary>Installed (blue), Empty (grey), Free (green), Shared (amber), Disabled and Unknown. Every one is also written out in words.</summary>
    public enum BoardSlotState { Installed, Empty, Free, Shared, Disabled, Unknown }

    /// <summary>Something on the pictures a person can point at: a slot on the board or a port on the back.</summary>
    public abstract class MapSpot
    {
        /// <summary>The short heading and the one plain sentence of the pop-up.</summary>
        public string Heading = "", Detail = "";
    }

    /// <summary>One slot of the map with everything the page shows about it.</summary>
    public sealed class BoardSlotView : MapSpot
    {
        public BoardSlot Slot;
        public BoardSlotState State = BoardSlotState.Unknown;
        /// <summary>True = something is in it, false = empty, null = could not be told.</summary>
        public bool? InUse;
        public BoardDevice Device;
        public FirmwareDimm Dimm;
        /// <summary>The measured link width, or null when it could not be read. Never a prediction.</summary>
        public int? Width, MaxWidth;
        /// <summary>Text on the drawing ("Free", "9100 PRO  4 TB", "RTX 5090").</summary>
        public string Label = "";
        /// <summary>How the slot was resolved, for the details section.</summary>
        public string Evidence = "";

        public string Id { get { return Slot.Id; } }
        public string StateWord { get { return BoardMap.Word(State); } }
        public bool HasGraphics { get { return State == BoardSlotState.Installed && Device != null && Device.Kind == BoardDeviceKind.Graphics; } }
        /// <summary>"×8", "×?" for a card whose width is unknown, or "".</summary>
        public string WidthText { get { return HasGraphics ? BoardMap.Lanes(Width) : ""; } }
    }

    /// <summary>One graphics card before and after adding a drive.</summary>
    public sealed class LaneChange
    {
        public string SlotId = "", Name = "";
        /// <summary>The measured width now, or null when it could not be read.</summary>
        public int? Now;
        /// <summary>What the manual allows without and with the drive. 0 = the slot is turned off.</summary>
        public int Before, After;
        public bool Changes { get { return After != Before; } }
    }

    /// <summary>What adding a drive to one socket would do. Made from a copy: the detected state is never changed.</summary>
    public sealed class BoardPreview
    {
        public string SlotId = "";
        /// <summary>False when the socket is in use, disabled, unknown or not a drive socket.</summary>
        public bool Allowed;
        public string Title = "", Text = "";
        public List<LaneChange> Cards = new List<LaneChange>();
    }

    /// <summary>The resolved map: a profile plus what was detected.</summary>
    public sealed class BoardView
    {
        /// <summary>Null when Tweak Bench has no drawing for this exact board.</summary>
        public BoardProfile Profile;
        public BoardSnapshot Snapshot;
        public List<BoardSlotView> Slots = new List<BoardSlotView>();
        /// <summary>Devices that are not in a slot on the map (USB drives, built-in graphics, or a slot that could not be told).</summary>
        public List<BoardDevice> Elsewhere = new List<BoardDevice>();
        public List<RearPortView> Rear = new List<RearPortView>();
        /// <summary>USB sockets with something on them that are not on the picture: front ports, headers inside the case, or every one on an unknown board.</summary>
        public List<UsbSocket> OtherUsb = new List<UsbSocket>();
        /// <summary>Why the lane rules do not apply here, or null when they do.</summary>
        public string RulesProblem;

        public BoardSlotView Find(string id) { return Slots.FirstOrDefault(s => s.Id == id); }
    }

    /// <summary>Puts devices into slots and works out what a new drive would do. Pure: no Windows calls and no guesses.</summary>
    public static class BoardMap
    {
        const string Times = "×", Dot = " · ";

        public static string Lanes(int? width) { return Times + (width.HasValue ? width.Value.ToString(CultureInfo.InvariantCulture) : "?"); }

        public static string Word(BoardSlotState s) { return s.ToString(); }

        // ------------------------------------------------------------------ which device is where

        public static BoardView Resolve(BoardSnapshot s, IEnumerable<BoardProfile> profiles = null)
        {
            var v = new BoardView { Snapshot = s, Profile = BoardProfiles.Match(s, profiles) };
            RearPorts.Resolve(v);
            if (v.Profile == null) { v.Elsewhere = s.Devices.ToList(); return v; }

            foreach (BoardSlot slot in v.Profile.Slots)
            {
                var x = new BoardSlotView { Slot = slot };
                v.Slots.Add(x);
                if (slot.Kind == BoardSlotKind.Cpu) ResolveCpu(x, s);
                else if (slot.Kind == BoardSlotKind.Memory) ResolveMemory(x, s);
            }
            ResolveConnectors(v);
            ResolveLanes(v);
            return v;
        }

        static void ResolveCpu(BoardSlotView x, BoardSnapshot s)
        {
            string name = BoardNames.CleanCpu(s.Cpu);
            x.InUse = true; // the PC is running
            x.State = name.Length > 0 ? BoardSlotState.Installed : BoardSlotState.Unknown;
            x.Heading = "CPU" + Dot + x.StateWord;
            x.Label = name.Length > 0 ? name : "Unknown";
            x.Detail = name.Length > 0 ? name : "Windows did not report the processor's name.";
            x.Evidence = "The processor name in Windows";
        }

        static bool Same(string a, string b) { return BoardProfile.Normalize(a) == BoardProfile.Normalize(b); }

        static void ResolveMemory(BoardSlotView x, BoardSnapshot s)
        {
            var rows = s.Dimms.Where(d => Same(d.Bank, x.Slot.FirmwareBank) && Same(d.Locator, x.Slot.FirmwareLocator)).ToList();
            x.Evidence = "Firmware memory table, " + x.Slot.FirmwareBank + " " + x.Slot.FirmwareLocator;
            if (rows.Count == 1 && rows[0].SizeBytes >= 0)
            {
                bool used = rows[0].SizeBytes > 0;
                string size = BoardNames.Gib(rows[0].SizeBytes);
                x.Dimm = rows[0];
                x.InUse = used;
                x.State = used ? BoardSlotState.Installed : BoardSlotState.Empty;
                x.Label = used ? size : "Empty";
                x.Detail = used ? (size + " " + rows[0].Type).Trim() : "No memory module installed.";
            }
            else Unknown(x, rows.Count == 0 ? "The firmware does not list this memory socket."
                : rows.Count > 1 ? "The firmware lists this memory socket more than once." : "The firmware does not say what is in this socket.");
            x.Heading = x.Id + Dot + x.StateWord;
        }

        static string Noun(BoardSlotView x) { return x.Slot.Kind == BoardSlotKind.Pcie ? "slot" : "socket"; }
        static string Count(int lanes) { return lanes + (lanes == 1 ? " PCIe lane" : " PCIe lanes"); }

        static void Unknown(BoardSlotView x, string why)
        {
            x.State = BoardSlotState.Unknown;
            x.InUse = null;
            x.Label = "Unknown";
            x.Detail = why;
        }

        sealed class Placed { public BoardDevice Device; public int Step; }

        static void ResolveConnectors(BoardView v)
        {
            BoardSnapshot s = v.Snapshot;
            var views = v.Slots.Where(x => x.Slot.Kind == BoardSlotKind.Pcie || x.Slot.Kind == BoardSlotKind.Drive).ToList();
            var rows = views.ToDictionary(x => x, x => s.Slots.Where(r => x.Slot.FirmwareNames.Any(n => Same(n, r.Name))).ToList());

            // A device belongs to the slot whose address is nearest to it on its way up to the processor. Two slots at one address prove nothing.
            var placed = views.ToDictionary(x => x, x => new List<Placed>());
            var unclear = new HashSet<BoardSlotView>();
            foreach (BoardDevice d in s.Devices)
            {
                var hits = new List<BoardSlotView>();
                int step = -1;
                while (hits.Count == 0 && ++step < d.Path.Count)
                {
                    PciAddress at = d.Path[step].Address;
                    hits = views.Where(x => rows[x].Count == 1 && rows[x][0].Address.HasValue && rows[x][0].Address.Value.Equals(at)).ToList();
                }
                if (hits.Count == 1) placed[hits[0]].Add(new Placed { Device = d, Step = step });
                else
                {
                    foreach (BoardSlotView h in hits) unclear.Add(h);
                    v.Elsewhere.Add(d);
                }
            }

            foreach (BoardSlotView x in views)
            {
                Placed found = placed[x].OrderBy(p => p.Device.Kind == BoardDeviceKind.Graphics ? 0 : 1).FirstOrDefault();
                List<FirmwareSlot> firmware = rows[x];
                SlotUsage usage = firmware.Count == 1 ? firmware[0].Usage : SlotUsage.Unknown;
                x.Evidence = firmware.Count != 1 ? "No single row in the firmware's slot table"
                    : "Firmware slot table: " + (usage == SlotUsage.InUse ? "in use" : usage == SlotUsage.Available ? "available" : usage == SlotUsage.Unavailable ? "unavailable" : "not stated")
                    + (found != null ? "; matched to the device by PCI address " + firmware[0].Address : "");

                if (firmware.Count == 0) Unknown(x, "The firmware does not list this " + Noun(x) + ".");
                else if (firmware.Count > 1) Unknown(x, "The firmware lists this " + Noun(x) + " more than once.");
                else if (unclear.Contains(x)) Unknown(x, "The firmware gives another slot the same address, so what is in this one could not be told.");
                else if (found != null && (usage == SlotUsage.Available || usage == SlotUsage.Unavailable))
                {
                    Unknown(x, "The firmware says this " + Noun(x) + " is " + (usage == SlotUsage.Available ? "empty" : "unavailable") + ", but Windows finds " + BoardNames.Full(found.Device) + " there.");
                    x.Device = found.Device;
                }
                else if (found != null) Install(x, found);
                else if (usage == SlotUsage.InUse)
                {
                    x.State = BoardSlotState.Installed;
                    x.InUse = true;
                    x.Label = "In use";
                    x.Detail = "The firmware reports " + (x.Slot.Kind == BoardSlotKind.Pcie ? "a card" : "a drive") + " here, but Windows does not show which one.";
                }
                else if (usage == SlotUsage.Available)
                {
                    // For a drive socket this is only the first half: ResolveLanes turns it into Free, Shared or Unknown.
                    x.State = BoardSlotState.Empty;
                    x.InUse = false;
                    x.Label = "Empty";
                    x.Detail = "No card detected in this slot.";
                }
                else if (usage == SlotUsage.Unavailable)
                {
                    Unknown(x, "The firmware reports this " + Noun(x) + " as unavailable.");
                    x.State = BoardSlotState.Disabled;
                    x.Label = "Disabled";
                }
                else Unknown(x, "The firmware does not say whether this " + Noun(x) + " is in use.");
                x.Heading = (x.HasGraphics ? x.Label : x.Id) + Dot + x.StateWord;
            }

            int cards = views.Count(x => x.HasGraphics);
            foreach (BoardSlotView x in views.Where(x => x.HasGraphics && x.Detail.Length == 0))
                x.Detail = !x.Width.HasValue ? "Its current lane width could not be read."
                    : "Using " + Count(x.Width.Value) + (cards == 2 ? " with both cards installed." : cards > 2 ? " with " + cards + " cards installed." : ".");
        }

        static void Install(BoardSlotView x, Placed p)
        {
            BoardDevice d = p.Device;
            x.State = BoardSlotState.Installed;
            x.InUse = true;
            x.Device = d;
            if (d.Kind != BoardDeviceKind.Graphics) { x.Label = BoardNames.ShortDrive(d); x.Detail = BoardNames.FullDrive(d); return; }

            x.Label = BoardNames.ShortGpu(d.Name);
            // The slot's own link is the first device below its port. A card can have a switch on it that reports another width further in.
            PciStep link = d.Path[Math.Max(0, p.Step - 1)];
            x.MaxWidth = link.MaxWidth > 0 ? link.MaxWidth : null;
            int? windows = link.Width > 0 ? link.Width : null, driver = d.DriverWidth > 0 ? d.DriverWidth : null;
            if (windows.HasValue && driver.HasValue && windows != driver)
                x.Detail = "Windows says " + Count(windows.Value) + " and the graphics driver says " + driver.Value + ", so no width is shown.";
            else x.Width = driver ?? windows;
        }

        // ------------------------------------------------------------------ lanes

        /// <summary>"your RTX 3070", or the connector when two cards have the same name or the name is not known.</summary>
        static string CardName(BoardView v, BoardSlotView card)
        {
            string name = card.Device == null ? "" : BoardNames.ShortGpu(card.Device.Name);
            bool twice = v.Slots.Any(x => x != card && x.HasGraphics && BoardNames.ShortGpu(x.Device.Name) == name);
            return name.Length == 0 || twice ? "the card in " + card.Id : "your " + name;
        }

        static string Sentence(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }
        static int Fit(int allowed, int? max) { return max.HasValue && max.Value < allowed ? max.Value : allowed; }

        static HashSet<string> SocketsInUse(BoardView v) { return new HashSet<string>(v.Slots.Where(x => x.Slot.Kind == BoardSlotKind.Drive && x.InUse == true).Select(x => x.Id)); }

        /// <summary>Why the documented lane table cannot be used for this PC right now, or null.</summary>
        static string WhyNoRules(BoardView v)
        {
            LaneRules rules = v.Profile.Rules;
            if (rules == null) return "Tweak Bench has no lane rules for this board.";
            if (!v.Profile.SupportsCpu(v.Snapshot.Cpu)) return "The lane rules for this board were only checked for " + v.Profile.CpuScope + ".";
            var cards = rules.Cards.Select(v.Find).ToList();
            if (cards.Any(c => c == null || !c.HasGraphics))
                return "The lane rules for this board were only checked with a graphics card in both " + string.Join(" and ", rules.Cards) + ".";
            string open = rules.Sockets.FirstOrDefault(id => v.Find(id) == null || !v.Find(id).InUse.HasValue);
            if (open != null) return "It could not be told whether " + open + " is in use, and it shares lanes with a graphics card.";
            Dictionary<string, int> now = rules.Evaluate(SocketsInUse(v));
            if (now == null) return "The lane rules for this board do not cover this combination.";
            foreach (BoardSlotView c in cards)
            {
                int allowed = Fit(now[c.Id], c.MaxWidth);
                // A card that works in a slot the manual turns off contradicts the manual even when its width is unknown.
                if (allowed == 0 || (c.Width.HasValue && c.Width.Value != allowed))
                    return Sentence(CardName(v, c)) + (c.Width.HasValue ? " uses " + Count(c.Width.Value) : " is working") + ", but the manual gives it " + (allowed == 0 ? "none" : allowed.ToString(CultureInfo.InvariantCulture))
                        + " with these drives. The two do not agree, so the effect cannot be predicted.";
            }
            return null;
        }

        static void ResolveLanes(BoardView v)
        {
            LaneRules rules = v.Profile.Rules;
            v.RulesProblem = WhyNoRules(v);
            FindDisabledCards(v, rules);

            BoardDevice lost = v.Elsewhere.FirstOrDefault(d => d.IsPcieDrive);
            foreach (BoardSlotView x in v.Slots.Where(x => x.Slot.Kind == BoardSlotKind.Drive && x.State == BoardSlotState.Empty))
            {
                string why = !v.Snapshot.DrivesRead ? "The drives could not be listed, so this socket could not be confirmed empty."
                    : lost != null ? BoardNames.FullDrive(lost) + " could not be matched to a socket, so this one may not be empty."
                    : v.RulesProblem;
                BoardPreview p = why == null ? Compute(v, x) : null;
                if (p == null)
                {
                    x.State = BoardSlotState.Unknown;
                    x.Label = "Unknown";
                    x.Heading = x.Id + Dot + "Reported empty" + Dot + "Unknown";
                    x.Detail = why ?? "What a drive here would do to the graphics cards is not documented.";
                    continue;
                }
                bool shared = p.Cards.Any(c => c.Changes);
                x.State = shared ? BoardSlotState.Shared : BoardSlotState.Free;
                x.Label = x.StateWord;
                x.Heading = x.Id + Dot + (shared ? "Empty" + Dot + "Shared lanes" : "Available");
                x.Detail = p.Text;
            }
        }

        /// <summary>A slot the firmware calls occupied, that Windows does not see, and that the manual turns off with the drives present.</summary>
        static void FindDisabledCards(BoardView v, LaneRules rules)
        {
            if (rules == null || !v.Profile.SupportsCpu(v.Snapshot.Cpu)) return;
            if (rules.Cards.Any(id => v.Find(id) == null || v.Find(id).State != BoardSlotState.Installed) || rules.Sockets.Any(id => v.Find(id) == null || !v.Find(id).InUse.HasValue)) return;
            Dictionary<string, int> now = rules.Evaluate(SocketsInUse(v));
            if (now == null) return;
            foreach (BoardSlotView x in rules.Cards.Select(v.Find).Where(x => x.Device == null && now[x.Id] == 0))
            {
                x.State = BoardSlotState.Disabled;
                x.Label = "Disabled";
                x.Heading = x.Id + Dot + x.StateWord;
                x.Detail = "A drive in " + string.Join(" or ", rules.Sockets.Where(id => v.Find(id).InUse == true)) + " takes this slot's lanes, so the card here is off.";
            }
        }

        /// <summary>Adds one drive to a copy of the sockets in use and compares. Null when the rules say nothing about this socket.</summary>
        static BoardPreview Compute(BoardView v, BoardSlotView socket)
        {
            LaneRules rules = v.Profile.Rules;
            if (!rules.Sockets.Contains(socket.Id) && !rules.Independent.Contains(socket.Id)) return null;
            HashSet<string> now = SocketsInUse(v), then = new HashSet<string>(now) { socket.Id };
            Dictionary<string, int> before = rules.Evaluate(now), after = rules.Evaluate(then);
            if (before == null || after == null) return null;

            var p = new BoardPreview { SlotId = socket.Id, Allowed = true, Title = "A new drive in " + socket.Id };
            var text = new List<string>();
            foreach (string id in rules.Cards)
            {
                BoardSlotView card = v.Find(id);
                var c = new LaneChange { SlotId = id, Name = BoardNames.ShortGpu(card.Device.Name), Now = card.Width, Before = Fit(before[id], card.MaxWidth), After = Fit(after[id], card.MaxWidth) };
                p.Cards.Add(c);
                if (!c.Changes) continue;
                string name = CardName(v, card);
                if (c.After == 0) text.Add("Adding a drive here would disable " + name + ".");
                else if (c.Now.HasValue) text.Add(Sentence(name) + " would drop from " + c.Now + " lanes to " + c.After + ".");
                else text.Add(Sentence(name) + " would be limited to " + c.After + " lanes.");
            }
            if (text.Count == 0)
            {
                string both = p.Cards.Count == 2 ? "Both GPUs" : "All GPUs";
                bool same = p.Cards.All(c => c.Now.HasValue && c.Now == p.Cards[0].Now);
                text.Add(both + (same ? " would stay at " + p.Cards[0].Now + " lanes each." : " would keep the lanes they have now."));
            }
            p.Text = string.Join(" ", text);
            return p;
        }

        /// <summary>What adding a drive to this slot would do, or why that cannot be shown.</summary>
        public static BoardPreview Preview(BoardView v, string slotId)
        {
            BoardSlotView x = v.Find(slotId);
            if (x == null || x.Slot.Kind != BoardSlotKind.Drive) return new BoardPreview { SlotId = slotId, Title = slotId, Text = "Only drive sockets can be tried." };
            if (x.State == BoardSlotState.Free || x.State == BoardSlotState.Shared) return Compute(v, x);
            var p = new BoardPreview { SlotId = slotId, Title = x.Heading, Text = x.Detail };
            if (x.State == BoardSlotState.Installed) p.Text = (x.Device == null ? "A drive" : BoardNames.FullDrive(x.Device)) + " is already here. Select an empty socket to try a new drive.";
            return p;
        }

        // ------------------------------------------------------------------ text

        /// <summary>"Takes 2242, 2260 and 2280 drives. PCIe 5.0 ×4, wired to the processor."</summary>
        public static string SocketText(BoardSlot s)
        {
            if (s.Kind != BoardSlotKind.Drive) return "";
            var sizes = s.LengthsMm.Select(mm => "22" + mm).ToList();
            string list = sizes.Count == 0 ? "" : "Takes " + (sizes.Count == 1 ? sizes[0] : string.Join(", ", sizes.Take(sizes.Count - 1)) + " and " + sizes.Last()) + " drives. ";
            return list + "PCIe " + s.PcieGeneration + ".0 " + Lanes(s.Lanes) + ", wired to the " + (s.OnCpu ? "processor" : "chipset") + ".";
        }

        /// <summary>"128 GB  DDR5", or "" when a socket is unknown (a total would then be a guess).</summary>
        public static string MemoryTotal(BoardView v)
        {
            var dimms = v.Slots.Where(x => x.Slot.Kind == BoardSlotKind.Memory).ToList();
            var used = dimms.Where(x => x.InUse == true).ToList();
            if (used.Count == 0 || dimms.Any(x => x.State == BoardSlotState.Unknown)) return "";
            string type = used.All(x => x.Dimm.Type == used[0].Dimm.Type) ? used[0].Dimm.Type : "";
            return (BoardNames.Gib(used.Sum(x => x.Dimm.SizeBytes)) + "  " + type).Trim();
        }

        /// <summary>Where a device that is not on the map is.</summary>
        public static string ElsewhereText(BoardView v, BoardDevice d)
        {
            if (d.Bus == "USB" || d.Bus == "SATA") return "connected by " + d.Bus;
            if (v.Profile == null) return d.Bus.Length > 0 ? d.Bus : "connection unknown";
            return d.Kind == BoardDeviceKind.Graphics ? "not in a slot on this map (graphics built into the processor show up here)" : "its socket could not be told";
        }

        /// <summary>The slots of a board without a drawing, exactly as the firmware names them. An empty one is never called free.</summary>
        public static List<KeyValuePair<string, string>> Unmatched(BoardSnapshot s)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (FirmwareDimm d in s.Dimms)
                list.Add(new KeyValuePair<string, string>((d.Bank + " " + d.Locator).Trim(), d.SizeBytes > 0 ? (BoardNames.Gib(d.SizeBytes) + " " + d.Type).Trim() : d.SizeBytes == 0 ? "Reported empty" : "Unknown"));
            foreach (FirmwareSlot x in s.Slots)
                list.Add(new KeyValuePair<string, string>(x.Name, x.Usage == SlotUsage.InUse ? "In use" : x.Usage == SlotUsage.Available ? "Reported empty, effect of using it unknown" : x.Usage == SlotUsage.Unavailable ? "Reported unavailable" : "Unknown"));
            return list;
        }

        /// <summary>The map as text: Copy, and the --motherboard command. No serial numbers.</summary>
        public static string Report(BoardView v, string title)
        {
            BoardSnapshot s = v.Snapshot;
            var b = new StringBuilder();
            b.AppendLine(title);
            b.AppendLine("Board: " + BoardNames.Board(s) + (s.Revision.Length > 0 ? ", " + s.Revision : ""));
            b.AppendLine("Processor: " + (s.Cpu.Length > 0 ? BoardNames.CleanCpu(s.Cpu) : "unknown"));
            b.AppendLine("Drawing: " + (v.Profile == null ? "none for this exact board" : v.Profile.Id + " version " + v.Profile.Version));
            if (v.RulesProblem != null) b.AppendLine("Lane rules not used: " + v.RulesProblem);
            b.AppendLine();
            foreach (BoardSlotView x in v.Slots)
            {
                b.AppendLine(x.Id + ": " + x.StateWord + (x.Label != x.StateWord ? ", " + x.Label.Replace("  ", " ") : "") + (x.WidthText.Length > 0 ? " " + x.WidthText : ""));
                b.AppendLine("  " + x.Detail);
                if (x.Evidence.Length > 0) b.AppendLine("  Source: " + x.Evidence);
            }
            if (v.Profile == null) foreach (var row in Unmatched(s)) b.AppendLine(row.Key + ": " + row.Value);
            if (v.Elsewhere.Count > 0)
            {
                b.AppendLine();
                b.AppendLine(v.Profile == null ? "Detected devices" : "Not on the map");
                foreach (BoardDevice d in v.Elsewhere) b.AppendLine("  " + BoardNames.Full(d) + ": " + ElsewhereText(v, d));
            }
            if (v.Rear.Count > 0)
            {
                b.AppendLine();
                b.AppendLine("Rear USB ports");
                foreach (RearPortView x in v.Rear)
                {
                    b.AppendLine("  " + x.Id + " (" + x.Port.SpeedText + "): " + x.StateWord + (x.Device != null ? ", " + UsbNames.Full(x.Device) : ""));
                    b.AppendLine("    " + x.Detail);
                }
            }
            if (v.OtherUsb.Count > 0)
            {
                b.AppendLine();
                b.AppendLine(v.Rear.Count > 0 ? "USB devices on front ports or inside the case" : "USB devices");
                foreach (UsbSocket x in v.OtherUsb) b.AppendLine("  " + UsbNames.Full(x.Device) + ": " + RearPorts.Line(x));
            }
            if (s.Problems.Count > 0) b.AppendLine();
            foreach (string p in s.Problems) b.AppendLine("Could not read: " + p);
            return b.ToString();
        }
    }
}
