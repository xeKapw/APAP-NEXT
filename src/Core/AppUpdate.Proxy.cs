using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Apap.Core;

public sealed record UpdateProxy(string Mode, int Port)
{
    public bool Valid => (Mode is "system" or "direct" or "http" or "socks5") && Port is >= 1 and <= 65535;

    internal HttpClient Open()
    {
        if (!Valid) throw new DataError("update.badProxy");
        var handler = new HttpClientHandler { UseProxy = Mode != "direct" };
        if (Mode is "http" or "socks5") handler.Proxy = new WebProxy($"{Mode}://127.0.0.1:{Port}");
        return new HttpClient(handler)
        {
            DefaultRequestHeaders = { { "User-Agent", "APAP-NEXT" } },
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
    }

    internal string Failure(Exception error, string fallback)
    {
        if (Mode is not ("http" or "socks5")) return fallback;
        if (error.GetBaseException() is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            return "update.proxyRefused";
        if (error is HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError })
            return "update.proxyTunnel";
        return "update.proxyFailed";
    }
}

public sealed partial class AppUpdate
{
    private readonly string? _proxyFile;
    private UpdateProxy _proxy = new("system", 7890);

    private static UpdateProxy LoadProxy(string file)
    {
        try
        {
            var proxy = JsonFile.Read<UpdateProxy>(file);
            if (proxy.Valid) return proxy;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new("system", 7890); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DataError)
        {
            // Never silently switch a damaged explicit proxy configuration to a direct connection.
        }
        return new("invalid", 7890);
    }

    public void SetProxy(UpdateProxy proxy)
    {
        if (!proxy.Valid) throw new DataError("update.badProxy");
        lock (_gate)
        {
            if (_state is "checking" or "downloading" or "installing") throw new DataError("update.busy");
            if (_proxyFile != null) JsonFile.Save(_proxyFile, proxy);
            _proxy = proxy;
        }
    }
}
