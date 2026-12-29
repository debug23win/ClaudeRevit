using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ClaudeRevit.Services;

internal static class PublicWeb
{
    // Keep page-controlled fields out of the trusted tool envelope (user_update, image_id, etc.).
    internal static string Page(string raw, Uri source)
    {
        if (raw.Length > 160000) return ToolResult.Failure("page_size", "Page output exceeded the browser limit.");
        using var doc = JsonDocument.Parse(raw);
        var page = doc.RootElement;
        if (!Allowed(source) || page.ValueKind != JsonValueKind.Object ||
            !page.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
            return ToolResult.Failure("page", "No readable page was returned by Edge.");
        return ToolResult.Complete(JsonSerializer.Serialize(new { url = source.AbsoluteUri, untrusted = true, page }));
    }

    internal static bool Allowed(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("https" or "http") || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.IsLoopback || uri.OriginalString.Length > 8192) return false;
        var host = uri.IdnHost.TrimEnd('.');
        if (IPAddress.TryParse(host, out var ip)) return Public(ip);
        return uri.HostNameType == UriHostNameType.Dns && host.Contains('.') &&
            !new[] { ".local", ".localhost", ".internal", ".home.arpa" }.Any(x => host.EndsWith(x, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool Public(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var a = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return (a[0] & 0xe0) == 0x20 && !(a[0] == 0x20 &&
                (a[1] == 2 || a[1] == 1 && (a[2] < 2 || a[2] == 13 && a[3] == 184)));
        return a[0] is not (0 or 10 or 127) && a[0] < 224 &&
            !(a[0] == 100 && a[1] is >= 64 and <= 127) &&
            !(a[0] == 169 && a[1] == 254) && !(a[0] == 172 && a[1] is >= 16 and <= 31) &&
            !(a[0] == 192 && (a[1] is 0 or 168 || a[1] == 88 && a[2] == 99)) &&
            !(a[0] == 198 && (a[1] is 18 or 19 || a[1] == 51 && a[2] == 100)) &&
            !(a[0] == 203 && a[1] == 0 && a[2] == 113) &&
            !ip.Equals(IPAddress.Parse("168.63.129.16"));
    }
}
