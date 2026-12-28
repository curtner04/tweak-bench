using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>Pure policy checks and simulated firewall commands. No network, registry, pairing or process changes.</summary>
    public static class SharePolicyTests
    {
        const string Exe = @"C:\Program Files\Tweak Bench\Tweak Bench.exe";

        public static void Run(T t)
        {
            string command = ShareAgentControl.Command(Exe);
            t.Check(!SharePolicy.OptedIn(false, command, Exe), "stale startup registration cannot grant consent");
            t.Check(!SharePolicy.OptedIn(true, null, Exe), "imported preference alone cannot grant consent");
            t.Check(!SharePolicy.OptedIn(true, command + " /extra", Exe), "mismatched command rejected");
            t.Check(!SharePolicy.OptedIn(true, command, @"D:\Other\Tweak Bench.exe"), "different executable needs confirmation");
            t.Check(!SharePolicy.OptedIn(true, ShareAgentControl.Command(""), ""), "empty path rejected");
            t.Check(SharePolicy.OptedIn(true, command.ToUpperInvariant(), Exe), "existing matching permission survives update");
            DateTime now = DateTime.Now;
            var st = new ShareAgentStatus { UpdatedText = NetMonitorLog.Stamp(now), State = "listening", ExePath = Exe, Version = "1.0" };
            t.Check(st.Current(Exe, "1.0", now), "recent status from this version");
            t.Check(!st.Current(Exe, "1.0", now.AddMinutes(1)), "stale status ignored");
            t.Check(!st.Current(Exe, "1.0", now.AddMinutes(-1)), "future status ignored");
            t.Check(!st.Current(Exe, "2.0", now), "previous version ignored");
            t.Check(!st.Current(@"D:\Other\Tweak Bench.exe", "1.0", now), "other copy ignored");
            st.State = "stopped";
            t.Check(!st.Current(Exe, "1.0", now), "earlier shutdown does not confirm startup");
            st.State = "paused";
            t.Check(st.Current(Exe, "1.0", now), "agent can confirm startup while paused");

            foreach (int mask in new[] { 0, 4, 5, 6, 7, 8, 9, -1, int.MaxValue })
                t.Check(SharePolicy.BlockReason(mask, p => true) != null, "public, mixed or unknown network pauses sharing " + mask);
            foreach (int mask in new[] { 1, 2, 3 })
                t.Check(SharePolicy.BlockReason(mask, p => true) == null, "only Private or Domain active " + mask);
            var checkedProfiles = new List<int>();
            t.Check(SharePolicy.BlockReason(3, p => { checkedProfiles.Add(p); return p == 1; }) != null, "one active firewall off pauses sharing");
            t.Check(checkedProfiles.SequenceEqual(new[] { 1, 2 }), "query each active profile separately");
            t.Check(SharePolicy.BlockReason(2, p => { throw new InvalidOperationException(); }) != null, "failed firewall query pauses sharing");

            var remote = IPAddress.Parse("203.0.113.24");
            var local = IPAddress.Parse("192.168.4.21");
            Func<string, IPAddress[]> never = name => { throw new InvalidOperationException("Unexpected lookup"); };
            t.Equal(local.ToString(), SharePolicy.LocalAddress(local.ToString(), never), "literal stays local without name resolution");
            foreach (string address in new[] { "", " ", "127.0.0.1", "::1", "0.0.0.0", "255.255.255.255", "203.0.113.24" })
                t.Throws<ShareException>(() => SharePolicy.LocalAddress(address, never), "unusable or nonlocal endpoint refused " + address);
            int resolves = 0;
            t.Equal(local.ToString(), SharePolicy.LocalAddress("workstation", name => { resolves++; return new[] { remote, local }; }), "pins a local address for named PCs");
            t.Equal(1, resolves, "one lookup");
            t.Throws<ShareException>(() => SharePolicy.LocalAddress("remote", name => new[] { remote }), "remote-only name declined");

            var sys = new MemorySystem();
            sys.RunHandler = (file, args) => new ProcessResult { ExitCode = args.Contains("add rule") && args.Contains("UDP") ? 1 : 0, Error = "simulated refusal" };
            t.Check(ShareFirewall.Allow(sys, Exe).Contains("simulated refusal"), "report failed UDP rule");
            t.Equal(4, sys.Commands.Count(cmd => cmd.Contains("delete rule")), "both rules rolled back after partial failure");
            t.Check(sys.Commands.Where(cmd => cmd.Contains("delete rule")).All(cmd => cmd.Contains("dir=in") && cmd.Contains("program=\"" + Exe + "\"") && cmd.Contains("localport=47630") && cmd.Contains("protocol=")), "cleanup scoped to the exact application, direction, protocol and port");
            t.Check(sys.Commands.Where(cmd => cmd.Contains("add rule")).All(cmd => cmd.Contains("remoteip=localsubnet profile=private,domain")), "trusted profiles and local subnet");
            var failed = new MemorySystem();
            failed.RunHandler = (file, args) => { if (args.Contains("TCP")) throw new InvalidOperationException("simulated"); return new ProcessResult(); };
            t.Check(!ShareFirewall.Remove(failed, Exe), "cleanup exception reported");
            t.Check(failed.Commands.Any(cmd => cmd.Contains("UDP")), "cleanup tries UDP after TCP exception");
            failed.RunHandler = (file, args) => new ProcessResult { ExitCode = 1, TimedOut = args.Contains("delete rule") };
            t.Check(!ShareFirewall.Remove(failed, Exe), "cleanup timeout reported");
            failed.RunHandler = (file, args) => new ProcessResult { ExitCode = args.Contains("delete rule") ? 1 : 0 };
            t.Check(!ShareFirewall.Remove(failed, Exe), "rule still present after failure reported");
            failed.RunHandler = (file, args) => new ProcessResult { ExitCode = 1 };
            t.Check(ShareFirewall.Remove(failed, Exe), "already absent rules accepted");
            var blank = new MemorySystem();
            t.Check(!ShareFirewall.Remove(blank, "") && blank.Commands.Count == 0, "no broad deletion with blank executable");
        }
    }
}
