# twincat-mcp

MCP server that lets an AI model edit and build TwinCAT 3 PLC projects in the engineer's own XAE session. Counterpart of [codesys-mcp](https://github.com/Gyuro-87/codesys-mcp).

> **Status: in development.** The server can open, read, change and build projects. Documentation and release 0.1.0 follow. Scope: [dev/SPEC_CORE.md](dev/SPEC_CORE.md).

## Requirements

- Windows x64
- TwinCAT 3.1.4024 XAE with TcXaeShell 15.0 (target: 4024.78). 4026 is planned, not verified.
- .NET 10 SDK for building only

## Build

```powershell
dotnet test
dotnet publish src/TwinCatMcp -c Release --self-contained -p:PublishSingleFile=true -o publish
.\publish\twincat-mcp.exe --detect
```

`--detect` lists the installed shells and prints a ready-to-paste MCP configuration. `--help` lists the options.

## License

MIT, see [LICENSE](LICENSE). Parts of the code come from [janwillner/TwincatMCP](https://github.com/janwillner/TwincatMCP); see [dev/ORIGIN.md](dev/ORIGIN.md).
