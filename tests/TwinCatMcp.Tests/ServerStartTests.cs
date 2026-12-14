using ModelContextProtocol.Client;

namespace TwinCatMcp.Tests;

/// <summary>Starts the real executable and speaks MCP over stdio. Needs no TwinCAT.</summary>
public sealed class ServerStartTests
{
    [Fact]
    public async Task Server_answers_initialize_over_stdio()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var transport = new StdioClientTransport(new()
        {
            Name = "test",
            Command = Path.Combine(AppContext.BaseDirectory, "twincat-mcp.exe"),
            Arguments = ["--debug"],
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        Assert.Equal("twincat-mcp", client.ServerInfo!.Name);
        Assert.Equal(ServerInfo.Version, client.ServerInfo!.Version);
        Assert.Equal(ServerInfo.Instructions, client.ServerInstructions);
    }
}
