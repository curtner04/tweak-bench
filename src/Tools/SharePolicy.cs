using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>Local consent and network conditions for Other PCs. No pairing data is needed for these checks.</summary>
    public static class SharePolicy
    {
        // INetFwPolicy2.CurrentProfileTypes may contain several active profiles. All must be trusted.
        const int Domain = 1, Private = 2, Public = 4;
        const string Unknown = "Windows could not confirm a trusted network and firewall. Check Windows Security and your network settings.";

        public static bool OptedIn(bool sharing, string startupCommand, string exe)
        {
            return sharing && !string.IsNullOrWhiteSpace(exe)
                && string.Equals(startupCommand, ShareAgentControl.Command(exe), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Configuration transfer carries settings but never grants the local sign-in permission.</summary>
        public static bool SavedConsent(string exe)
        {
            try { return OptedIn(AppSettings.Load().Sharing, ShareAgentControl.StartupCommand(), exe); }
            catch (Exception) { return false; }
        }

        internal static string BlockReason(int profiles, Func<int, bool> firewallEnabled)
        {
            if ((profiles & Public) != 0) return "A public network is active. Use only trusted Private or Domain networks for Other PCs.";
            if (profiles == 0 || (profiles & ~(Domain | Private)) != 0) return Unknown;
            try
            {
                if (((profiles & Domain) != 0 && !firewallEnabled(Domain)) || ((profiles & Private) != 0 && !firewallEnabled(Private)))
                    return "Windows Firewall is off for an active network. Check Windows Security before using Other PCs.";
                return null;
            }
            catch (Exception) { return Unknown; }
        }

        /// <summary>Read-only, no subprocess. Never infer Private from an IP address or a failed profile query.</summary>
        public static string BlockReason()
        {
            object policy = null;
            try
            {
                Type type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true);
                policy = Activator.CreateInstance(type);
                int profiles = (int)type.InvokeMember("CurrentProfileTypes", BindingFlags.GetProperty, null, policy, null);
                return BlockReason(profiles, p => (bool)type.InvokeMember("FirewallEnabled", BindingFlags.GetProperty, null, policy, new object[] { p }));
            }
            catch (Exception) { return Unknown; }
            finally { if (policy != null && Marshal.IsComObject(policy)) Marshal.ReleaseComObject(policy); }
        }

        public static void RequireNetwork()
        {
            string reason = BlockReason();
            if (reason != null) throw new ShareException("network", reason);
        }

        // The agent listens on IPv4 only. Pin a checked address so a name cannot resolve differently on connect.
        internal static string LocalAddress(string host, Func<string, IPAddress[]> resolve)
        {
            IPAddress address;
            if (string.IsNullOrWhiteSpace(host)) throw new ShareException("address", "Enter a local PC name or IPv4 address.");
            if (!IPAddress.TryParse(host.Trim(), out address))
                address = resolve(host.Trim()).FirstOrDefault(IsLocalPeer);
            if (!IsLocalPeer(address)) throw new ShareException("address", "Use another PC's local IPv4 address on your trusted network.");
            return address.ToString();
        }

        public static bool IsLocalPeer(IPAddress address)
        {
            return address != null && address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address) && ShareNet.IsLocal(address);
        }

        public static string LocalAddress(string host)
        {
            RequireNetwork();
            string address = LocalAddress(host, Dns.GetHostAddresses);
            RequireNetwork();
            return address;
        }
    }
}
