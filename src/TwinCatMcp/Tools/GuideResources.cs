using System.ComponentModel;
using ModelContextProtocol.Server;

namespace TwinCatMcp.Tools;

/// <summary>Short guides for the model, compiled into the server from Resources/*.md.</summary>
[McpServerResourceType]
public sealed class GuideResources
{
    [McpServerResource(UriTemplate = "twincat://guide/st-dialect", Name = "st-dialect", MimeType = "text/markdown")]
    [Description("TwinCAT 3 ST facts that models often get wrong, and frequent compiler messages with their usual cause.")]
    public static string StDialect() => Read("st-dialect.md");

    [McpServerResource(UriTemplate = "twincat://guide/workflow", Name = "workflow", MimeType = "text/markdown")]
    [Description("Which tool for which change, the build loop, and what to do when XAE blocks.")]
    public static string Workflow() => Read("workflow.md");

    internal static string Read(string name)
    {
        using var stream = typeof(GuideResources).Assembly.GetManifestResourceStream($"TwinCatMcp.Resources.{name}")
            ?? throw new InvalidOperationException($"Resource {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
