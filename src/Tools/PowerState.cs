using System;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

namespace TweakBench.Tools
{
    /// <summary>
    /// Where the PC's power comes from right now: charger or battery, whether the battery is draining while plugged in (a charger that
    /// cannot keep up), and Windows' power mode. Read-only, no administrator rights.
    /// </summary>
    public sealed class PowerState
    {
        public bool HasBattery;
        /// <summary>True on mains power, false on battery, null when Windows does not know.</summary>
        public bool? PluggedIn;
        /// <summary>Battery charge in percent, or -1.</summary>
        public int Percent = -1;
        /// <summary>How fast the battery is draining (mW), 0 = it is not, -1 = the battery does not say.</summary>
        public long DrainMw = -1;
        /// <summary>Windows' power mode for the current power source, or null when it cannot be read.</summary>
        public Guid? Mode;

        [StructLayout(LayoutKind.Sequential)]
        struct SystemPowerStatus { public byte AcLine, BatteryFlag, BatteryPercent, SystemStatusFlag; public int LifeTime, FullLifeTime; }

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemPowerStatus(out SystemPowerStatus s);

        /// <summary>Reads everything; never throws (missing parts stay unknown). The drain is only read when <paramref name="drain"/> is set (slower).</summary>
        public static PowerState Read(bool drain = true)
        {
            var p = new PowerState();
            try
            {
                SystemPowerStatus s;
                if (GetSystemPowerStatus(out s))
                {
                    p.PluggedIn = s.AcLine == 1 ? true : s.AcLine == 0 ? false : (bool?)null;
                    // Flag 128 = no battery, 255 = unknown.
                    p.HasBattery = s.BatteryFlag != 255 && (s.BatteryFlag & 128) == 0;
                    if (p.HasBattery && s.BatteryPercent <= 100) p.Percent = s.BatteryPercent;
                }
            }
            catch (Exception) { }
            p.Mode = PowerMode.Current(p.PluggedIn != false);
            if (drain && p.HasBattery)
            {
                try
                {
                    using (var q = new ManagementObjectSearcher(@"root\wmi", "SELECT Discharging, DischargeRate FROM BatteryStatus"))
                        foreach (ManagementObject m in q.Get())
                            using (m)
                            {
                                bool on = Convert.ToBoolean(m["Discharging"]);
                                long rate = Convert.ToInt64(m["DischargeRate"]);
                                // Some batteries report 0x80000000 for "unknown".
                                if (rate < 0 || rate > 1000000) continue;
                                p.DrainMw = Math.Max(p.DrainMw, on ? rate : 0);
                            }
                }
                catch (Exception) { }
            }
            return p;
        }

        /// <summary>"Plugged in, battery at 98%, power mode Balanced", or null when there is nothing to say.</summary>
        public string Line()
        {
            string s = !HasBattery ? "" : PluggedIn == true ? "Plugged in" : PluggedIn == false ? "On battery power" : "";
            if (HasBattery && Percent >= 0) s += (s.Length > 0 ? ", battery at " : "Battery at ") + Percent + "%";
            if (Mode.HasValue) s += (s.Length > 0 ? ", power mode " : "Power mode ") + PowerMode.Name(Mode.Value);
            return s.Length == 0 ? null : s;
        }
    }

    /// <summary>
    /// Windows' power mode (Settings > System > Power): Best power efficiency, Balanced or Best performance. Uses the documented Windows 11
    /// functions for the plugged-in and battery settings, and the older overlay functions where those do not exist.
    /// </summary>
    public static class PowerMode
    {
        public static readonly Guid Balanced = Guid.Empty;
        public static readonly Guid BestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
        public static readonly Guid BestEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        static readonly Guid BetterPerformance = new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f");

        [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
        [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);
        [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);
        [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid mode);
        [DllImport("powrprof.dll")] static extern uint PowerGetEffectiveOverlayScheme(out Guid mode);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid mode);

        public static string Name(Guid mode)
        {
            return mode == BestPerformance ? "Best performance" : mode == BestEfficiency ? "Best power efficiency" : mode == BetterPerformance ? "Better performance" : mode == Balanced ? "Balanced" : "Custom";
        }

        public static Guid? Current(bool pluggedIn)
        {
            Guid g;
            try { if ((pluggedIn ? PowerGetUserConfiguredACPowerMode(out g) : PowerGetUserConfiguredDCPowerMode(out g)) == 0) return g; }
            catch (Exception) { }
            try { if (PowerGetEffectiveOverlayScheme(out g) == 0) return g; }
            catch (Exception) { }
            return null;
        }

        /// <summary>Sets the mode for the given power source and reads it back. Returns null when it worked, or what went wrong.</summary>
        public static string Set(Guid mode, bool pluggedIn)
        {
            uint code;
            try { code = pluggedIn ? PowerSetUserConfiguredACPowerMode(ref mode) : PowerSetUserConfiguredDCPowerMode(ref mode); }
            catch (EntryPointNotFoundException)
            {
                try { code = PowerSetActiveOverlayScheme(mode); } catch (Exception ex) { return ex.Message; }
            }
            catch (Exception ex) { return ex.Message; }
            if (code != 0) return "Windows refused (error " + code + ").";
            var now = Current(pluggedIn);
            return now == mode ? null : "Windows kept the power mode at " + (now.HasValue ? Name(now.Value) : "its old setting") + ". The current power plan may not allow it.";
        }
    }
}
