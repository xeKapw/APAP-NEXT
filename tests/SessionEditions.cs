using System.Runtime.InteropServices;
using Apap.Windows;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void SessionEditions()
    {
        static SessionCompatibility Evaluate(string? edition, int? remote = 0, object? policy = null,
            int build = 26100, Architecture arch = Architecture.X64) =>
            SessionCompatibility.Evaluate(new Version(10, 0, build), arch, edition, policy, remote);

        foreach (string edition in new[] { "Core", "coreN", "CoreCountrySpecific", "CoreSingleLanguage", "Home", "HomeN" })
        {
            Check(Evaluate(edition) is { Ok: true, Experimental: true } &&
                Evaluate(edition, null, build: 19045) is { Ok: true, Experimental: true } &&
                Evaluate(edition, 1).Experimental, $"{edition}: child sessions require a real connection test");
            Check(Evaluate(edition, 1, 1) is { Ok: false, Experimental: false, Reason: "session.system.policy" },
                $"{edition}: explicit policy takes precedence");
        }
        Check(Evaluate("Core", build: 17762).Reason == "session.system.version" && Evaluate("Core", build: 17763).Ok,
            "minimum supported Windows build");
        Check(Evaluate("Core", arch: Architecture.Arm64).Reason == "session.system.arch", "Home requires native x64");
        Check(!Evaluate("CoreConnected").Ok && !Evaluate("HomeBasic").Ok && !Evaluate("Cloud", null).Ok,
            "unknown variants do not inherit the Home exception");
        Check(Evaluate("ProfessionalWorkstation", 1) is { Ok: true, Experimental: false } &&
            Evaluate("Enterprise", null).Ok && !Evaluate("Professional").Ok, "standard client edition checks");
        Check(!Evaluate("Professional", 1, "1").Ok && !Evaluate(null, null).Ok && !Evaluate("Unknown", null).Ok,
            "invalid policy and incomplete system data fail closed");
    }
}
