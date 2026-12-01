using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;

namespace TweakBench.Tools
{
    /// <summary>The network adapter's driver and the advanced settings that matter for drops, read from the registry (read-only, no admin needed).</summary>
    public sealed class AdapterSettings
    {
        public string Description = "", DriverVersion = "", DriverProvider = "";
        public DateTime DriverDate = DateTime.MinValue;
        /// <summary>Energy-Efficient Ethernet and its vendor variants that are switched on, by their display names ("Energy-Efficient Ethernet", "Green Ethernet"...).</summary>
        public List<string> PowerSavingOn = new List<string>();
        /// <summary>True when Windows may turn the adapter off to save power (Device Manager's Power Management tab), false when not, null = unknown.</summary>
        public bool? WindowsMayTurnOff;
        /// <summary>The adapter's link speed setting ("Auto Negotiation", "100 Mbps Full Duplex"...), "" = unknown.</summary>
        public string SpeedDuplex = "";

        public bool DriverIsOld(DateTime now) { return DriverDate != DateTime.MinValue && (now - DriverDate).TotalDays > 2 * 365; }
        public bool InboxDriver { get { return DriverProvider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase); } }

        const string ClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

        /// <summary>The settings of the adapter with this interface id ("{GUID}"), or null when it cannot be found.</summary>
        public static AdapterSettings Read(string adapterId)
        {
            if (string.IsNullOrEmpty(adapterId)) return null;
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(ClassKey))
                {
                    if (cls == null) return null;
                    foreach (string sub in cls.GetSubKeyNames())
                    {
                        if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                        try
                        {
                            using (var k = cls.OpenSubKey(sub))
                            {
                                if (k == null || !string.Equals(k.GetValue("NetCfgInstanceId") as string, adapterId, StringComparison.OrdinalIgnoreCase)) continue;
                                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                foreach (string n in k.GetValueNames()) { object v = k.GetValue(n); if (v != null) values[n] = Convert.ToString(v, CultureInfo.InvariantCulture); }
                                return FromValues(values, sub2 => EnumName(k, sub2));
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>The display name of a value of an advanced setting (Ndi\Params\&lt;keyword&gt;\Enum), e.g. "Auto Negotiation".</summary>
        static string EnumName(RegistryKey adapter, string keywordAndValue)
        {
            int bar = keywordAndValue.IndexOf('|');
            try
            {
                using (var e = adapter.OpenSubKey(@"Ndi\Params\" + keywordAndValue.Substring(0, bar) + @"\Enum"))
                    return e == null ? null : e.GetValue(keywordAndValue.Substring(bar + 1)) as string;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Settings switched on that save power at the cost of link drops, by their registry keywords (Intel, Realtek, Killer, Marvell).</summary>
        public static readonly Dictionary<string, string> PowerKeywords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "*EEE", "Energy-Efficient Ethernet" },
            { "EEELinkAdvertisement", "Energy-Efficient Ethernet" },
            { "AdvancedEEE", "Advanced EEE" },
            { "EnableGreenEthernet", "Green Ethernet" },
            { "GPPSW", "Green Ethernet" },
            { "PowerSavingMode", "Power Saving Mode" },
            { "EnablePME", "Wake on pattern / power management" },
            { "ULPMode", "Ultra Low Power Mode" },
            { "SipsEnabled", "System Idle Power Saver" },
        };

        /// <summary>Builds the settings from an adapter's registry values (pure; unit-tested). enumName maps "keyword|value" to its display name.</summary>
        public static AdapterSettings FromValues(Dictionary<string, string> v, Func<string, string> enumName = null)
        {
            Func<string, string> get = n => { string s; return v.TryGetValue(n, out s) ? s ?? "" : ""; };
            var a = new AdapterSettings { Description = get("DriverDesc"), DriverVersion = get("DriverVersion"), DriverProvider = get("ProviderName") };
            DateTime d;
            if (DateTime.TryParseExact(get("DriverDate"), new[] { "M-d-yyyy", "MM-dd-yyyy", "M/d/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) a.DriverDate = d;
            foreach (var kv in PowerKeywords)
            {
                if (kv.Key == "EnablePME") continue;   // wake-on-LAN, not a power saver that drops the link
                string s = get(kv.Key);
                int n;
                if (s.Length > 0 && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n != 0 && !a.PowerSavingOn.Contains(kv.Value)) a.PowerSavingOn.Add(kv.Value);
            }
            // PnPCapabilities: 0x10 set (24 is the usual value) = Windows may not turn the device off; absent or 0 = it may.
            string pnp = get("PnPCapabilities");
            int caps;
            if (pnp.Length == 0) a.WindowsMayTurnOff = true;
            else if (int.TryParse(pnp, NumberStyles.Integer, CultureInfo.InvariantCulture, out caps)) a.WindowsMayTurnOff = (caps & 0x10) == 0;
            string speed = get("*SpeedDuplex");
            if (speed.Length > 0) a.SpeedDuplex = (enumName == null ? null : enumName("*SpeedDuplex|" + speed)) ?? (speed == "0" ? "Auto Negotiation" : "fixed (" + speed + ")");
            return a;
        }
    }

    /// <summary>
    /// Guided fixes: turns the findings of Check my network into step-by-step changes for common, well-understood problems, with the steps
    /// for the router or provider gateway it recognised. Offline and pure (unit-tested); nothing is changed by Tweak Bench.
    /// </summary>
    public static class NetFixes
    {
        /// <summary>The makes it has specific steps for, recognised from the gateway reader.</summary>
        public enum Make { Unknown, Att, Xfinity, Verizon, Spectrum, Deco, TpLink, Netgear, Eero, Asus, Google, Linksys }

        public static Make MakeOf(GatewayInfo g)
        {
            if (g == null) return Make.Unknown;
            if (g.Reader == "att") return Make.Att;
            string t = (g.Brand + " " + g.Title + " " + g.Server + " " + g.Manufacturer + " " + g.Model).ToLowerInvariant();
            if (t.Contains("deco")) return Make.Deco;
            if (t.Contains("xfinity") || t.Contains("technicolor")) return Make.Xfinity;
            if (t.Contains("verizon") || t.Contains("fios")) return Make.Verizon;
            if (t.Contains("spectrum") || t.Contains("sagemcom")) return Make.Spectrum;
            if (t.Contains("tp-link")) return Make.TpLink;
            if (t.Contains("netgear") || t.Contains("orbi") || t.Contains("nighthawk")) return Make.Netgear;
            if (t.Contains("eero")) return Make.Eero;
            if (t.Contains("asus")) return Make.Asus;
            if (t.Contains("google") || t.Contains("nest wifi")) return Make.Google;
            if (t.Contains("linksys") || t.Contains("velop")) return Make.Linksys;
            return Make.Unknown;
        }

        public static string MakeName(Make m)
        {
            switch (m)
            {
                case Make.Att: return "AT&T gateway";
                case Make.Xfinity: return "Xfinity gateway";
                case Make.Verizon: return "Verizon router";
                case Make.Spectrum: return "Spectrum router";
                case Make.Deco: return "TP-Link Deco";
                case Make.TpLink: return "TP-Link router";
                case Make.Netgear: return "Netgear router";
                case Make.Eero: return "eero";
                case Make.Asus: return "ASUS router";
                case Make.Google: return "Google/Nest Wifi";
                case Make.Linksys: return "Linksys router";
                default: return "";
            }
        }

        /// <summary>Your own router (the PC's gateway) and the provider's gateway behind it, when the check read them.</summary>
        public static void Devices(NetMeasurements m, out GatewayInfo router, out GatewayInfo provider)
        {
            router = provider = null;
            if (m == null || m.Gateways == null) return;
            var gw = m.Path == null ? null : m.Path.Gateway;
            var own = m.Gateways.FirstOrDefault(g => g != null && gw != null && g.Address != null && g.Address.Equals(gw));
            router = own;
            provider = m.Gateways.FirstOrDefault(g => g != null && g != own);
        }

        static DiagCheck Find(List<DiagCheck> checks, string area, string namePrefix)
        {
            return checks.FirstOrDefault(c => c.Area == area && c.Name.StartsWith(namePrefix, StringComparison.Ordinal));
        }

        static bool Bad(DiagCheck c) { return c != null && c.Status <= CheckStatus.Warning; }

        /// <summary>The fixes worth trying, most useful first. Empty when nothing common and fixable was found.</summary>
        public static List<DiagGuide> Suggest(List<DiagCheck> checks, NetMeasurements m, AdapterSettings adapter, DateTime now)
        {
            var list = new List<DiagGuide>();
            if (checks == null || m == null || m.Path == null) return list;
            GatewayInfo router, provider;
            Devices(m, out router, out provider);
            Make own = MakeOf(router), isp = MakeOf(provider);

            var nat = Find(checks, NetworkCheck.RouterArea, "Routers between");
            if (Bad(nat) && nat.Summary.IndexOf("double NAT", StringComparison.OrdinalIgnoreCase) >= 0) list.Add(DoubleNat(nat, own, isp, provider));

            var wifi = Find(checks, NetworkCheck.WifiArea, "Wi-Fi");
            var w = m.Wifi;
            if (m.Path.Wireless && w != null && w.Connected && !w.NeedsLocation && w.Dbm < 0)
            {
                if (w.Dbm < -67) list.Add(WeakWifi(w, own));
                if (w.Band == "2.4 GHz" && (w.OtherBandAvailable || w.Phy.Contains("ac") || w.Phy.Contains("ax") || w.Phy.Contains("be"))) list.Add(UseFiveGhz(w, own, adapter));
                if (w.Band == "2.4 GHz" && w.SameChannel >= 6) list.Add(CrowdedChannel(w, own));
            }

            if (m.Path.Ethernet && m.Path.SpeedBps > 0 && m.Path.SpeedBps <= 100000000) list.Add(SlowCable(m.Path, adapter));

            var linkLost = Find(checks, NetworkCheck.History, "Cable link lost");
            var resets = Find(checks, NetworkCheck.History, "Network adapter resets");
            var wifiDrops = Find(checks, NetworkCheck.History, "Wi-Fi disconnects");
            bool adapterTrouble = (m.Path.Ethernet && Bad(linkLost)) || Bad(resets) || (m.Path.Wireless && wifiDrops != null && (wifiDrops.Status <= CheckStatus.Info && wifiDrops.Status != CheckStatus.Good));
            if (adapterTrouble && adapter != null && (adapter.PowerSavingOn.Count > 0 || adapter.WindowsMayTurnOff == true)) list.Add(PowerSaving(m.Path, adapter));
            if (adapter != null && (adapterTrouble || (Bad(wifi) && m.Path.Wireless)) && (adapter.DriverIsOld(now) || adapter.InboxDriver)) list.Add(Driver(m.Path, adapter, now));

            var dns = Find(checks, NetworkCheck.DnsArea, "Name lookups");
            if (Bad(dns) && m.Dns.Any(d => d.Answered)) list.Add(FasterDns(dns));

            var routerCheck = Find(checks, NetworkCheck.RouterArea, "Router (");
            if (Bad(routerCheck) && !m.Path.Wireless) list.Add(RouterLink(own));

            var internet = Find(checks, NetworkCheck.Internet, "Internet");
            var gatewayBad = checks.Where(c => c.Area == GatewayReader.Area && c.Status <= CheckStatus.Warning).ToList();
            if ((Bad(internet) && !Bad(routerCheck)) || gatewayBad.Count > 0) list.Add(Provider(internet, gatewayBad, isp != Make.Unknown ? isp : own));

            return list.OrderBy(g => g.Impact).ToList();
        }

        // ------------------------------------------------------------------ the guides

        static DiagGuide DoubleNat(DiagCheck nat, Make own, Make isp, GatewayInfo provider)
        {
            var g = new DiagGuide("double-nat", "Remove double NAT", CheckStatus.Warning)
            {
                Why = nat.Summary + " Two routers each track every connection, so either can run out of room when many open at once, and port forwarding, UPnP and game NAT types break. Only one device should route.",
            };
            string gwAddress = provider != null && provider.Address != null ? provider.Address.ToString() : null;
            if (isp == Make.Att)
            {
                g.Variant = "AT&T gateway in IP passthrough";
                g.Steps.Add("Find your own router's internet (WAN) MAC address: in its app or status page, under Internet or WAN. It is often one digit different from the MAC on its label, which is usually the LAN one.");
                g.Steps.Add("Open the AT&T gateway's page (" + (gwAddress ?? "192.168.1.254") + ") > Firewall > IP Passthrough. Sign in with the Device Access Code printed on the gateway's label.");
                g.Steps.Add("Set Allocation Mode to Passthrough and Passthrough Mode to DHCPS-fixed. Under Passthrough Fixed MAC Address, pick your router from the list or type its WAN MAC (not its LAN MAC).");
                g.Steps.Add("Save, then restart your own router (unplug it for 30 seconds) so it asks for the public address.");
                g.Steps.Add("If you use your own router's Wi-Fi, turn the gateway's Wi-Fi off (Home Network > Wi-Fi) so the two networks don't compete.");
                g.Links.Add(new KeyValuePair<string, string>("Open the AT&T gateway", "http://" + (gwAddress ?? "192.168.1.254") + "/cgi-bin/ippass.ha"));
            }
            else if (isp == Make.Xfinity)
            {
                g.Variant = "Xfinity gateway in bridge mode";
                g.Steps.Add("Open http://10.0.0.1 and sign in (the admin password, or the Xfinity app).");
                g.Steps.Add("Gateway > At a Glance > Bridge Mode: Enable. This turns the gateway's own Wi-Fi off, so your router's Wi-Fi takes over.");
                g.Steps.Add("Restart your own router (unplug it for 30 seconds) so it gets the public address.");
                g.Links.Add(new KeyValuePair<string, string>("Open the Xfinity gateway", "http://10.0.0.1"));
            }
            else if (own == Make.Deco || own == Make.Eero || own == Make.Google || own == Make.Netgear || own == Make.Asus || own == Make.Linksys || own == Make.TpLink)
            {
                g.Variant = "Option 1: bridge mode on the provider's gateway. Option 2: access point mode on your " + MakeName(own);
                g.Steps.Add("Best: put the provider's modem or gateway in bridge mode (some call it IP passthrough or modem mode) in its settings page or app. If you can't find it, the provider can switch it for you.");
                g.Steps.Add("Or keep the provider's gateway as the router and switch yours to access point mode: " + ApMode(own) + " You then lose some of your router's features (parental controls, its own QoS).");
            }
            else
            {
                g.Variant = "Any make";
                g.Steps.Add("Best: put the provider's modem or gateway in bridge mode (some call it IP passthrough or modem mode) in its settings page or app. If you can't find it, the provider can switch it for you.");
                g.Steps.Add("Or keep the provider's gateway as the router and switch your own router to access point (AP) or bridge mode in its settings.");
            }
            g.After = "Run Check my network again. Your router's internet address should now be public. The provider's gateway can still appear as hop 2 in passthrough mode, which is fine.";
            return g;
        }

        static string ApMode(Make own)
        {
            switch (own)
            {
                case Make.Deco: return "Deco app > More > Advanced > Operation Mode > Access Point.";
                case Make.TpLink: return "the router's web page > Advanced > System > Operation Mode > Access Point.";
                case Make.Eero: return "eero app > Settings > Network settings > DHCP & NAT > Bridge.";
                case Make.Google: return "Google Home app > Wi-Fi > Settings > Advanced networking > Network mode (where your model offers it).";
                case Make.Netgear: return "the router's web page > Advanced > Advanced Setup > Router / AP Mode > AP Mode.";
                case Make.Asus: return "the router's web page > Administration > Operation Mode > Access Point (AP) mode.";
                case Make.Linksys: return "the router's web page > Connectivity > Internet Settings > Connection type: Bridge mode.";
                default: return "its settings > Operation mode > Access point.";
            }
        }

        static DiagGuide WeakWifi(WifiInfo w, Make own)
        {
            var g = new DiagGuide("weak-wifi", "Get a stronger Wi-Fi signal", w.Dbm < -75 ? CheckStatus.Problem : CheckStatus.Warning)
            {
                Why = "The signal here is " + w.Dbm + " dBm. Below about -67 dBm Wi-Fi slows down, and below -75 dBm drops are expected.",
                Variant = own == Make.Unknown ? "" : "With a " + MakeName(own),
            };
            g.Steps.Add("Move the router, or the PC, so fewer walls and floors are in between. A router high up and near the middle of the home reaches furthest. Keep it away from metal, mirrors, fish tanks and microwaves.");
            if (own == Make.Deco || own == Make.Eero || own == Make.Google || own == Make.Linksys)
                g.Steps.Add("Add a mesh unit or move one closer, about halfway between the main unit and this PC (" + (own == Make.Deco ? "Deco app > + > Add Deco" : own == Make.Eero ? "eero app > + > Add eero device" : "the app's \"add a point\"") + "). Its own Ethernet backhaul to the main unit is even better.");
            else
                g.Steps.Add("Add a mesh point or a Wi-Fi extender halfway between the router and this PC, or replace the router with a mesh system for larger homes.");
            g.Steps.Add("For a desktop PC, a network cable is the most reliable fix. If a cable can't reach, powerline adapters or a mesh unit with an Ethernet port next to the PC work too.");
            g.Steps.Add("A desktop with a Wi-Fi card: make sure its antennas are screwed on and not blocked behind the case. A USB Wi-Fi adapter works better on a short extension cable on top of the desk.");
            g.After = "Run Check my network again from where the PC normally sits. -60 dBm or better is strong.";
            return g;
        }

        static DiagGuide UseFiveGhz(WifiInfo w, Make own, AdapterSettings adapter)
        {
            var g = new DiagGuide("wifi-band", "Use the 5 GHz band", CheckStatus.Info)
            {
                Why = "This PC is on 2.4 GHz" + (w.Channel > 0 ? " (channel " + w.Channel + ")" : "") + ", the slower and more crowded band. " + (w.OtherBandAvailable ? "Your router also offers this network on 5 GHz." : "Your adapter supports 5 GHz."),
            };
            if (own == Make.Deco || own == Make.Eero || own == Make.Google)
            {
                g.Variant = "With a " + MakeName(own) + " (one name for both bands)";
                g.Steps.Add("Your " + MakeName(own) + " picks the band itself. It chooses 2.4 GHz when the 5 GHz signal is weak, so a stronger signal (closer, or a unit nearer to the PC) also moves you to 5 GHz.");
            }
            else
            {
                g.Steps.Add("If the router has a separate 5 GHz network (often the same name with \"5G\" added): click the Wi-Fi icon in the taskbar, connect to it, and tick Connect automatically. Then forget the 2.4 GHz one (Settings > Network & internet > Wi-Fi > Manage known networks) so Windows doesn't switch back.");
            }
            g.Steps.Add("Tell the Wi-Fi adapter to prefer 5 GHz: Device Manager > Network adapters > " + (adapter != null && adapter.Description.Length > 0 ? adapter.Description : "your Wi-Fi adapter") + " > Advanced > Preferred Band (or Band Preference) > Prefer 5GHz. Not every adapter has this setting.");
            g.Links.Add(new KeyValuePair<string, string>("Open Device Manager", "devmgmt"));
            g.After = "5 GHz reaches less far than 2.4 GHz: it suits a PC in the same room as the router or a mesh unit, or the next one. Run Check my network again to compare.";
            return g;
        }

        static DiagGuide CrowdedChannel(WifiInfo w, Make own)
        {
            var g = new DiagGuide("wifi-channel", "Move off a crowded Wi-Fi channel", CheckStatus.Info)
            {
                Why = w.SameChannel + " other networks share channel " + w.Channel + " with yours, so they take turns and interfere.",
            };
            if (own == Make.Deco || own == Make.Eero || own == Make.Google)
            {
                g.Variant = "With a " + MakeName(own);
                g.Steps.Add("Your " + MakeName(own) + " chooses channels by itself and has no manual setting. Restarting it makes it scan and pick again, and using 5 GHz avoids the crowding.");
            }
            else
            {
                g.Steps.Add("Open your router's settings > Wireless (or Wi-Fi) > 2.4 GHz > Channel, and switch it from Auto to 1, 6 or 11, whichever is furthest from the busiest neighbours. Only these three don't overlap.");
                g.Steps.Add("Set the 2.4 GHz channel width to 20 MHz, which suits crowded areas best.");
            }
            g.After = "Run Check my network again and look at the number of networks heard on the same channel.";
            return g;
        }

        static DiagGuide SlowCable(NetPath p, AdapterSettings a)
        {
            var g = new DiagGuide("cable-speed", "Get the cable connection up to full speed", CheckStatus.Warning)
            {
                Why = "The cable link runs at " + p.SpeedText + ". Practically every port today does 1 Gbps or more, so something in the chain is holding it back.",
            };
            g.Steps.Add("Look at the cable's printing: it should say Cat 5e, Cat 6 or better. Replace old Cat 5 cables, flat cables and long runs that have been pinched under furniture or doors.");
            g.Steps.Add("Unplug and firmly re-plug both ends until they click. Try another port on the router and, if there is one, bypass the switch or wall socket in between.");
            if (a != null && a.SpeedDuplex.Length > 0 && !a.SpeedDuplex.StartsWith("Auto", StringComparison.OrdinalIgnoreCase))
                g.Steps.Add("The adapter is set to a fixed speed (" + a.SpeedDuplex + "). In Device Manager > Network adapters > " + a.Description + " > Advanced > Speed & Duplex, choose Auto Negotiation.");
            else
                g.Steps.Add("In Device Manager > Network adapters > " + (a != null && a.Description.Length > 0 ? a.Description : "your network adapter") + " > Advanced, check that Speed & Duplex is Auto Negotiation.");
            g.Links.Add(new KeyValuePair<string, string>("Open Device Manager", "devmgmt"));
            g.After = "The speed shows on the first card of Check my network (This PC's connection).";
            return g;
        }

        static DiagGuide PowerSaving(NetPath p, AdapterSettings a)
        {
            var g = new DiagGuide("adapter-power", "Turn off the adapter's power saving", CheckStatus.Warning)
            {
                Why = (p.Wireless ? "Windows lost the Wi-Fi connection" : "The cable link dropped") + " recently, and the adapter is allowed to save power" + (a.PowerSavingOn.Count > 0 ? " (" + string.Join(", ", a.PowerSavingOn.Distinct()) + " on)" : "") + ". Power saving is a common cause of short link drops" + (a.Description.IndexOf("I225", StringComparison.OrdinalIgnoreCase) >= 0 || a.Description.IndexOf("I226", StringComparison.OrdinalIgnoreCase) >= 0 ? ", and Intel's I225-V and I226-V are known for it" : "") + ".",
                Variant = a.Description,
            };
            g.Steps.Add("Open Device Manager > Network adapters, and double-click " + (a.Description.Length > 0 ? a.Description : "your " + (p.Wireless ? "Wi-Fi" : "network") + " adapter") + ". Changing these settings needs administrator rights.");
            if (a.PowerSavingOn.Count > 0)
                g.Steps.Add("On the Advanced tab, set " + string.Join(", ", a.PowerSavingOn.Distinct()) + " to Disabled (or Off). The connection blinks off for a few seconds when you click OK.");
            if (a.WindowsMayTurnOff == true)
                g.Steps.Add("On the Power Management tab, untick \"Allow the computer to turn off this device to save power\".");
            if (p.Wireless)
                g.Steps.Add("For a laptop: Control Panel > Power Options > Change plan settings > Change advanced power settings > Wireless Adapter Settings > Power Saving Mode: Maximum Performance (plugged in).");
            g.Links.Add(new KeyValuePair<string, string>("Open Device Manager", "devmgmt"));
            g.After = "The drop monitor shows whether drops stop. Use Mark a change… so the drop report compares before and after.";
            return g;
        }

        static DiagGuide Driver(NetPath p, AdapterSettings a, DateTime now)
        {
            string desc = a.Description.Length > 0 ? a.Description : p.Description;
            bool intel = desc.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0;
            bool realtek = desc.IndexOf("Realtek", StringComparison.OrdinalIgnoreCase) >= 0;
            string age = a.DriverDate == DateTime.MinValue ? "" : " from " + a.DriverDate.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
            var g = new DiagGuide("driver", "Update the network driver", CheckStatus.Info)
            {
                Why = "The adapter had trouble recently, and its driver" + (a.InboxDriver ? " is Windows' own basic one" + age : " is" + age + (a.DriverIsOld(now) ? ", over two years old" : "")) + (a.DriverVersion.Length > 0 ? " (version " + a.DriverVersion + ")" : "") + ". Makers fix link drops and disconnects in newer drivers.",
                Variant = desc,
            };
            if (intel)
            {
                g.Steps.Add("Install Intel Driver & Support Assistant, or download the latest Intel " + (p.Wireless ? "Wireless (Wi-Fi)" : "Ethernet") + " driver for " + desc + " from intel.com.");
                g.Links.Add(new KeyValuePair<string, string>("Intel driver support", "https://www.intel.com/content/www/us/en/support/detect.html"));
            }
            else if (realtek)
                g.Steps.Add("Get the latest driver from your motherboard or PC maker's support page (search your model), or Realtek's own download page for " + desc + ".");
            else
                g.Steps.Add("Get the latest driver for " + desc + " from your PC, laptop or motherboard maker's support page (search your model number).");
            g.Steps.Add("Windows Update can also offer one: Settings > Windows Update > Advanced options > Optional updates > Driver updates.");
            g.Steps.Add("Run the installer and restart the PC. The connection drops for a moment during the install.");
            g.After = "Use Mark a change… on the drop monitor so the drop report shows whether the new driver helped.";
            return g;
        }

        static DiagGuide FasterDns(DiagCheck dns)
        {
            var g = new DiagGuide("dns", "Switch to a faster DNS", CheckStatus.Info) { Why = dns.Summary };
            g.Steps.Add("Open Choose DNS… (the Network page) and pick Cloudflare (1.1.1.1), Google (8.8.8.8) or Quad9 (9.9.9.9). Tweak Bench sets it for this PC's connection and can undo it.");
            g.Steps.Add("Or set it once for every device in your router's settings, under Internet / WAN > DNS (some provider gateways don't allow it).");
            g.Links.Add(new KeyValuePair<string, string>("Choose DNS…", "page:network"));
            g.After = "Run Check my network again and compare the DNS answer time.";
            return g;
        }

        static DiagGuide RouterLink(Make own)
        {
            var g = new DiagGuide("router-link", "Fix the cable link to the router", CheckStatus.Warning)
            {
                Why = "Pings to the router over a cable were lost or slow. A cable link to the router should never lose anything.",
            };
            g.Steps.Add("Try another network cable and another port on the router.");
            g.Steps.Add("Restart the router (unplug it for 30 seconds).");
            g.Steps.Add("Update the router's firmware: " + (own == Make.Deco ? "Deco app > More > Update Deco." : own == Make.Eero ? "eero updates itself; check eero app > Settings > Software updates." : own == Make.Netgear ? "Netgear app or web page > Advanced > Administration > Firmware Update." : own == Make.Asus ? "web page > Administration > Firmware Upgrade." : "in its app or web page, usually under Administration or System."));
            g.After = "Run Check my network again.";
            return g;
        }

        static DiagGuide Provider(DiagCheck internet, List<DiagCheck> gatewayBad, Make isp)
        {
            var g = new DiagGuide("provider", "Get your provider to fix the line", CheckStatus.Warning)
            {
                Why = gatewayBad.Count > 0 ? gatewayBad[0].Name + ": " + gatewayBad[0].Summary : internet != null ? internet.Summary : "The trouble starts beyond your router.",
                Variant = isp == Make.Unknown ? "" : MakeName(isp),
            };
            g.Steps.Add("Restart the modem or gateway once (unplug it for 30 seconds), and check that the cable to the wall is tight: a coax screwed on firmly, a fiber cable not bent sharply, a DSL cable without splitters you don't need.");
            g.Steps.Add("Turn on the drop monitor (below) and let it run a day or two, so you have times and durations.");
            if (isp == Make.Att) g.Steps.Add("AT&T: the Smart Home Manager app > Troubleshoot & Resolve runs a line test, or call and ask for a line test and the fiber or DSL signal levels.");
            else if (isp == Make.Xfinity) g.Steps.Add("Xfinity: the Xfinity app > Troubleshoot runs a line check, or ask support for the cable signal levels (downstream power, SNR, upstream power).");
            else g.Steps.Add("Contact the provider and ask for a line test and the signal levels at your address.");
            g.Steps.Add("Give them the drop report: Show drop report, then Copy report. Times, durations and \"the router answered while the internet did not\" make it hard to dismiss.");
            g.Links.Add(new KeyValuePair<string, string>("Copy this report", "copy"));
            return g;
        }

        // ------------------------------------------------------------------ bufferbloat

        /// <summary>Steps to turn on smart queueing, after a bufferbloat test graded C or worse.</summary>
        public static DiagGuide Sqm(double downMbps, double upMbps)
        {
            var g = new DiagGuide("sqm", "Turn on smart queueing (SQM) in the router", CheckStatus.Warning)
            {
                Why = "When the connection is full, the router lets the download or upload queue up in front of everything else, so calls, games and page loads wait behind it. Smart queueing keeps that queue short.",
            };
            string limits = (double.IsNaN(downMbps) || downMbps <= 0 ? "" : "download " + BloatTest.Mbps(downMbps * 0.9)) + (double.IsNaN(upMbps) || upMbps <= 0 ? "" : (double.IsNaN(downMbps) || downMbps <= 0 ? "" : ", ") + "upload " + BloatTest.Mbps(upMbps * 0.9));
            g.Steps.Add("Open your router's app or settings page and turn on the feature for your make. eero: Settings > Network settings > Optimize for Conferencing and Gaming.");
            g.Steps.Add("Netgear: Dynamic QoS (Nighthawk) or QoS (Orbi). ASUS: Adaptive QoS, or QoS type FQ_CoDel or Cake with the bandwidth set. Ubiquiti UniFi: Smart Queues. OpenWrt: install sqm-scripts and choose cake.");
            g.Steps.Add("Google/Nest Wifi, TP-Link Deco and most provider gateways have no SQM: their QoS only prioritises devices, which doesn't fix this.");
            if (limits.Length > 0) g.Steps.Add("Where it asks for speeds, enter about 90% of what this test measured: " + limits + ".");
            g.Steps.Add("If your router has no SQM, a router that does (or an OpenWrt one) placed behind the provider's gateway fixes it, set up like any router of your own.");
            g.After = "Run the bufferbloat test again. Grade A or B is good for calls and games.";
            return g;
        }
    }
}
