using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// "Identify a port": waits for something to be plugged in, then asks where. It only reads (once a second, while the page is showing), and saves
    /// the answer in the settings.
    /// </summary>
    public sealed class PortFinder
    {
        const int MostSeconds = 300;
        readonly UiContext ctx;
        readonly Func<BoardView> view;
        readonly Func<RearDrawing> drawing;
        readonly Action redraw;
        readonly TextBlock heading = Ui.Text("", "Text", true, 14, true), text = Ui.Para("", "Text");
        readonly WrapPanel buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        bool asking;
        int seconds, round, failures;
        UsbSocket found;

        public readonly Border Panel;
        /// <summary>Waiting for a device, or for the person to click its port.</summary>
        public bool Active { get; private set; }

        public PortFinder(UiContext context, Func<BoardView> currentView, Func<RearDrawing> currentDrawing, Action redrawRear)
        {
            ctx = context;
            view = currentView;
            drawing = currentDrawing;
            redraw = redrawRear;
            var words = Ui.Stack(3, heading, text);
            AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Assertive);
            Panel = Ui.Card(Ui.Stack(0, words, buttons));
            Panel.Margin = new Thickness(0, 0, 0, 14);
            Panel.Visibility = Visibility.Collapsed;
            timer.Tick += (s, e) => Ask();
        }

        void Say(string title, string body, params Button[] actions)
        {
            heading.Text = title;
            text.Text = body;
            AutomationProperties.SetName(heading, title + ". " + body);
            buttons.Children.Clear();
            foreach (Button b in actions) { b.Margin = new Thickness(0, 0, 8, 0); buttons.Children.Add(b); }
            if (RearPorts.HasCorrections(view().Profile, ctx.Settings.RearPorts)) buttons.Children.Add(Ui.Button("Undo all port changes", Forget, "Small", "Put every rear port back where Tweak Bench first had it"));
            Panel.Visibility = Visibility.Visible;
        }

        Button CancelButton() { return Ui.Button("Cancel", Stop, "Small", "Stop looking for a port"); }

        public void Start()
        {
            found = null;
            seconds = failures = 0;
            round++;
            Active = true;
            if (drawing() != null) drawing().Offer(null, null);
            Say("Plug something into the back of the PC", "Use a port on the PC itself, not on a hub. If you need to free a port, unplug a mouse or keyboard receiver, not a drive that is in use.", CancelButton());
            if (!ctx.IsDemo) timer.Start();
        }

        public void Stop()
        {
            timer.Stop();
            round++;
            Active = false;
            found = null;
            Panel.Visibility = Visibility.Collapsed;
            if (drawing() != null) drawing().Offer(null, null);
        }

        void Ask()
        {
            if (++seconds > MostSeconds) { Stop(); ctx.SetStatus("Identify a port stopped after five minutes."); return; }
            if (asking) return;
            asking = true;
            int mine = round;
            var problems = new List<string>();
            Task.Run(() => UsbReader.Read(problems)).ContinueWith(t => ctx.OnUi(() =>
            {
                asking = false;
                if (t.IsFaulted) t.Exception.Handle(x => true);
                if (!Active || mine != round) return;
                // A hub that is starting up cannot answer yet: ask again a few times. One that never answers only hides its own ports.
                failures = t.IsFaulted || problems.Count > 0 ? failures + 1 : 0;
                if (failures > 0 && failures < 5) return;
                if (t.IsFaulted) { Stop(); ctx.SetStatus("Windows did not list the USB ports, so no port can be identified.", true); return; }
                Reading(t.Result);
            }));
        }

        /// <summary>One new reading of the ports. The tests and screenshots call it with made-up ones.</summary>
        public void Reading(List<UsbPort> now)
        {
            if (!Active) return;
            BoardSnapshot s = view().Snapshot;
            List<UsbSocket> arrived = RearPorts.Arrived(s.UsbPorts, now).Where(x => x.Reachable).ToList();
            bool changed = Signature(s.UsbPorts) != Signature(now);
            s.UsbPorts = now;
            s.UsbRead = true;
            if (changed) redraw();
            // Its name can come a moment after the device itself.
            if (found != null) found = RearPorts.Sockets(now).FirstOrDefault(x => x.Key == found.Key && x.Device != null);
            if (arrived.Count == 1) found = arrived[0];
            else if (arrived.Count > 1) { found = null; Say("More than one device appeared", "Plug in one device at a time.", CancelButton()); return; }
            if (found != null) { if (changed) Offer(); }
            else if (changed) Say("Plug something into the back of the PC", "Tweak Bench saw a device go. Plug one in now, directly into the PC.", CancelButton());
        }

        static string Signature(IEnumerable<UsbPort> ports)
        {
            return string.Join("|", RearPorts.Sockets(ports).Where(x => x.Device != null).Select(x => x.Key + "=" + UsbNames.Full(x.Device) + "," + x.Device.Mbps + "," + x.Device.Fault + "," + x.Device.Devices.Count));
        }

        void Offer()
        {
            string likely = view().Rear.Where(x => x.Key == found.Key).Select(x => x.Id).FirstOrDefault();
            drawing().Offer(view().Rear.Where(Fits).Select(x => x.Id).ToList(), likely);
            Say("Found " + UsbNames.Full(found.Device) + ". Which port is it in?", likely != null ? "Click that port in the picture. The heavy outline is where Tweak Bench thinks it is."
                : "Tweak Bench took this for a front port. If you did use the back, click the port. If not, plug something into the back.", CancelButton());
        }

        bool Fits(RearPortView x) { return !found.TypeC.HasValue || x.Port.TypeC == found.TypeC; }

        /// <summary>The person clicked a port. True when the click was the answer.</summary>
        public bool Choose(RearPortView x)
        {
            if (!Active || found == null) return false;
            if (!Fits(x)) { ctx.SetStatus("That is a USB " + (x.Port.TypeC ? "C" : "A") + " port, but the device is in a USB " + (found.TypeC == true ? "C" : "A") + " port.", true); return true; }
            string name = UsbNames.Full(found.Device);
            bool changed = RearPorts.Correct(view().Profile, ctx.Settings.RearPorts, found.Key, x.Id);
            Stop();
            if (changed) { ctx.SaveSettings(); redraw(); }
            Say(changed ? "Saved" : "The picture was already right", changed ? name + " is now shown in the port you clicked." : name + " is in the port where it was shown.",
                Ui.Button("Identify another", Start, "Small", "Find one more port"), Ui.Button("Done", Stop, "Small", "Close this"));
            return true;
        }

        void Forget()
        {
            RearPorts.Forget(view().Profile, ctx.Settings.RearPorts);
            ctx.SaveSettings();
            Stop();
            redraw();
            ctx.SetStatus("Every rear port is back where Tweak Bench first had it.");
        }
    }
}
