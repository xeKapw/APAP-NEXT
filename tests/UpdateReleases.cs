using System.Text.Json;
using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void UpdateReleases()
    {
        Check(new[] { "system", "direct", "http", "socks5" }.All(mode =>
            new UpdateProxy(mode, 1).Valid && new UpdateProxy(mode, 65535).Valid), "update proxy supported modes and port bounds");
        Check(!new UpdateProxy("http", 0).Valid && !new UpdateProxy("socks5", 65536).Valid &&
            !new UpdateProxy("http://example.com", 7890).Valid, "update proxy rejects invalid ports and arbitrary endpoints");
        using var releases = JsonDocument.Parse("""
            [
              {"draft":true}, {"draft":false,"prerelease":true},
              {"draft":false,"prerelease":true,"tag_name":"alpha-v1.0.11","published_at":"","body":"","assets":[
                {"name":"APAP-NEXT-1.0.11-win-x64.zip","size":201}, {"name":"APAP-NEXT-1.0.11-win-x64.zip.sha256"}]},
              {"draft":false,"prerelease":false,"tag_name":"beta-v1.0.10","published_at":"","body":"","assets":[
                {"name":"APAP-NEXT-1.0.10-win-x64.zip","size":203}, {"name":"APAP-NEXT-1.0.10-win-x64.zip.sha256"}]},
              {"draft":false,"prerelease":false,"tag_name":"obt"},
              {"draft":false,"prerelease":false,"tag_name":"v1.1.0","assets":[{"name":"source.zip"}]},
              {"draft":false,"prerelease":false,"tag_name":"v1.0.9","published_at":"","body":"","assets":[
                {"name":"APAP-NEXT-1.0.9-win-x64.zip","size":100}, {"name":"APAP-NEXT-1.0.9-win-x64.zip.sha256"}]},
              {"draft":false,"prerelease":false,"tag_name":"v1.0.10","published_at":"","body":"notes","assets":[
                {"name":"APAP-NEXT-1.0.10-win-x64.zip","size":200,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}]}
            ]
            """);
        var latest = AppUpdate.SelectRelease(releases.RootElement, new Version(1, 0, 8));
        Check(latest is { Version: "1.0.10", Size: 200, Notes: "notes", Digest.Length: 64 }, "highest numeric Windows release");
        Check(AppUpdate.SelectRelease(releases.RootElement, new Version(1, 0, 10, 0)) == null, "no reinstall or downgrade");
        var preview = AppUpdate.SelectRelease(releases.RootElement, new Version(1, 0, 8), true);
        Check(preview is { Preview: true, Version: "1.0.11" } && preview.Url.EndsWith("/alpha-v1.0.11/APAP-NEXT-1.0.11-win-x64.zip"),
            "preview keeps release tag and uses numeric zip name");
        Check(AppUpdate.SelectRelease(releases.RootElement, new Version(1, 0, 11), true) == null, "preview never downgrades");
        using var tied = JsonDocument.Parse(releases.RootElement.GetRawText().Replace("1.0.11", "1.0.10"));
        Check(AppUpdate.SelectRelease(tied.RootElement, new Version(1, 0, 8), true) is { Preview: false, Tag: "v1.0.10" },
            "prefer stable at equal version");
        var same = new Version(1, 0, 10, 0);
        var beta = tied.RootElement[3];
        Check(AppUpdate.SelectRelease(beta, same, true, "alpha")?.Tag == "beta-v1.0.10" &&
            AppUpdate.SelectRelease(beta, same, false, "alpha") == null, "equal number beta upgrade needs preview opt-in");
        Check(AppUpdate.SelectRelease(beta, same, true, "rc") == null && AppUpdate.SelectRelease(beta, same, true, "beta") == null,
            "no rollback or reinstall at equal number");
        using var rc = JsonDocument.Parse(beta.GetRawText().Replace("beta-v", "rc-v"));
        Check(AppUpdate.SelectRelease(rc.RootElement, same, true, "beta")?.Tag == "rc-v1.0.10" &&
            AppUpdate.SelectRelease(tied.RootElement, same, false, "rc")?.Tag == "v1.0.10", "beta to rc to stable");
        Check(AppUpdate.MirrorPrefix(" https://mirror.example/gh ") == "https://mirror.example/gh/",
            "normalize custom mirror subdirectory");
        Check(new[] { "http://mirror.example", "https://localhost", "https://127.0.0.1", "https://user@mirror.example",
            "https://mirror.example/?url=", "https://mirror.example/https://github.com/org/repo", latest!.Url }
            .All(url => AppUpdate.MirrorPrefix(url) == null), "reject invalid prefixes and full asset URLs");
        Check(AppUpdate.ValidRange(new(80, 199, 200), 80, 199, 200), "resume from exact byte offset");
        Check(!AppUpdate.ValidRange(new(0, 199, 200), 80, 199, 200) &&
            !AppUpdate.ValidRange(new(80, 199, 201), 80, 199, 200) &&
            !AppUpdate.ValidRange(new(80, 180, 200), 80, 199, 200) &&
            !AppUpdate.ValidRange(null, 80, 199, 200), "reject incorrect or missing range before appending");
    }
}
