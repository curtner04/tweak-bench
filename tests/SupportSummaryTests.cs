using System;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    public static class SupportSummaryTests
    {
        public static void Run(T t)
        {
            var v = new Version("1.19.0");
            t.Equal(string.Join(Environment.NewLine, "Tweak Bench 1.19.0 (installed)", "Windows build 26100", "Standard access"),
                SupportSummary.Create(v, 26100, false, true), "only version, distribution, OS build and access level are offered to share");
            t.Equal(string.Join(Environment.NewLine, "Tweak Bench 1.19.0 (standalone)", "Windows build unknown", "Administrator access"),
                SupportSummary.Create(v, 0, true, false), "an unavailable build number stays unknown");
        }
    }
}
