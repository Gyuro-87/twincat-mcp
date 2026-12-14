# Adopted files

Source: [janwillner/TwincatMCP](https://github.com/janwillner/TwincatMCP), commit `a720889`, MIT, Copyright (c) 2026 Jan Willner. The notice in `LICENSE` stays as long as a substantial part of it is in this repository.

| File here | Source file | Changes |
|---|---|---|
| `src/TwinCatMcp/Com/ComRegistration.cs` | `src/TwinCatMcp.Server/Core/ComRegistration.cs` | `ExecutableFromCommand` adopted; registry lookup rewritten for both views |
| `src/TwinCatMcp/Com/MessageFilter.cs` | `src/TwinCatMcp.Server/Core/MessageFilter.cs` | Retry limit per call, ends when the call is abandoned |
| `src/TwinCatMcp/Com/StaThread.cs` | `src/TwinCatMcp.Server/Core/StaComThread.cs` | Message loop adopted; waiting moved to `XaeGateway` |
| `src/TwinCatMcp/Com/RunningObjectTable.cs` | `src/TwinCatMcp.Server/Core/RunningObjectTable.cs` | Enumeration adopted, moniker parsing rewritten |
| `src/TwinCatMcp/Plc/PlcKinds.cs` | `src/TwinCatMcp.Server/Plc/PlcObjects.cs` | Item type and language numbers adopted |
| `src/TwinCatMcp/Session/XaeSession.cs` | `src/TwinCatMcp.Server/Core/XaeSession.cs` | Rewritten; the check for a loaded solution follows the original |
| `tests/TwinCatMcp.Tests/DetectTests.cs` | `tests/TwinCatMcp.Tests/Unit/ComRegistrationTests.cs` | Command line cases adopted |
