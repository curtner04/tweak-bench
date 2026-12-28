using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

namespace TweakBench.Tools
{
    /// <summary>What the person heard for one speaker.</summary>
    public enum Heard { NotAsked, Clear, Distorted, Nothing }

    /// <summary>One speaker channel in the sound test.</summary>
    public sealed class AudioChannel
    {
        public string Name = "";
        public double Frequency;
        /// <summary>How loud the tone was in what Windows sent to the device, and in what the microphone picked up (0 to 1, NaN = not measured).</summary>
        public double Sent = double.NaN, Picked = double.NaN;
        /// <summary>The microphone's level at this pitch while nothing played.</summary>
        public double Quiet = double.NaN;
        public Heard Heard = Heard.NotAsked;
        /// <summary>The tone came back clearly above the room's own noise.</summary>
        public bool PickedUp { get { return !double.IsNaN(Picked) && !double.IsNaN(Quiet) && Picked > 0.0002 && Picked > Quiet * 5; } }
    }

    /// <summary>Everything the sound test measured. Recordings stay in memory and are gone when the page closes.</summary>
    public sealed class AudioResult
    {
        public List<string> StoppedServices = new List<string>();
        public List<string> Outputs = new List<string>(), Inputs = new List<string>();
        public string Output = "", Input = "", OutputFormat = "", InputFormat = "";
        public double Volume = double.NaN, MicVolume = double.NaN;
        public bool Muted, MicMuted;
        public List<AudioChannel> Channels = new List<AudioChannel>();
        /// <summary>Gaps Windows reported while it recorded its own output.</summary>
        public int Gaps;
        public string OutputError = "", InputError = "";
        public bool MicBlocked;
        /// <summary>The microphone's loudest moment while the person spoke, and its level in silence (0 to 1).</summary>
        public double Voice = double.NaN, Floor = double.NaN;
        /// <summary>Every sample from the microphone was exactly zero.</summary>
        public bool MicSilent;
        public bool Stopped;
        /// <summary>The person's voice, mono, for "Play my recording".</summary>
        public float[] Recording;
        public int RecordingRate;
        public Heard Playback = Heard.NotAsked;
    }

    /// <summary>
    /// The sound test. Software: Windows' audio services, the devices, volume and mute, and whether a tone that is played arrives complete in
    /// Windows' own output. Hardware: a tone on every speaker in turn, which the microphone listens for and the person confirms, and the
    /// microphone with the person's voice. Quiet tones (about -20 dB), nothing is saved and no setting is changed.
    /// </summary>
    public static class AudioTest
    {
        const double ToneSeconds = 1.2, Level = 0.1, SpeakSeconds = 4;

        // ------------------------------------------------------------------ pure parts

        public static string[] ChannelNames(int count)
        {
            switch (count)
            {
                case 1: return new[] { "Speaker" };
                case 2: return new[] { "Left", "Right" };
                case 4: return new[] { "Front left", "Front right", "Back left", "Back right" };
                case 6: return new[] { "Front left", "Front right", "Center", "Subwoofer", "Back left", "Back right" };
                case 8: return new[] { "Front left", "Front right", "Center", "Subwoofer", "Back left", "Back right", "Side left", "Side right" };
                default: return Enumerable.Range(1, Math.Max(1, count)).Select(i => "Channel " + i).ToArray();
            }
        }

        /// <summary>The strength of one pitch in a recording (Goertzel): about the amplitude of a tone at that pitch, 0 when it is absent.</summary>
        public static double ToneLevel(float[] s, int from, int count, double frequency, int rate)
        {
            from = Math.Max(0, from);
            count = Math.Min(count, s.Length - from);
            if (count < rate / 20) return 0;
            double w = 2 * Math.PI * frequency / rate, c = 2 * Math.Cos(w), a = 0, b = 0;
            for (int i = 0; i < count; i++)
            {
                // A Hann window keeps other sounds from leaking into this pitch.
                double v = s[from + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (count - 1))) + c * a - b;
                b = a; a = v;
            }
            return Math.Sqrt(Math.Max(0, a * a + b * b - c * a * b)) * 4 / count;
        }

        /// <summary>The loudest tenth of a second (root mean square).</summary>
        public static double Loudest(float[] s, int from, int count, int rate)
        {
            int size = Math.Max(1, rate / 10);
            double best = 0;
            for (int at = Math.Max(0, from); at + size <= Math.Min(s.Length, from + count); at += size)
            {
                double sum = 0;
                for (int i = 0; i < size; i++) sum += s[at + i] * (double)s[at + i];
                best = Math.Max(best, Math.Sqrt(sum / size));
            }
            return best;
        }

        static string Percent(double v) { return Math.Round(v * 100).ToString("0", CultureInfo.CurrentCulture) + "%"; }

        /// <summary>Judges the measurements and the person's answers.</summary>
        public static List<DiagCheck> Verdict(AudioResult r)
        {
            var list = new List<DiagCheck>();
            var w = new DiagCheck(Diagnostics.Sound, "Windows sound") { Id = "sound.windows" };
            list.Add(w);
            if (r.Outputs.Count > 0) w.Details.Add("Outputs: " + string.Join(", ", r.Outputs));
            if (r.Inputs.Count > 0) w.Details.Add("Microphones: " + string.Join(", ", r.Inputs));
            var sent = r.Channels.Where(c => !double.IsNaN(c.Sent)).ToList();
            bool arrived = sent.Count > 0 && sent.All(c => c.Sent > Level * 0.02);
            if (r.StoppedServices.Count > 0) { w.Kind = "service"; w.Set(CheckStatus.Problem, "Windows' sound service is not running: " + string.Join(", ", r.StoppedServices) + "."); }
            else if (r.Output.Length == 0) { w.Kind = "none"; w.Set(CheckStatus.Problem, "Windows has no sound output: no speakers or headphones are connected and turned on."); }
            else if (r.OutputError.Length > 0) { w.Kind = "error"; w.Set(CheckStatus.Problem, "Windows could not play sound on " + r.Output + ". " + r.OutputError); }
            else if (sent.Count > 0 && !arrived) { w.Kind = "lost"; w.Set(CheckStatus.Warning, "The test tone did not arrive complete in Windows' output. An audio effect or another program may be changing the sound."); }
            else if (r.Gaps > 2) { w.Kind = "gaps"; w.Set(CheckStatus.Warning, "The sound had " + r.Gaps + " gaps on its way through Windows. That is heard as crackling or dropouts."); }
            else w.Set(CheckStatus.Good, sent.Count > 0 ? "The test tones passed through Windows complete and without gaps." : "The sound service is running and has an output.");

            if (r.Output.Length > 0 && r.OutputError.Length == 0 && r.StoppedServices.Count == 0)
            {
                var s = new DiagCheck(Diagnostics.Sound, r.Output) { Id = "sound.output" };
                list.Add(s);
                if (r.OutputFormat.Length > 0) s.Details.Add("Format: " + r.OutputFormat);
                if (!double.IsNaN(r.Volume)) s.Details.Add("Volume " + Percent(r.Volume) + (r.Muted ? ", muted" : ""));
                foreach (var c in r.Channels)
                    s.Details.Add(c.Name + ": " + (c.PickedUp ? "the microphone heard it" : double.IsNaN(c.Picked) ? "not listened for" : "the microphone did not hear it")
                        + (c.Heard == Heard.Clear ? "; you heard it" : c.Heard == Heard.Distorted ? "; you heard it distorted" : c.Heard == Heard.Nothing ? "; you heard nothing" : ""));
                var none = r.Channels.Where(c => c.Heard == Heard.Nothing).Select(c => c.Name).ToList();
                var bad = r.Channels.Where(c => c.Heard == Heard.Distorted).Select(c => c.Name).ToList();
                bool asked = r.Channels.Any(c => c.Heard != Heard.NotAsked);
                if (r.Muted || r.Volume < 0.02) { s.Kind = "muted"; s.Set(CheckStatus.Warning, r.Muted ? "The output is muted." : "The volume is at zero."); }
                else if (none.Count > 0 && none.Count == r.Channels.Count) { s.Kind = "silent"; s.Set(CheckStatus.Problem, "You heard nothing, although Windows " + (arrived ? "did send the sound." : "tried to play it.")); }
                else if (none.Count > 0) { s.Kind = "one"; s.Set(CheckStatus.Problem, "You heard nothing from: " + Diagnostics.Join(none) + "."); }
                else if (bad.Count > 0) { s.Kind = "distorted"; s.Set(CheckStatus.Warning, "Distorted sound from: " + Diagnostics.Join(bad) + "."); }
                else if (asked && r.Channels.All(c => c.Heard == Heard.Clear)) s.Set(CheckStatus.Good, r.Channels.Count == 1 ? "The speaker works." : "Every speaker works.");
                else if (r.Channels.Count > 0 && r.Channels.All(c => c.PickedUp)) s.Set(CheckStatus.Good, "The microphone heard every speaker. Answer below whether it also sounded clean.");
                else s.Set(CheckStatus.Info, "Tell Tweak Bench below what you heard. With headphones the microphone cannot hear the tones, which is normal.");
            }

            var m = new DiagCheck(Diagnostics.Sound, r.Input.Length > 0 ? r.Input : "Microphone") { Id = "sound.microphone" };
            list.Add(m);
            if (r.InputFormat.Length > 0) m.Details.Add("Format: " + r.InputFormat);
            if (!double.IsNaN(r.MicVolume)) m.Details.Add("Input volume " + Percent(r.MicVolume) + (r.MicMuted ? ", muted" : ""));
            if (r.StoppedServices.Count > 0) m.Set(CheckStatus.Skipped, "Not tested, because the sound service is not running.");
            else if (r.MicBlocked) { m.Kind = "blocked"; m.Set(CheckStatus.Warning, "Windows does not let desktop programs use the microphone."); }
            else if (r.Input.Length == 0) m.Set(CheckStatus.Info, "No microphone is connected.");
            else if (r.InputError.Length > 0) { m.Kind = "error"; m.Set(CheckStatus.Problem, "The microphone could not be opened. " + r.InputError); }
            else if (double.IsNaN(r.Voice)) m.Set(CheckStatus.Skipped, "Stopped before the microphone test.");
            else if (r.MicMuted) { m.Kind = "muted"; m.Set(CheckStatus.Warning, "The microphone is muted in Windows."); }
            else if (r.MicSilent) { m.Kind = "silent"; m.Set(CheckStatus.Problem, "The microphone sent complete silence, not even room noise. That usually means a mute switch or key, or a fault."); }
            else if (r.Voice < 0.003 || r.Voice < r.Floor * 2) { m.Kind = "quiet"; m.Set(CheckStatus.Warning, "The microphone works but picked up almost nothing while you were asked to speak."); }
            else if (r.Playback == Heard.Distorted) { m.Kind = "distorted"; m.Set(CheckStatus.Warning, "Your recording sounded distorted."); }
            else m.Set(CheckStatus.Good, "The microphone picked up your voice" + (r.Voice > 0.5 ? ", very loud." : "."));
            return list;
        }

        // ------------------------------------------------------------------ the measurement

        /// <summary>Runs the whole test on this thread (about 10 seconds for stereo). Only called when the person pressed the button.</summary>
        public static AudioResult Run(Action<string, int> progress, CancellationToken ct)
        {
            var r = new AudioResult();
            progress("Checking Windows' sound service and devices", 0);
            foreach (string name in new[] { "AudioEndpointBuilder", "Audiosrv" })
                try { using (var s = new ServiceController(name)) if (s.Status != ServiceControllerStatus.Running) r.StoppedServices.Add(s.DisplayName); } catch (Exception) { }
            if (r.StoppedServices.Count > 0) return r;
            var all = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            r.Outputs = Names(all, 0);
            r.Inputs = Names(all, 1);
            IMMDevice output = Default(all, 0), input = Default(all, 1);
            if (output != null) { r.Output = Name(output); Volume(output, out r.Volume, out r.Muted); }
            if (input != null) { r.Input = Name(input); Volume(input, out r.MicVolume, out r.MicMuted); }

            Capture mic = null;
            try
            {
                if (input != null)
                {
                    try { mic = new Capture(input, false); r.InputFormat = mic.Format.Text; mic.Start(); }
                    catch (Exception ex) { if ((uint)Marshal.GetHRForException(ex) == 0x80070005) r.MicBlocked = true; else r.InputError = Explain(ex); mic = null; }
                }
                if (output != null)
                {
                    try { Tones(r, output, mic, progress, ct); }
                    catch (Exception ex) { r.OutputError = Explain(ex); }
                }
                if (mic != null && !ct.IsCancellationRequested)
                {
                    try
                    {
                        mic.Drain();
                        int quietFrom = mic.Samples.Count;
                        Wait(mic, 0.6, ct);
                        int from = mic.Samples.Count;
                        r.Floor = Loudest(mic.Mono, quietFrom, from - quietFrom, mic.Format.Rate);
                        for (int s = 0; s < SpeakSeconds && !ct.IsCancellationRequested; s++)
                        {
                            progress("Say something now, for example count to ten (" + ((int)SpeakSeconds - s) + ")", 70 + s * 7);
                            Wait(mic, 1, ct);
                        }
                        var all2 = mic.Mono;
                        r.Voice = Loudest(all2, from, all2.Length - from, mic.Format.Rate);
                        r.MicSilent = all2.All(v => v == 0);
                        r.Recording = all2.Skip(from).ToArray();
                        r.RecordingRate = mic.Format.Rate;
                    }
                    catch (Exception ex) { r.InputError = Explain(ex); }
                }
            }
            finally { if (mic != null) mic.Dispose(); }
            r.Stopped = ct.IsCancellationRequested;
            if (r.Stopped) r.Voice = double.NaN;
            return r;
        }

        /// <summary>Plays one tone on every channel in turn while recording Windows' own output and, when there is one, the microphone.</summary>
        static void Tones(AudioResult r, IMMDevice output, Capture mic, Action<string, int> progress, CancellationToken ct)
        {
            Capture loop = null;
            try { loop = new Capture(output, true); } catch (Exception) { }    // some drivers offer no loopback: the rest still works
            using (loop)
            using (var play = new Player(output))
            {
                r.OutputFormat = play.Format.Text;
                var names = ChannelNames(play.Format.Channels);
                if (loop != null) loop.Start();
                if (mic != null) Wait(mic, 0.6, ct);
                var quiet = mic == null ? new float[0] : mic.Mono;
                play.Start();
                for (int c = 0; c < names.Length && !ct.IsCancellationRequested; c++)
                {
                    // Different pitches, so an echo of the last tone is not taken for this one. A subwoofer needs a low one.
                    var ch = new AudioChannel { Name = names[c], Frequency = names[c] == "Subwoofer" ? 60 : 440 + c * 130 };
                    progress("Playing a tone: " + ch.Name.ToLowerInvariant(), 5 + c * 60 / names.Length);
                    int loopFrom = loop == null ? 0 : loop.Samples.Count, micFrom = mic == null ? 0 : mic.Samples.Count, gaps = loop == null ? 0 : loop.Gaps;
                    play.Tone(c, ch.Frequency, ToneSeconds, Level, () => { if (loop != null) loop.Drain(); if (mic != null) mic.Drain(); }, ct);
                    if (loop != null)
                    {
                        var s = loop.Mono;
                        // The middle of the tone, away from its soft start and end. Mono is the average, so one channel counts for its share.
                        ch.Sent = ToneLevel(s, loopFrom + (s.Length - loopFrom) / 4, (s.Length - loopFrom) / 2, ch.Frequency, loop.Format.Rate) * loop.Format.Channels;
                        r.Gaps += loop.Gaps - gaps;
                    }
                    if (mic != null)
                    {
                        var s = mic.Mono;
                        ch.Picked = ToneLevel(s, micFrom + (s.Length - micFrom) / 4, (s.Length - micFrom) / 2, ch.Frequency, mic.Format.Rate);
                        ch.Quiet = ToneLevel(quiet, quiet.Length / 5, quiet.Length * 4 / 5, ch.Frequency, mic.Format.Rate);
                    }
                    r.Channels.Add(ch);
                }
            }
        }

        /// <summary>Plays one speaker's tone again, or the person's recording.</summary>
        public static void PlayChannel(int channel, double frequency, CancellationToken ct)
        {
            using (var p = new Player(Default((IMMDeviceEnumerator)new MMDeviceEnumerator(), 0))) { p.Start(); p.Tone(channel, frequency, ToneSeconds, Level, () => { }, ct); }
        }

        public static void PlayRecording(float[] samples, int rate, CancellationToken ct)
        {
            using (var p = new Player(Default((IMMDeviceEnumerator)new MMDeviceEnumerator(), 0))) { p.Start(); p.Recording(samples, rate, ct); }
        }

        static void Wait(Capture c, double seconds, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested) { Thread.Sleep(20); c.Drain(); }
        }

        static string Explain(Exception ex)
        {
            switch (unchecked((uint)Marshal.GetHRForException(ex)))
            {
                case 0x8889000A: return "Another program is using it on its own (exclusive mode).";
                case 0x88890004: return "It was disconnected or its settings changed during the test.";
                case 0x88890008: return "Its format is not supported.";
                default: return ex.Message;
            }
        }

        static string Name(IMMDevice d)
        {
            try
            {
                IPropertyStore store;
                Check(d.OpenPropertyStore(0, out store));
                var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
                PropVariant v;
                Check(store.GetValue(ref key, out v));
                try { return v.Type == 31 ? Marshal.PtrToStringUni(v.Pointer) ?? "Sound device" : "Sound device"; } finally { PropVariantClear(ref v); }
            }
            catch (Exception) { return "Sound device"; }
        }

        static List<string> Names(IMMDeviceEnumerator all, int flow)
        {
            var list = new List<string>();
            try
            {
                IMMDeviceCollection c; int n;
                Check(all.EnumAudioEndpoints(flow, 1, out c));
                Check(c.GetCount(out n));
                for (int i = 0; i < n; i++) { IMMDevice d; if (c.Item(i, out d) == 0) list.Add(Name(d)); }
            }
            catch (Exception) { }
            return list;
        }

        static IMMDevice Default(IMMDeviceEnumerator all, int flow) { IMMDevice d; return all.GetDefaultAudioEndpoint(flow, 0, out d) == 0 ? d : null; }

        static void Volume(IMMDevice d, out double level, out bool muted)
        {
            level = double.NaN; muted = false;
            try
            {
                object o; Guid id = typeof(IAudioEndpointVolume).GUID;
                Check(d.Activate(ref id, 23, IntPtr.Zero, out o));
                var v = (IAudioEndpointVolume)o;
                float f; int m;
                if (v.GetMasterVolumeLevelScalar(out f) == 0) level = f;
                if (v.GetMute(out m) == 0) muted = m != 0;
            }
            catch (Exception) { }
        }

        static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        // ------------------------------------------------------------------ streams

        /// <summary>The shared format Windows mixes in, and how to read and write its samples.</summary>
        sealed class Format
        {
            public readonly IntPtr Pointer;
            public readonly int Channels, Rate, Block, Bits;
            public readonly bool Float;
            public Format(IntPtr p)
            {
                Pointer = p;
                int tag = (ushort)Marshal.ReadInt16(p, 0);
                Channels = Marshal.ReadInt16(p, 2); Rate = Marshal.ReadInt32(p, 4); Block = Marshal.ReadInt16(p, 12); Bits = Marshal.ReadInt16(p, 14);
                // Extensible formats keep the real tag in the first bytes of their sub-format.
                if (tag == 0xFFFE) tag = Marshal.ReadInt16(p, 24);
                Float = tag == 3;
                if (!(Float && Bits == 32) && !(tag == 1 && (Bits == 16 || Bits == 24 || Bits == 32))) throw new NotSupportedException("Its format is not supported.");
            }
            public string Text { get { return Channels + (Channels == 1 ? " channel, " : " channels, ") + (Rate / 1000.0).ToString("0.#", CultureInfo.CurrentCulture) + " kHz"; } }

            public float Read(byte[] b, int at)
            {
                if (Float) return BitConverter.ToSingle(b, at);
                if (Bits == 16) return BitConverter.ToInt16(b, at) / 32768f;
                if (Bits == 24) return ((b[at] << 8 | b[at + 1] << 16 | b[at + 2] << 24) >> 8) / 8388608f;
                return BitConverter.ToInt32(b, at) / 2147483648f;
            }

            public void Write(byte[] b, int at, double v)
            {
                if (Float) { Buffer.BlockCopy(BitConverter.GetBytes((float)v), 0, b, at, 4); return; }
                int bytes = Bits / 8;
                long n = (long)(v * ((1L << (Bits - 1)) - 1));
                for (int i = 0; i < bytes; i++) b[at + i] = (byte)(n >> (8 * i));
            }
        }

        abstract class Stream : IDisposable
        {
            protected IAudioClient Client;
            public Format Format;
            protected Stream(IMMDevice d, int flags)
            {
                object o; Guid id = typeof(IAudioClient).GUID;
                Check(d.Activate(ref id, 23, IntPtr.Zero, out o));
                Client = (IAudioClient)o;
                IntPtr p;
                Check(Client.GetMixFormat(out p));
                try { Format = new Format(p); Check(Client.Initialize(0, flags, 5000000, 0, p, IntPtr.Zero)); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
            protected T Service<T>() { object o; Guid id = typeof(T).GUID; Check(Client.GetService(ref id, out o)); return (T)o; }
            public void Start() { Check(Client.Start()); }
            public void Dispose() { try { Client.Stop(); } catch (Exception) { } Marshal.ReleaseComObject(Client); }
        }

        sealed class Capture : Stream
        {
            readonly IAudioCaptureClient source;
            /// <summary>All channels averaged.</summary>
            public readonly List<float> Samples = new List<float>();
            public int Gaps;
            bool first = true;
            public float[] Mono { get { return Samples.ToArray(); } }

            public Capture(IMMDevice d, bool loopback) : base(d, loopback ? 0x00020000 : 0) { source = Service<IAudioCaptureClient>(); }

            public void Drain()
            {
                int packet;
                Check(source.GetNextPacketSize(out packet));
                while (packet > 0)
                {
                    IntPtr data; int frames, flags; long a, b;
                    Check(source.GetBuffer(out data, out frames, out flags, out a, out b));
                    if ((flags & 1) != 0 && !first) Gaps++;
                    first = false;
                    if ((flags & 2) != 0) for (int i = 0; i < frames; i++) Samples.Add(0);
                    else
                    {
                        var bytes = new byte[frames * Format.Block];
                        Marshal.Copy(data, bytes, 0, bytes.Length);
                        for (int i = 0; i < frames; i++)
                        {
                            float sum = 0;
                            for (int c = 0; c < Format.Channels; c++) sum += Format.Read(bytes, i * Format.Block + c * Format.Bits / 8);
                            Samples.Add(sum / Format.Channels);
                        }
                    }
                    Check(source.ReleaseBuffer(frames));
                    Check(source.GetNextPacketSize(out packet));
                }
            }
        }

        sealed class Player : Stream
        {
            readonly IAudioRenderClient target;
            readonly int size;
            public Player(IMMDevice d) : base(d, 0) { target = Service<IAudioRenderClient>(); Check(Client.GetBufferSize(out size)); }

            /// <summary>Feeds <paramref name="frames"/> frames from <paramref name="value"/>(frame, channel) and returns when they have been played.</summary>
            void Feed(int frames, Func<int, int, double> value, Action tick, CancellationToken ct)
            {
                int at = 0;
                while (at < frames && !ct.IsCancellationRequested)
                {
                    int queued;
                    Check(Client.GetCurrentPadding(out queued));
                    // Keep about 150 ms ahead, so Stop is quick.
                    int n = Math.Min(frames - at, Math.Min(size, Format.Rate * 15 / 100) - queued);
                    if (n > 0)
                    {
                        var bytes = new byte[n * Format.Block];
                        for (int i = 0; i < n; i++) for (int c = 0; c < Format.Channels; c++) Format.Write(bytes, i * Format.Block + c * Format.Bits / 8, value(at + i, c));
                        IntPtr p;
                        Check(target.GetBuffer(n, out p));
                        Marshal.Copy(bytes, 0, p, bytes.Length);
                        Check(target.ReleaseBuffer(n, 0));
                        at += n;
                    }
                    Thread.Sleep(20);
                    tick();
                }
                var rest = Stopwatch.StartNew();
                int left;
                while (Client.GetCurrentPadding(out left) == 0 && left > 0 && rest.ElapsedMilliseconds < 1000) { Thread.Sleep(10); tick(); }
            }

            public void Tone(int channel, double frequency, double seconds, double level, Action tick, CancellationToken ct)
            {
                int frames = (int)(seconds * Format.Rate), fade = Format.Rate / 20;
                Feed(frames, (i, c) => c != channel ? 0 : Math.Sin(2 * Math.PI * frequency * i / Format.Rate) * level * Math.Min(1, Math.Min(i, frames - i) / (double)fade), tick, ct);
            }

            public void Recording(float[] s, int rate, CancellationToken ct)
            {
                // Bring a quiet recording up so it can be judged, at most ten times.
                double peak = s.Length == 0 ? 0 : s.Max(v => Math.Abs(v)), gain = peak <= 0 ? 1 : Math.Min(10, 0.4 / peak);
                Feed((int)((long)s.Length * Format.Rate / rate), (i, c) => c > 1 ? 0 : s[Math.Min(s.Length - 1, (int)((long)i * rate / Format.Rate))] * gain, () => { }, ct);
            }
        }

        // ------------------------------------------------------------------ Windows' audio interfaces (mmdeviceapi.h, audioclient.h, endpointvolume.h)

        [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Format; public int Id; }
        [StructLayout(LayoutKind.Sequential)] struct PropVariant { public short Type, R1, R2, R3; public IntPtr Pointer, Pointer2; }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

        [ComImport, Guid("bcde0395-e52f-467c-8e3d-c4579291692e")] class MMDeviceEnumerator { }

        [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [ComImport, Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int share, int flags, long duration, long period, IntPtr format, IntPtr session);
            [PreserveSig] int GetBufferSize(out int frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out int frames);
            [PreserveSig] int IsFormatSupported(int share, IntPtr format, IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("f294acfc-3146-4483-a7bf-addca7c260e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioRenderClient
        {
            [PreserveSig] int GetBuffer(int frames, out IntPtr data);
            [PreserveSig] int ReleaseBuffer(int frames, int flags);
        }

        [ComImport, Guid("c8adbd64-e71e-48a0-a4de-185c395cd317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long position, out long time);
            [PreserveSig] int ReleaseBuffer(int frames);
            [PreserveSig] int GetNextPacketSize(out int frames);
        }

        [ComImport, Guid("5cdf2c82-841e-4546-9722-0cf74078229a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr n);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr n);
            [PreserveSig] int GetChannelCount(out int count);
            [PreserveSig] int SetMasterVolumeLevel(float level, IntPtr context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr context);
            [PreserveSig] int GetMasterVolumeLevel(out float level);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(int channel, float level, IntPtr context);
            [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, IntPtr context);
            [PreserveSig] int GetChannelVolumeLevel(int channel, out float level);
            [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
            [PreserveSig] int SetMute(int mute, IntPtr context);
            [PreserveSig] int GetMute(out int mute);
        }
    }
}
