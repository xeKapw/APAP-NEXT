using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Apap.Core;
using global::Windows.Globalization;
using global::Windows.Media.Ocr;

namespace Apap.Windows;

public static class OcrResources
{
    private static string? Supported(string locale) => locale?.ToUpperInvariant() switch
    {
        "ZH-CN" => "zh-CN",
        "ZH-TW" => "zh-TW",
        _ => null
    };

    public static bool Available(string locale) =>
        (locale == "ja-JP" || Supported(locale) != null) && CreateEngine(locale) is not null;

    internal static OcrEngine? CreateEngine(string locale)
    {
        try
        {
            if (!Language.IsWellFormed(locale)) return null;
            var engine = OcrEngine.TryCreateFromLanguage(new Language(locale));
            if (engine is null) return null;
            // Windows can expand the script subtag or fall back to another recognizer.
            string actual = engine.RecognizerLanguage.LanguageTag.ToUpperInvariant();
            return Supported(locale) switch
            {
                "zh-CN" when actual is not ("ZH-CN" or "ZH-HANS-CN" or "ZH-HANS") => null,
                "zh-TW" when actual is not ("ZH-TW" or "ZH-HANT-TW" or "ZH-HANT") => null,
                _ when locale == "ja-JP" && actual is not ("JA" or "JA-JP" or "JA-JPAN" or "JA-JPAN-JP") => null,
                _ => engine
            };
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or NotSupportedException
            or UnauthorizedAccessException or FileNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <returns>True only when Windows requests a restart.</returns>
    public static async Task<bool> InstallAsync(string locale)
    {
        string tag = Supported(locale) ?? throw new DataError("ocr.installFailed");
        if (Available(tag)) return false;

        // One consent prompt for both capabilities. Only the canonical allowlisted tag enters the command.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = true,
            Verb = "runas",
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", $$"""
                $ErrorActionPreference = 'Stop'
                $dism = [Environment]::SystemDirectory + '\dism.exe'
                $restart = 0
                foreach ($part in 'Basic','OCR') {
                    $capability = '/CapabilityName:Language.' + $part + '~~~{{tag}}~0.0.1.0'
                    & $dism /Online /NoRestart /Add-Capability $capability
                    if ($LASTEXITCODE -eq 3010) { $restart = 3010 }
                    elseif ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                }
                exit $restart
                """ }
        };
        try
        {
            using var process = await Task.Run(() => Process.Start(start)).ConfigureAwait(false)
                ?? throw new DataError("ocr.installFailed");
            await process.WaitForExitAsync().ConfigureAwait(false);
            return unchecked((uint)process.ExitCode) switch
            {
                3010 => true,
                0 => Available(tag) ? false : throw new DataError("ocr.installFailed"),
                1223 or 0x800704C7 => throw new DataError("ocr.cancelled"),
                12002 or 12007 or 12029 or 0x80072EE2 or 0x80072EE7 or 0x80072EFD
                    or 0x8024402C or 0x8024401C or 0x800F0906 => throw new DataError("ocr.network"),
                _ => throw new DataError("ocr.installFailed", new Win32Exception(process.ExitCode))
            };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new DataError("ocr.cancelled", ex);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            throw new DataError("ocr.installFailed", ex);
        }
    }

}
