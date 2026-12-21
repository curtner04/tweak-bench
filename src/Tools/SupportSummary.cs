using System;
using System.Globalization;

namespace TweakBench.Tools
{
    /// <summary>Only these fixed fields may enter a support summary. No diagnostics, settings, logs or user text.</summary>
    public static class SupportSummary
    {
        public const string Issues = "https://github.com/curtner04/tweak-bench/issues";

        public static string Create(Version version, int build, bool elevated, bool installed)
        {
            return "Tweak Bench " + version + (installed ? " (installed)" : " (standalone)") +
                Environment.NewLine + "Windows build " + (build > 0 ? build.ToString(CultureInfo.InvariantCulture) : "unknown") +
                Environment.NewLine + (elevated ? "Administrator access" : "Standard access");
        }
    }
}
