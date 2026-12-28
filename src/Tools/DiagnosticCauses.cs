using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TweakBench.Tools
{
    /// <summary>The parts of the diagnostic, so one finding can be tested again without running everything.</summary>
    [Flags]
    public enum DiagPart { None = 0, Overview = 1, Graphics = 2, Logs = 4, Devices = 8, Storage = 16, Battery = 32, Memory = 64, Processor = 128, GraphicsLoad = 256, Software = 512, Sound = 1024, All = 1023 }

    /// <summary>A button beside a finding or a cause.</summary>
    public sealed class DiagAction
    {
        public string Label = "", Tip = "";
        /// <summary>
        /// What it does: an http(s) or ms-settings: address, "page:&lt;id&gt;", "devmgmt", "memdiag", "powermode" (Best performance),
        /// "drivers" (ask Windows Update), "open:&lt;shortcut file&gt;" or "retest:&lt;parts&gt;".
        /// </summary>
        public string Target = "";
        public DiagAction(string label, string target, string tip = "") { Label = label; Target = target; Tip = tip; }
    }

    /// <summary>One thing that could be behind a finding. Tweak Bench rules out what it can measure; the person ticks the rest.</summary>
    public sealed class DiagCause
    {
        public string Id = "", Text = "";
        /// <summary>How to check it or fix it, in one or two sentences.</summary>
        public string How = "";
        /// <summary>What this run measured about it ("Plugged in for the whole test."), or "".</summary>
        public string Evidence = "";
        /// <summary>The measurement points at this cause.</summary>
        public bool Likely;
        /// <summary>The measurement rules this cause out.</summary>
        public bool Measured;
        /// <summary>When the person ticked it as checked, or null.</summary>
        public DateTime? RuledOutAt;
        public List<DiagAction> Actions = new List<DiagAction>();

        public DiagCause(string id, string text, string how) { Id = id; Text = text; How = how; }
        public bool Open { get { return !Measured && !RuledOutAt.HasValue; } }
        public DiagCause With(string label, string target, string tip = "") { if (!string.IsNullOrEmpty(target)) Actions.Add(new DiagAction(label, target, tip)); return this; }
        public DiagCause Found(string evidence, bool likely) { Evidence = evidence; Likely = likely; return this; }
        public DiagCause NotIt(string evidence) { Evidence = evidence; Measured = true; return this; }
    }

    /// <summary>What the causes are judged with. Read once per run; tests fill it by hand.</summary>
    public sealed class DiagContext
    {
        public PowerState Power = new PowerState();
        /// <summary>The PC or board maker and model ("Razer CH580").</summary>
        public string Maker = "";
        public List<string> GraphicsNames = new List<string>();
        /// <summary>Start menu shortcut of the maker's app (Razer Synapse...), or null.</summary>
        public string MakerApp;
        public PcFacts Facts = new PcFacts();
        public bool Has(string gpu) { return GraphicsNames.Any(n => n.IndexOf(gpu, StringComparison.OrdinalIgnoreCase) >= 0); }
    }

    /// <summary>"It could be X, Y or Z" for every finding that has more than one possible cause.</summary>
    public static class DiagCauses
    {
        /// <summary>Fills in causes and buttons, then applies what the person ruled out or explained before.</summary>
        public static void Apply(DiagReport r, DiagContext x, DiagNotes notes, DateTime now)
        {
            foreach (var c in r.Checks)
            {
                c.Causes.Clear();
                c.Actions.Clear();
                bool found = c.Status == CheckStatus.Problem || c.Status == CheckStatus.Warning || (c.Status == CheckStatus.Info && c.Id == "devices");
                if (!found) continue;
                Describe(c, r, x);
                // The measured favourite first, then what is open, then what is ruled out.
                c.Causes = c.Causes.OrderBy(k => k.Measured ? 2 : k.Likely ? 0 : 1).ToList();
                if (notes == null) continue;
                foreach (var k in c.Causes) k.RuledOutAt = notes.RuledOutAt(c.Id, k.Id, now);
                c.Explained = c.FromLogs && notes.IsExplained(c.Id, c.LastSeen);
            }
        }

        static DiagCause Cause(DiagCheck c, string id, string text, string how) { var k = new DiagCause(id, text, how); c.Causes.Add(k); return k; }

        static void Describe(DiagCheck c, DiagReport r, DiagContext x)
        {
            switch (c.Id)
            {
                case "cpu.load": if (c.Kind == "slow") Slow(c, r, x, false); else Unstable(c, x); break;
                case "cpu.cores": Unstable(c, x); break;
                case "cpu.slowed": Slow(c, r, x, true); break;
                case "log.power-loss":
                case "log.freeze":
                case "log.crash":
                case "log.hardware": Stopped(c, r, x); break;
                case "log.thermal": Heat(c, x); break;
                case "gpu.driver-errors": GraphicsErrors(c, r, x); break;
                case "gpu.sensors": if (c.Kind == "idle-warm" || c.Kind == "hot") GraphicsHot(c, x); break;
                case "gpu.adapter": GraphicsDriver(c, x, "The graphics driver is damaged"); break;
                case "gpu.load": GraphicsLoad(c, x); break;
                case "gpu.benchmark": GraphicsSlower(c, x); break;
                case "tests.noticed": if (c.Kind == "graphics") GraphicsErrors(c, r, x); else if (c.Kind == "hardware") Unstable(c, x); break;
                case "windows.files": c.Actions.Add(new DiagAction("Open Repair & tools", "page:repair", "Repair Windows' files with DISM and System File Checker")); break;
                case "log.apps": c.Actions.Add(new DiagAction("Open Event viewer", "page:events", "See each crash and what it means")); break;
                case "mem.test": MemoryErrors(c, x); break;
                case "sound.windows":
                case "sound.output":
                case "sound.microphone": Sound(c, x); break;
                case "devices": Devices(c, x); break;
            }
        }

        // ------------------------------------------------------------------ processor

        static void Slow(DiagCheck c, DiagReport r, DiagContext x, bool history)
        {
            var load = history ? r.Checks.FirstOrDefault(k => k.Id == "cpu.load") : c;
            bool tested = load != null && load.Power != null;
            var p = tested ? load.Power : x.Power;
            if (p.HasBattery)
            {
                var k = Cause(c, "battery", "It was running on battery power", "Laptops hold the processor back on battery. Plug in and test again.");
                if (p.PluggedIn == true && !history) k.NotIt("Plugged in for the whole test.");
                else if (p.PluggedIn == true) k.Found("It is plugged in now. The older records do not say whether it was then.", false);
                else if (p.PluggedIn == false) k.Found("On battery power " + (tested ? "during the test." : "now."), true);

                k = Cause(c, "charger", "The charger is too weak", "Use the charger that came with the laptop, plugged into the wall. USB-C chargers and docks often give much less power than the laptop needs.");
                if (p.PluggedIn == true && p.DrainMw > 0) k.Found("The battery was draining at " + (p.DrainMw / 1000.0).ToString("0.0", CultureInfo.CurrentCulture) + " W while plugged in, so the charger was not keeping up.", true);
                else if (p.PluggedIn == true && p.DrainMw == 0) k.Found("The battery was not draining. The laptop can still be holding back to stay inside a small charger's limit.", false);
            }
            if (p.Mode.HasValue)
            {
                var k = Cause(c, "power-mode", "Windows' power mode is holding it back", "Best performance lets the processor use more power. You can put it back afterwards.");
                if (p.Mode.Value == PowerMode.BestPerformance) k.NotIt("The power mode is already Best performance.");
                else k.Found("The power mode is " + PowerMode.Name(p.Mode.Value) + ".", p.Mode.Value == PowerMode.BestEfficiency).With("Switch to Best performance", "powermode", "Changes Settings > System > Power > Power mode");
            }
            string app = MakerHelp.AppName(x.Maker);
            if (p.HasBattery || app != null)
                Cause(c, "maker-mode", "The laptop maker's own performance mode is set to quiet or balanced", "Choose the highest performance mode in " + (app ?? "the laptop maker's app") + ". Tweak Bench cannot read or change that setting.")
                    .With("Open " + app, x.MakerApp == null ? null : "open:" + x.MakerApp);
            var heat = Cause(c, "heat", "It is too hot", "Feel for blocked vents and clean out dust. Raise the back of a laptop so air can get in, then test again.");
            if (!history && load != null && load.Kind == "slow")
                heat.Found(load.SlowFromStart ? "It was already slow in the first seconds. Heat usually takes longer than that, so a power limit is more likely." : "It started faster and slowed as the test went on, which is how heat looks.", !load.SlowFromStart);
            Cause(c, "limits", "An undervolt or a power limit is set", "Look in ThrottleStop, Intel XTU, Ryzen Master or the BIOS, and set it back to standard.");
        }

        static void Unstable(DiagCheck c, DiagContext x)
        {
            Cause(c, "overclock", "An overclock or undervolt is not stable", "Set the processor back to standard in the BIOS and in any tuning app, then test again.");
            MemoryProfile(c, x);
            Cause(c, "heat", "It is too hot", "Check that every fan spins and that vents are clear.");
            Cause(c, "hardware", "The processor is faulty", "The likely answer once everything above is ruled out. Use Copy report for a warranty claim.");
        }

        static void MemoryProfile(DiagCheck c, DiagContext x)
        {
            var k = Cause(c, "memory", "The memory is unstable", "Turn the memory's speed profile (XMP or EXPO) off in the BIOS for a while, or run Windows Memory Diagnostic.").With("Windows Memory Diagnostic", "memdiag", "Tests all of the memory. Windows asks before it restarts the PC.");
            if (x.Facts.MemoryAboveStandard) k.Found("The memory runs faster than its standard speed, so a profile is on.", true);
        }

        // ------------------------------------------------------------------ stops and crashes

        static void Stopped(DiagCheck c, DiagReport r, DiagContext x)
        {
            if (c.Id == "log.power-loss")
                Cause(c, "power-cut", "The power was cut: an outage, a pulled cable, an empty battery or the reset button", "If you remember it, press \"I know what this was\".");
            GraphicsDriver(c, x, "A graphics driver problem");
            var facts = x.Facts;
            if (facts.BiosDate.HasValue) Cause(c, "bios", "An old BIOS", "This PC has " + facts.BiosLine(DateTime.Now) + ". Look for a newer one on the maker's support page.").With("Open the support page", MakerHelp.Support(x.Maker));
            Cause(c, "overclock", "An overclock or undervolt", "Set the processor and graphics card back to standard in the BIOS and in any tuning app.");
            MemoryProfile(c, x);
            var mem = r.Checks.FirstOrDefault(k => k.Id == "mem.test");
            var k2 = c.Causes.First(k => k.Id == "memory");
            if (mem != null && mem.Status == CheckStatus.Problem) k2.Found("This run's memory test found errors.", true);
            else if (mem != null && mem.Status == CheckStatus.Good && !k2.Likely) k2.Found("This run's memory test found no errors, but it covers only part of the memory.", false);
            var heat = Cause(c, "heat", "Overheating", "Run the load test and watch whether the PC slows down or stops.").With("Test the processor and memory now", "retest:" + (int)(DiagPart.Memory | DiagPart.Processor));
            var load = r.Checks.FirstOrDefault(k => k.Id == "cpu.load");
            if (load != null && load.Status == CheckStatus.Good) heat.Found("The processor kept its speed under full load in this run.", false);
            Cause(c, "power-supply", x.Power.HasBattery ? "The charger or battery" : "The power supply", x.Power.HasBattery ? "Try another outlet and the original charger." : "The usual suspect once the rest is ruled out, above all if it stops during games.");
        }

        static void Heat(DiagCheck c, DiagContext x)
        {
            Cause(c, "dust", "Dust or blocked vents", "Clean the fans and vents, and keep the vents clear.");
            Cause(c, "fan", "A fan that does not spin", "Listen and look while the PC is busy.");
            Cause(c, "paste", "Old thermal paste", "Common after three or four years. A repair shop can renew it.");
        }

        // ------------------------------------------------------------------ graphics

        static void GraphicsDriver(DiagCheck c, DiagContext x, string text)
        {
            var k = Cause(c, "graphics-driver", text, "Install the newest driver, with the clean install option if there is one. Laptops: if that does not help, try the laptop maker's own version.");
            if (x.Has("NVIDIA")) k.With("NVIDIA drivers", "https://www.nvidia.com/en-us/drivers/");
            if (x.Has("AMD") || x.Has("Radeon")) k.With("AMD drivers", "https://www.amd.com/en/support/download/drivers.html");
            if (x.Has("Intel")) k.With("Intel drivers", "https://www.intel.com/content/www/us/en/support/detect.html");
        }

        static void GraphicsErrors(DiagCheck c, DiagReport r, DiagContext x)
        {
            GraphicsDriver(c, x, "The graphics driver");
            Cause(c, "overclock", "A graphics overclock or undervolt", "Set it back to standard in MSI Afterburner, the NVIDIA app or the laptop maker's app.");
            Cause(c, "one-game", "One game or program", "If it only ever happens in one of them, update it or lower its settings.").With("Open Event viewer", "page:events", "See what ran and what else was logged at the time");
            Cause(c, "heat", "The card is too hot, or its power is not steady", "Use \"Watch while you play\" on this page to see its temperature and slowdowns under load.");
            var card = Cause(c, "card", "The card is failing", "The likely answer once everything above is ruled out. Use Copy report for a warranty claim.");
            if (c.Kind == "hardware") card.Found("The driver logged error codes that usually come from the hardware.", true);
        }

        static void GraphicsLoad(DiagCheck c, DiagContext x)
        {
            if (c.Kind == "hot" || c.Kind == "slow")
            {
                Cause(c, "dust", "Dust or blocked vents", "Clean the fans and vents. Raise the back of a laptop so air can get in, then test again.");
                Cause(c, "power", x.Power.HasBattery ? "The charger or power mode" : "The power supply or its cables", x.Power.HasBattery ? "Use the original charger and the highest performance mode." : "Check that the card's power plugs are pushed all the way in.");
                Cause(c, "paste", "Old thermal paste or pads", "Common after three or four years.");
                if (c.Kind == "slow") Cause(c, "background", "Another program was using the card", "Close games and AI tools, then test again.").With("What's using my PC", "page:resources");
                return;
            }
            Cause(c, "overclock", "A graphics overclock or undervolt" + (c.Kind == "memory" ? ", above all of its memory" : ""), "Set it back to standard in MSI Afterburner, the NVIDIA app or the laptop maker's app, then test again.");
            GraphicsDriver(c, x, "The graphics driver");
            Cause(c, "heat", "The card is too hot", "Look at the temperature above. Clean the fans and vents.");
            Cause(c, "power", x.Power.HasBattery ? "The charger" : "The power supply or its cables", x.Power.HasBattery ? "Use the original charger, plugged into the wall." : "Check that the card's power plugs are pushed all the way in.");
            Cause(c, "card", "The card is failing", "The likely answer once everything above is ruled out. Use Copy report for a warranty claim.");
        }

        static void GraphicsSlower(DiagCheck c, DiagContext x)
        {
            Cause(c, "background", "Another program was using the card", "Close games and AI tools, then test again.").With("What's using my PC", "page:resources");
            Cause(c, "limit", "A power limit is set", "A lower limit makes the card slower on purpose.").With("GPU power limit", "page:gpu-power");
            if (x.Power.HasBattery) Cause(c, "charger", "It was on battery, or the charger is too weak", "Plug in the original charger and test again.");
            Cause(c, "heat", "The card is hotter than last time", "Clean the fans and vents.");
            Cause(c, "driver", "A new driver", "If it started after an update, try the version before it.");
        }

        static void GraphicsHot(DiagCheck c, DiagContext x)
        {
            Cause(c, "background", "A program is using the card", "See which apps are using it now.").With("What's using my PC", "page:resources");
            Cause(c, "dust", "Dust or blocked vents", "Clean the fans and vents. Raise the back of a laptop so air can get in.");
            Cause(c, "fans-stop", "The fans stop on purpose while the card is quiet", "Many cards do this below about 50 to 60 °C. Above that they should be spinning.");
            Cause(c, "paste", "Old thermal paste or pads", "Common after three or four years.");
        }

        // ------------------------------------------------------------------ memory and devices

        static void MemoryErrors(DiagCheck c, DiagContext x)
        {
            Cause(c, "profile", "A memory speed profile (XMP or EXPO) that is not stable", "Turn it off in the BIOS and test again.").Found(x.Facts.MemoryAboveStandard ? "The memory runs faster than its standard speed, so a profile is on." : "", x.Facts.MemoryAboveStandard);
            Cause(c, "seating", "A module that is not seated well", "Shut down, unplug, take the modules out and press them back in.");
            Cause(c, "module", "A faulty module", "Test one module at a time.").With("Windows Memory Diagnostic", "memdiag", "Tests all of the memory. Windows asks before it restarts the PC.");
        }

        static void Sound(DiagCheck c, DiagContext x)
        {
            const string settings = "ms-settings:sound";
            if (c.Id == "sound.windows" && c.Kind == "service") c.Actions.Add(new DiagAction("Open Services", "services", "Start Windows Audio there"));
            if (c.Id == "sound.microphone" && c.Kind == "blocked") { c.Actions.Add(new DiagAction("Microphone privacy settings", "ms-settings:privacy-microphone", "Turn on \"Let desktop apps access your microphone\"")); return; }
            c.Actions.Add(new DiagAction("Sound settings", settings));
            if (c.Kind == "muted" || c.Kind == "service") return;
            bool mic = c.Id == "sound.microphone";
            if (mic) Cause(c, "mute-key", "A mute switch or key", "Look for a switch on the headset or its cable, and a microphone key on the keyboard.");
            Cause(c, "wrong-device", mic ? "Windows listens to a different microphone" : "Windows plays through a different device", "Check which one is chosen in Sound settings.").With("Sound settings", settings);
            if (c.Kind == "one") Cause(c, "balance", "The left and right balance is not even", "Sound settings, your device, then Left channel and Right channel.").With("Sound settings", settings);
            if (c.Kind == "gaps" || c.Kind == "distorted" || c.Kind == "lost") Cause(c, "effects", "Audio effects", "Turn off audio enhancements for the device, and any equalizer such as THX, Nahimic or Dolby.").With("Playback devices", "mmsys", "Open the device's properties to find Enhancements");
            Cause(c, "cable", "A cable, plug or wireless link", "Unplug it and try another port or cable. Charge wireless headsets.");
            Cause(c, "audio-driver", "The sound driver", "Install the maker's newest driver, or remove the device in Device Manager and restart.").With("Open Device Manager", "devmgmt").With("Open the support page", MakerHelp.Support(x.Maker));
            Cause(c, "hardware", mic ? "The microphone is faulty" : "The speaker or headset is faulty", "Try it on another PC or phone. If it fails there too, it is broken.");
        }

        static void Devices(DiagCheck c, DiagContext x)
        {
            bool missing = c.HardwareIds.Count > 0;
            if (missing) c.Actions.Add(new DiagAction("Find a driver", "drivers", "Asks Windows Update whether it has a driver for this device. Nothing is installed until you choose it."));
            c.Actions.Add(new DiagAction("Open Device Manager", "devmgmt"));
            string page = MakerHelp.Support(x.Maker);
            if (page != null) c.Actions.Add(new DiagAction("Open " + x.Maker.Split(' ')[0] + " support", page));
        }

        /// <summary>One line under the list: what is left, or what to do when nothing is. "" while more than one cause is open.</summary>
        public static string Left(DiagCheck c)
        {
            if (c.Causes.Count == 0) return "";
            var open = c.Causes.Where(k => k.Open).ToList();
            if (open.Count == 1) return "That leaves one: " + open[0].Text.Substring(0, 1).ToLowerInvariant() + open[0].Text.Substring(1) + ".";
            if (open.Count == 0) return "Everything on this list is ruled out. Use Copy report and ask the maker or a repair shop to look at it.";
            return "";
        }
    }
}
