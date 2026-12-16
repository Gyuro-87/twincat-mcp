using System.Text;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>The steps in XAE that replace a visualization. An interface only so that tests can fail each of them.</summary>
internal interface IVisuTarget
{
    /// <summary>Imports a file under this name. False when XAE did not load it; then no trace of it is left.</summary>
    bool Import(string name, byte[] content);

    /// <summary>Removes the object with this name, or the entry of a failed import, if there is one.</summary>
    void Remove(string name);

    /// <summary>Deletes the visualization that is replaced.</summary>
    void Delete();

    /// <summary>Saves everything.</summary>
    void Save();

    /// <summary>The saved file of the visualization.</summary>
    byte[] Read();
}

/// <summary>
/// Trial import, backup, delete, import, save, compare. Whatever fails after the delete leads to the same restore. The backup
/// is deleted only at the very end; every error after it was made names it.
/// </summary>
internal static class VisuReplacement
{
    /// <summary>Every new content is imported under this name first: an import that fails must not cost the original.</summary>
    public const string TrialName = "VIS_MCP_Trial";

    public static void Run(IVisuTarget target, string path, string content, string trial, Func<byte[], VisuBackup> keep)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        Try(target, path, content, trial);
        var old = target.Read();
        var backup = keep(old);
        string failure;
        Exception? cause = null;
        try
        {
            target.Delete();
            if (target.Import(name, Encode(content)))
            {
                target.Save();
                if (VisuEditor.SameContent(content, Decode(target.Read())))
                {
                    backup.Delete();
                    return;
                }

                failure = $"XAE stored another content than was written for {path}.";
            }
            else
            {
                failure = $"XAE did not load the new content of {path}.";
            }
        }
        catch (Exception e)
        {
            cause = e;
            failure = $"Replacing {path} failed: {e.Message.Trim()}";
        }

        ThrowIfGone(cause);
        var restored = false;
        try
        {
            target.Remove(name);
            if (target.Import(name, old))
            {
                target.Save();
                restored = VisuEditor.SameContent(Decode(old), Decode(target.Read()));
                failure += restored ? "" : " The old content was imported again, but XAE stored it differently.";
            }
            else
            {
                failure += " XAE did not take the old content either: the visualization is missing now.";
            }
        }
        catch (Exception e)
        {
            ThrowIfGone(e);
            failure += $" Putting the old content back failed too: {e.Message.Trim()}";
        }

        throw new ToolException(
            restored
                ? $"{failure} The old content is back in the project. A copy of it was kept: {backup.File}"
                : $"{failure} The old content is in {backup.File}. Ask the user to close XAE, to restore the project files from git, "
                    + $"and to copy this file to {backup.ProjectFile} if the state in git is older.",
            cause);

        // Nothing can be done without XAE. The cause tells the gateway to reset the session.
        void ThrowIfGone(Exception? e)
        {
            if (e is not null && XaeGateway.IsGone(e))
            {
                throw new ToolException(
                    $"XAE ended while {path} was replaced. The outcome is unknown: the visualization may be missing or have the old or the new content. "
                    + $"The old content is in {backup.File}. If {backup.ProjectFile} is missing, it must be copied back there before the project is opened again, "
                    + "otherwise XAE crashes: ask the user. Then call open_project and read the visualization before retrying.", e);
            }
        }
    }

    /// <summary>Until here the original is untouched, so an error needs no backup.</summary>
    private static void Try(IVisuTarget target, string path, string content, string trial)
    {
        target.Remove(TrialName);
        bool loaded;
        try
        {
            loaded = target.Import(TrialName, Encode(trial));
        }
        catch (Exception e) when (!XaeGateway.IsGone(e))
        {
            target.Remove(TrialName); // it would be saved with the next change
            throw;
        }

        if (!loaded)
        {
            var lines = VisuEditor.NamedLines(content);
            throw new ToolException($"XAE cannot load the new content of {path}. Nothing was changed."
                + (lines.Count > 0 ? $" The reason is probably {string.Join(", ", lines)}: XAE imports a Line only with the name Line. Ask the user to rename it in XAE." : ""));
        }

        target.Remove(TrialName);
    }

    /// <summary>XAE needs the byte order mark.</summary>
    internal static byte[] Encode(string content) => Encoding.UTF8.GetBytes(content.StartsWith('﻿') ? content : "﻿" + content);

    internal static string Decode(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
