using ModelContextProtocol;

namespace TwinCatMcp;

/// <summary>An expected error. Its message reaches the model unchanged and says how to continue.</summary>
public class ToolException(string message, Exception? inner = null) : McpException(message, inner);
