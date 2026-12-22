using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TwinCatMcp;
using TwinCatMcp.Com;
using TwinCatMcp.Plc;
using TwinCatMcp.Safety;
using TwinCatMcp.Session;
using TwinCatMcp.Tools;

Cli cli;
try
{
    cli = Cli.Parse(args, Environment.GetEnvironmentVariable);
}
catch (CliException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

if (cli.Help || cli.Version || cli.Detect)
{
    Console.OutputEncoding = new UTF8Encoding(false);
    Console.WriteLine(cli.Help ? Cli.HelpText
        : cli.Version ? ServerInfo.Version
        : DetectReport.Create(TwinCatInstallation.Read(), ComRegistration.FindShells(), cli.ProgId, Environment.ProcessPath!).TrimEnd());
    return 0;
}

// The host gets no arguments: the command line is ours alone.
var builder = Host.CreateApplicationBuilder();

// stdout is reserved for the MCP protocol: all logs go to stderr.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(cli.LogLevel);

builder.Services.AddSingleton(cli);
builder.Services.AddSingleton<StaThread>();
builder.Services.AddSingleton<XaeSession>();
builder.Services.AddSingleton<XaeGateway>();
builder.Services.AddSingleton<ChangeGuard>();
builder.Services.AddSingleton<ChangeRunner>();
builder.Services.AddSingleton<Builder>();
builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = ServerInfo.Name, Version = ServerInfo.Version };
        o.ServerInstructions = ServerInfo.Instructions;
    })
    .WithRequestFilters(f => f.AddCallToolFilter(next => (context, cancellationToken) =>
    {
        // For the log of unexpected errors; flows into the call.
        ErrorLog.Arguments.Value = context.Params?.Arguments;
        return next(context, cancellationToken);
    }))
    .WithStdioServerTransport()
    .WithToolsFromAssembly()
    .WithResourcesFromAssembly();

await builder.Build().RunAsync();
return 0;
