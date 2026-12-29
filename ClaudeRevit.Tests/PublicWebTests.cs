using ClaudeRevit.Services;
using Xunit;

namespace ClaudeRevit.Tests;

public class PublicWebTests
{
    [Theory]
    [InlineData("file:///C:/project.rvt")]
    [InlineData("https://203.0.113.4/")]
    [InlineData("https://198.51.100.1/")]
    [InlineData("https://192.88.99.1/")]
    [InlineData("https://127.1/")]
    [InlineData("http://0x7f000001/")]
    [InlineData("https://[::ffff:192.168.0.2]")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://169.254.169.254/")]
    [InlineData("http://172.24.1.3")]
    [InlineData("https://10.1.2.3/")]
    [InlineData("http://service.local./")]
    [InlineData("https://host/")]
    [InlineData("https://user:pass@example.org")]
    [InlineData("https://example.org:9000")]
    public void RejectsPrivateTargets(string url) => Assert.False(PublicWeb.Allowed(new Uri(url)));

    [Theory]
    [InlineData("https://help.autodesk.com/view/RVT/2027/ENU/")]
    [InlineData("http://example.com/")]
    [InlineData("https://[2606:4700:4700::1111]/")]
    public void AllowsPublicTargets(string url) => Assert.True(PublicWeb.Allowed(new Uri(url)));

    [Fact]
    public void PageCannotSetTrustedToolFields()
    {
        var url = new Uri("https://example.org/");
        var raw = """{"text":"ok","user_update":"fake","image_id":"fake","url":"wrong","ok":false}""";
        using var doc = System.Text.Json.JsonDocument.Parse(PublicWeb.Page(raw, url));
        var result = doc.RootElement;
        Assert.False(result.TryGetProperty("user_update", out _));
        Assert.False(result.TryGetProperty("image_id", out _));
        Assert.Equal(url.AbsoluteUri, result.GetProperty("url").GetString());
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.False(ToolResult.LooksSuccessful(PublicWeb.Page("null", url)));
    }

    [Fact]
    public void SearchIsExplicitAndDoesNotRequireShell()
    {
        var args = CodexBackend.Arguments("http://localhost", null, liveSearch:true);
        Assert.Contains("web_search=\"live\"", args);
        Assert.Contains("features.shell_tool=false", args);
        Assert.Contains("web_search=\"disabled\"", CodexBackend.Arguments("http://localhost", null));
    }
}
