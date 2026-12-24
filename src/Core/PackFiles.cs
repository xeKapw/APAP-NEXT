using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Apap.Core;

public sealed record PackManifest(string Id, string Version, string Title, string Author, string Type,
    string Game, string MinHost, string MapId, Dictionary<string, string> Files,
    string Locale = "common", string Description = "", string? MaxHost = null,
    Dictionary<string, int>? StateVersions = null);

public static class PackFiles
{
    private const int MaxFiles = 512;
    private const long MaxBytes = 192L * 1024 * 1024;
    private static readonly HashSet<string> Types = ["route", "map", "visual", "strategy", "playlist"];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "con", "prn", "aux", "nul", "com0", "com1", "com2", "com3", "com4", "com5", "com6",
          "com7", "com8", "com9", "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9" };

    public static bool Supports(string type) => Types.Contains(type);

    public static bool ValidName(string? name) => name is { Length: > 0 and <= 96 }
        && name[0] != '.' && name[^1] != '.' && !Reserved.Contains(name.Split('.')[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static bool ValidPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 200 || !path.Split('/').All(ValidName)) return false;
        return Path.GetExtension(path) is ".json" or ".png" or ".jpg" or ".jpeg";
    }

    public static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);

    public static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    // A three-component package version compares equally to a .NET assembly's trailing zero.
    private static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    public static void Validate(PackManifest spec, string game, Version host, string locale, string? routeLocale = null)
    {
        if (!ValidName(spec.Id) || !ValidName(spec.Version) || !Version.TryParse(spec.Version, out _) ||
            !Supports(spec.Type) || string.IsNullOrWhiteSpace(spec.Title) ||
            string.IsNullOrWhiteSpace(spec.Author) || spec.Files is not { Count: > 0 and < MaxFiles })
            throw new DataError("pack.manifest");
        if (spec.StateVersions is { } versions && (spec.Id != spec.Id.ToLowerInvariant() || versions.Count == 0 ||
            versions.Any(pair => !ValidName(pair.Key) || pair.Key != pair.Key.ToLowerInvariant() || pair.Value <= 0)))
            throw new DataError("pack.stateDeclaration");
        if (spec.Game != game || !Version.TryParse(spec.MinHost, out var min) || Full(min) > Full(host) ||
            (spec.MaxHost != null && (!Version.TryParse(spec.MaxHost, out var max) || Full(host) > Full(max))) ||
            spec.Locale != "common" && spec.Locale != locale &&
                !(routeLocale != null && spec.Locale == routeLocale && spec.Type is "route" or "playlist"))
            throw new DataError("pack.compatibility");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, hash) in spec.Files)
        {
            if (!ValidPath(file) || !names.Add(file) || !IsHash(hash) ||
                string.Equals(file, "manifest.json", StringComparison.OrdinalIgnoreCase))
                throw new DataError("pack.path");
            bool allowed = spec.Type switch
            {
                "route" => file.StartsWith("routes/", StringComparison.Ordinal) && file.EndsWith(".json", StringComparison.Ordinal),
                "map" => file is "atlas.json" or "atlas.png",
                "playlist" => file == "playlist.json" ||
                    (file.StartsWith("routes/", StringComparison.Ordinal) && file.EndsWith(".json", StringComparison.Ordinal)),
                "strategy" => file == "strategy.json",
                "visual" => file.StartsWith("visual/common/", StringComparison.Ordinal)
                    || file.StartsWith($"visual/{locale}/", StringComparison.Ordinal),
                _ => false
            };
            if (!allowed) throw new DataError("pack.type");
        }
        if (spec.Type == "playlist" && !spec.Files.ContainsKey("playlist.json")) throw new DataError("pack.manifest");
        if (spec.Type == "map" && (!spec.Files.ContainsKey("atlas.json") || !spec.Files.ContainsKey("atlas.png")))
            throw new DataError("pack.manifest");
    }

    // A shared subscription must work with every existing profile, including on rollback to an older manifest.
    public static void ValidateState(PackManifest spec, IEnumerable<string> tools, IEnumerable<(string Tool, int Version)> stored)
    {
        if (spec.StateVersions?.Keys.Except(tools, StringComparer.Ordinal).Any() == true)
            throw new DataError("pack.stateDeclaration");
        foreach (var (tool, version) in stored)
            if (version <= 0 || spec.StateVersions?.GetValueOrDefault(tool) != version)
                throw new DataError("pack.stateIncompatible");
    }

    public static int? ReadStateVersion(string toolDirectory)
    {
        string state = Path.Combine(toolDirectory, "state");
        try { NoLink(state); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        if (!Directory.EnumerateFileSystemEntries(state).Any()) return null;
        string marker = Path.Combine(state, "version.json");
        NoLink(marker);
        using var stream = File.OpenRead(marker);
        return JsonSerializer.Deserialize<int>(stream);
    }

    private static void NoLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new DataError("pack.path");
    }

    private static IEnumerable<string> Members(string directory, string prefix = "")
    {
        NoLink(directory);
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        {
            NoLink(path);
            var relative = prefix + Path.GetFileName(path);
            if (Directory.Exists(path))
            {
                if (relative.Length > 180 || !ValidName(Path.GetFileName(path))) throw new DataError("pack.path");
                foreach (var nested in Members(path, relative + "/")) yield return nested;
            }
            else yield return relative;
        }
    }

    private static long CheckSize(string file, long length, long total)
    {
        long limit = file == "manifest.json" ? 512 * 1024 : file.EndsWith(".json", StringComparison.Ordinal)
            ? 12 * 1024 * 1024 : MaxBytes;
        if (length <= 0 || length > limit || total + length > MaxBytes) throw new DataError("pack.size");
        return total + length;
    }

    private static void Extract(string source, string output)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        void Copy(string file, Stream input, long length)
        {
            if (!ValidPath(file) || !names.Add(file)) throw new DataError("pack.path");
            if (names.Count > MaxFiles) throw new DataError("pack.size");
            total = CheckSize(file, length, total);
            string target = Path.Combine(output, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long remaining = length;
            while (remaining > 0)
            {
                int read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read == 0) throw new DataError("pack.size");
                stream.Write(buffer, 0, read);
                remaining -= read;
            }
            if (input.ReadByte() != -1) throw new DataError("pack.size");
        }

        if (Directory.Exists(source))
        {
            foreach (var file in Members(source))
            {
                using var input = File.OpenRead(Path.Combine(source, file));
                Copy(file, input, input.Length);
            }
        }
        else
        {
            using var zip = ZipFile.OpenRead(source);
            if (zip.Entries.Count > MaxFiles * 2) throw new DataError("pack.size");
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/')) continue;
                if (((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000) throw new DataError("pack.path");
                using var input = entry.Open();
                Copy(entry.FullName, input, entry.Length);
            }
        }
    }

    public static PackManifest Check(string directory, string game, Version host, string locale, string? routeLocale = null)
    {
        var names = Members(directory).Take(MaxFiles + 1).ToHashSet(StringComparer.Ordinal);
        if (names.Count > MaxFiles || !names.Remove("manifest.json")) throw new DataError("pack.manifest");
        string manifest = Path.Combine(directory, "manifest.json");
        long total = CheckSize("manifest.json", new FileInfo(manifest).Length, 0);
        var spec = JsonFile.Read<PackManifest>(manifest);
        Validate(spec, game, host, locale, routeLocale);
        if (!names.SetEquals(spec.Files.Keys)) throw new DataError("pack.manifest");
        foreach (var (file, expected) in spec.Files)
        {
            string path = Path.Combine(directory, file);
            total = CheckSize(file, new FileInfo(path).Length, total);
            if (!string.Equals(Digest(path), expected, StringComparison.OrdinalIgnoreCase))
                throw new DataError("pack.digest");
            using var stream = File.OpenRead(path);
            if (file.EndsWith(".json", StringComparison.Ordinal))
            {
                using var json = JsonDocument.Parse(stream, new() { MaxDepth = 48 });
                if (json.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                    throw new DataError("pack.type");
            }
            else
            {
                byte[] header = new byte[8];
                stream.ReadExactly(header);
                bool valid = file.EndsWith(".png", StringComparison.Ordinal)
                    ? header.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                    : header[0] == 255 && header[1] == 216 && header[2] == 255;
                if (!valid) throw new DataError("pack.type");
            }
        }
        return spec;
    }

    public static (PackManifest Spec, string Hash) Install(string source, string library, string game,
        Version host, string locale, Action<PackManifest, string> inspect, string? routeLocale = null)
    {
        string temp = Path.Combine(library, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            Extract(source, temp);
            var spec = Check(temp, game, host, locale, routeLocale);
            inspect(spec, temp);
            JsonFile.Save(Path.Combine(temp, "manifest.json"), spec);
            var hash = Digest(Path.Combine(temp, "manifest.json"));
            string destination = Path.Combine(library, spec.Id, spec.Version);
            if (Directory.Exists(destination))
            {
                Check(destination, game, host, locale, routeLocale);
                if (Digest(Path.Combine(destination, "manifest.json")) != hash)
                    throw new DataError("pack.versionConflict");
            }
            else
            {
                var parent = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                NoLink(parent.FullName);
                Directory.Move(temp, destination);
            }
            return (spec, hash);
        }
        finally
        {
            if (Directory.Exists(temp) && Path.GetDirectoryName(temp) == library &&
                Path.GetFileName(temp).StartsWith(".stage-", StringComparison.Ordinal))
                Directory.Delete(temp, true);
        }
    }

    public static void Archive(string destination, PackManifest spec, Func<string, Stream> read)
    {
        string tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                using (var metadata = zip.CreateEntry("manifest.json").Open())
                    JsonSerializer.Serialize(metadata, spec, JsonFile.Options);
                long total = 0;
                foreach (string file in spec.Files.Keys.Order(StringComparer.Ordinal))
                {
                    using var output = zip.CreateEntry(file).Open();
                    using var input = read(file);
                    total = CheckSize(file, input.Length, total);
                    input.CopyTo(output);
                }
            }
            File.Move(tmp, destination, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
