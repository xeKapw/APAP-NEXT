namespace Apap.Core;

// Legacy subjects (farm/...) and cycle names (ap....) keep their original keys.
internal static class ProgressKeys
{
    public static string Store(string profile, string name) => profile.Length == 0 ? name : $"@{profile}/{name}";

    public static string? Read(string profile, string key)
    {
        if (profile.Length == 0) return key.StartsWith('@') ? null : key;
        string prefix = Store(profile, "");
        return key.StartsWith(prefix, StringComparison.Ordinal) ? key[prefix.Length..] : null;
    }
}
