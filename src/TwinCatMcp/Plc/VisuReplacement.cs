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

/// <summary>One visualization with its new content. Keep writes the backup of the old one.</summary>
internal sealed record VisuJob(IVisuTarget Target, string Path, string Content, string Trial, Func<byte[], VisuBackup> Keep);

/// <summary>Work that belongs to the same change. Do puts its own steps back when it fails; Undo is called when a later step fails.</summary>
internal sealed record VisuSideWork(Action Do, Action Undo);

/// <summary>
/// Trial import, backup, delete, import, save, compare. Whatever fails after the delete leads to the same restore. The backup
/// is deleted only at the very end; every error after it was made names it.
/// </summary>
internal static class VisuReplacement
{
    /// <summary>Every new content is imported under this name first: an import that fails must not cost the original.</summary>
    public const string TrialName = "VIS_MCP_Trial";

    public static void Run(IVisuTarget target, string path, string content, string trial, Func<byte[], VisuBackup> keep) =>
        RunAll([new VisuJob(target, path, content, trial, keep)], null);

    /// <summary>
    /// Several visualizations as one change, together with other work such as the code of a rename. Every content is tried and
    /// every old file is kept before anything is changed. The backups are deleted when all of it is saved. If a step fails,
    /// the visualizations already replaced and the other work are put back.
    /// </summary>
    public static void RunAll(IReadOnlyList<VisuJob> jobs, VisuSideWork? work)
    {
        foreach (var job in jobs)
        {
            Try(job.Target, job.Path, job.Content, job.Trial);
        }

        var kept = new List<(VisuJob Job, byte[] Old, VisuBackup Backup)>();
        try
        {
            foreach (var job in jobs)
            {
                var old = job.Target.Read();
                kept.Add((job, old, job.Keep(old)));
            }

            work?.Do();
        }
        catch
        {
            // No visualization was touched yet, and the other work puts itself back.
            kept.ForEach(k => k.Backup.Delete());
            throw;
        }

        for (var i = 0; i < kept.Count; i++)
        {
            try
            {
                Swap(kept[i].Job.Target, kept[i].Job.Path, kept[i].Job.Content, kept[i].Old, kept[i].Backup);
            }
            catch (ToolException e) when (jobs.Count > 1 || work is not null)
            {
                throw XaeGateway.IsGone(e) ? Unknown(e) : PutBack(e, i);
            }
        }

        kept.ForEach(k => k.Backup.Delete());

        ToolException Unknown(Exception e) => new(
            $"{e.Message}\nIt was one change of several objects, which is only partly done: {string.Join(", ", jobs.Select(j => j.Path))}{(work is null ? "" : " and code")}. "
            + $"The old content of all visualizations is in {string.Join(", ", kept.Select(k => k.Backup.File))}. The safest way back is git.", e.InnerException);

        ToolException PutBack(ToolException e, int failed)
        {
            kept.Skip(failed + 1).ToList().ForEach(k => k.Backup.Delete()); // not touched
            var problems = new List<string>();
            try
            {
                foreach (var (job, old, backup) in kept.Take(failed).Reverse())
                {
                    if (Restore(job.Target, NameOf(job.Path), old))
                    {
                        backup.Delete();
                    }
                    else
                    {
                        problems.Add($"{job.Path} has not got its old content back, it is in {backup.File}.");
                    }
                }

                work?.Undo();
            }
            catch (Exception second)
            {
                if (XaeGateway.IsGone(second))
                {
                    return Unknown(new ToolException(e.Message, second));
                }

                problems.Add($"Putting the rest back failed: {second.Message.Trim()}");
            }

            return new ToolException(
                $"{e.Message}\n{(problems.Count == 0 ? "Everything else of this change was put back." : string.Join(" ", problems) + " Compare with git before going on.")}", e);
        }
    }

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static bool Restore(IVisuTarget target, string name, byte[] old)
    {
        target.Remove(name);
        if (!target.Import(name, old))
        {
            return false;
        }

        target.Save();
        return VisuEditor.SameContent(Decode(old), Decode(target.Read()));
    }

    private static void Swap(IVisuTarget target, string path, string content, byte[] old, VisuBackup backup)
    {
        var name = NameOf(path);
        string failure;
        Exception? cause = null;
        try
        {
            target.Delete();
            if (target.Import(name, Encode(content)))
            {
                target.Save();
                var stored = Decode(target.Read());
                if (VisuEditor.SameContent(content, stored))
                {
                    return;
                }

                // What differs, so that a rare case can be told from another (smoke run of 2026-12-19).
                var diff = VisuEditor.Diff(content, stored).Trim();
                failure = $"XAE stored another content than was written for {path}: {(diff.Length > 0 ? diff.Replace("\n", "; ") : "only internal members or the interface differ")}.";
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
