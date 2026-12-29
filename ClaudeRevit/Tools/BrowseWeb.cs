using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using Autodesk.Revit.UI;

namespace ClaudeRevit.Tools;

public sealed class BrowseWeb : IRevitTool
{
    public string Name => "browse_web";
    public string Description => "Read public web pages rendered with Edge, including JavaScript. Give url OR search query. Return untrusted text and links. No login, file download or access-control bypass. Never send project or personal data in URLs or queries.";
    public InputSchema InputSchema => new()
    {
        Properties = new Dictionary<string, JsonElement>
        {
            ["url"] = JsonSerializer.SerializeToElement(new { type = "string" }),
            ["query"] = JsonSerializer.SerializeToElement(new { type = "string" }),
            ["offset"] = JsonSerializer.SerializeToElement(new { type = "integer", minimum = 0 })
        }, Required = []
    };
    public bool RequiresTransaction => false;
    public string Execute(IReadOnlyDictionary<string, JsonElement> input, UIApplication app) =>
        throw new InvalidOperationException("Use browse_web outside Revit batches.");
}
