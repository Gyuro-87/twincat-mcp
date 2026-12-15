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
| `src/TwinCatMcp/Tools/CreateTools.cs` | `src/TwinCatMcp.Server/Tools/PouTools.cs` | `CreateChild` parameters and the order Set before Get adopted; tools rewritten |
| `src/TwinCatMcp/Plc/BuildOutput.cs`, `Builder.cs` | `src/TwinCatMcp.Server/Plc/PlcBuildOutput.cs` | Reading the Build pane adopted; parser rewritten |
| `src/TwinCatMcp/Plc/TextEdits.cs` | `src/TwinCatMcp.Server/Plc/StCode.cs` | Idea of unique match and whitespace hint; rewritten |
| `src/TwinCatMcp/Plc/Declarations.cs` | `src/TwinCatMcp.Server/Plc/StDeclaration.cs` | Required header per object type adopted; rewritten, also checks the name |
| `src/TwinCatMcp/Session/XaeSession.cs` (`Create`) | `src/TwinCatMcp.Server/Core/XaeSession.cs`, `Tools/PlcTools.cs` | Templates and call order adopted |
| `tests/TwinCatMcp.Tests/DetectTests.cs` | `tests/TwinCatMcp.Tests/Unit/ComRegistrationTests.cs` | Command line cases adopted |
