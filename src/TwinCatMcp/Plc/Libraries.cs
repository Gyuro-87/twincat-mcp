using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TCatSysManagerLib;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

public sealed record LibraryVar(string Name, string? Type, string? Comment);

/// <summary>One element of a library as ProduceLibrarySignatures describes it. Kind: Function, FunctionBlock, Type or VarGlobal.</summary>
public sealed record LibraryElement(
    string Kind, string Name, string? Comment, IReadOnlyList<LibraryVar> Inputs, IReadOnlyList<LibraryVar> Outputs,
    IReadOnlyList<LibraryVar> InOuts, IReadOnlyList<LibraryVar> Constants)
{
    public string? Summary => Comment?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    /// <summary>The element written like a declaration. A function returns through an output with its own name.</summary>
    public string Declaration()
    {
        var text = new StringBuilder();
        foreach (var line in (Comment ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            text.Append("// ").Append(line).Append('\n');
        }

        var result = Kind == "Function" ? Outputs.FirstOrDefault(o => o.Name.Equals(Name, StringComparison.OrdinalIgnoreCase)) : null;
        text.Append(Kind switch
        {
            "Function" => $"FUNCTION {Name}{(result?.Type is { } type ? " : " + type : "")}",
            "FunctionBlock" => $"FUNCTION_BLOCK {Name}",
            "VarGlobal" => $"VAR_GLOBAL {Name}",
            _ => $"TYPE {Name}",
        }).Append('\n');
        Block("VAR_INPUT", Inputs);
        Block("VAR_OUTPUT", Outputs.Where(o => o != result).ToList());
        Block("VAR_IN_OUT", InOuts);
        Block("VAR CONSTANT", Constants);
        return text.ToString();

        void Block(string header, IReadOnlyList<LibraryVar> vars)
        {
            if (vars.Count == 0)
            {
                return;
            }

            text.Append(header).Append('\n');
            foreach (var v in vars)
            {
                var comment = v.Comment?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
                text.Append('\t').Append(v.Name).Append(" : ").Append(v.Type ?? "?").Append(';')
                    .Append(comment is null ? "" : " // " + comment).Append('\n');
            }

            text.Append("END_VAR\n");
        }
    }
}

public sealed record LibrarySignatures(string Name, string? Version, string? Company, IReadOnlyList<LibraryElement> Elements)
{
    public static LibrarySignatures Parse(string xml)
    {
        var root = XElement.Parse(xml);
        return new LibrarySignatures(
            (string?)root.Element("LibraryName") ?? "",
            (string?)root.Element("Version"),
            (string?)root.Element("Distributor"),
            root.Element("TypeSignatures")?.Elements("TypeSignature").Select(Element).ToList() ?? []);

        static LibraryElement Element(XElement e) => new(
            (string?)e.Attribute("type") ?? "",
            (string?)e.Element("Name") ?? "",
            Text(e.Element("Comment")),
            Vars(e, "Inputs", "Input"),
            Vars(e, "Outputs", "Output"),
            Vars(e, "InOuts", "InOut"),
            Vars(e, "Constants", "Constant"));

        static List<LibraryVar> Vars(XElement e, string list, string item) =>
            e.Element(list)?.Elements(item)
                .Select(v => new LibraryVar((string?)v.Element("Name") ?? "", (string?)v.Element("DataType"), Text(v.Element("Comment"))))
                .ToList() ?? [];

        static string? Text(XElement? e) => e is null || string.IsNullOrWhiteSpace(e.Value) ? null : e.Value.Replace("\r", "").Trim();
    }
}

/// <summary>A reference in the library manager. Name is the placeholder name, or the library name of a fixed reference.</summary>
public sealed record LibraryReference(string Name, string? Placeholder, string? Requested, string? Resolved, ITcPlcLibRef Ref)
{
    public override string ToString() => Requested is null || Requested == Resolved ? Resolved ?? $"{Name} (unresolved)" : $"{Requested} -> {Resolved ?? "unresolved"}";
}

public sealed record InstalledLibrary(string Name, string Version, string Company)
{
    public override string ToString() => $"{Name}, {Version} ({Company})";
}

/// <summary>Library manager of the PLC projects. STA thread only.</summary>
public static partial class Libraries
{
    private const string AnyVersion = "*";

    public static PlcProject Project(XaeSession session, string? name)
    {
        var projects = session.PlcProjects();
        if (string.IsNullOrWhiteSpace(name))
        {
            return projects.Count == 1
                ? projects[0]
                : throw new ToolException($"Give plcProject: {string.Join(", ", projects.Select(p => p.Name))}.");
        }

        return projects.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolException($"PLC project '{name}' not found: {string.Join(", ", projects.Select(p => p.Name))}.");
    }

    public static ITcPlcLibraryManager Manager(PlcProject project) =>
        XaeSession.Children(project.Nested).FirstOrDefault(c => c.ItemType == PlcKinds.References) as ITcPlcLibraryManager
        ?? throw new ToolException($"PLC project {project.Name} has no library manager.");

    public static List<LibraryReference> References(PlcProject project)
    {
        var references = new List<LibraryReference>();
        if (XaeSession.Children(project.Nested).FirstOrDefault(c => c.ItemType == PlcKinds.References) is not ITcPlcLibraryManager manager)
        {
            return references;
        }

        foreach (ITcPlcLibRef reference in manager.References)
        {
            references.Add(reference switch
            {
                ITcPlcPlaceholderRef placeholder => new LibraryReference(
                    placeholder.PlaceholderName,
                    placeholder.PlaceholderName,
                    (placeholder as ITcPlcPlaceholderRef2)?.DefaultResolution?.DisplayName,
                    placeholder.EffectiveResolution?.DisplayName,
                    reference),
                ITcPlcLibrary library => new LibraryReference(library.LibraryName, null, null, library.DisplayName, reference),
                _ => new LibraryReference(reference.Name.TrimStart('#'), null, reference.Name, null, reference),
            });
        }

        return references;
    }

    /// <summary>The reference by placeholder name, library name or display name.</summary>
    public static LibraryReference? Find(PlcProject project, string name)
    {
        var all = References(project);
        return all.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(r => r.Resolved is { } d && (d.Equals(name, StringComparison.OrdinalIgnoreCase) || NameOf(d)?.Equals(name, StringComparison.OrdinalIgnoreCase) == true));
    }

    public static LibraryReference Require(PlcProject project, string name) => Find(project, name)
        ?? throw new ToolException(
            $"'{name}' is not referenced by {project.Name}. References: {string.Join(", ", References(project).Select(r => r.Name))}.");

    /// <summary>Installed libraries, newest version of each.</summary>
    public static List<InstalledLibrary> Installed(PlcProject project)
    {
        var installed = new List<InstalledLibrary>();
        foreach (var item in Manager(project).ScanLibraries())
        {
            if (item is ITcPlcLibrary library)
            {
                installed.Add(new InstalledLibrary(library.LibraryName, library.Version, library.Distributor));
            }
        }

        return installed;
    }

    public static LibrarySignatures Signatures(PlcProject project, LibraryReference reference)
    {
        var manager = Manager(project) as ITcPlcLibraryManager2
            ?? throw new ToolException("This XAE cannot describe library contents (ITcPlcLibraryManager2 is missing).");
        return LibrarySignatures.Parse(manager.ProduceLibrarySignatures(reference.Ref));
    }

    /// <summary>Adds a placeholder resolved to the version, like the references of the project template.</summary>
    public static LibraryReference Add(PlcProject project, string name, string? version, string? company)
    {
        if (Find(project, name) is { } existing)
        {
            throw new ToolException($"{existing} is already referenced. This server does not change versions of references. Nothing was changed.");
        }

        var matches = Installed(project).Where(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (company is not null)
        {
            matches = matches.Where(l => l.Company.Equals(company, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var library = matches.Count switch
        {
            1 => matches[0],
            0 => throw new ToolException($"No installed library '{name}'{(company is null ? "" : $" of {company}")}. {Similar(project, name)}Nothing was changed."),
            _ => throw new ToolException($"'{name}' is installed by several companies: {string.Join(", ", matches.Select(m => m.Company))}. Give company."),
        };

        var requested = string.IsNullOrWhiteSpace(version) ? AnyVersion : version.Trim();
        var manager = Manager(project);
        var notInstalled = $"{library.Name}, {requested} ({library.Company}) is not installed; the newest installed version is {library.Version}. Nothing was changed.";
        try
        {
            manager.AddPlaceholder(library.Name, library.Name, requested, library.Company);
        }
        catch (COMException e) when (e.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            if (Find(project, library.Name) is not null)
            {
                manager.RemoveReference(library.Name, null, null);
            }

            throw new ToolException(notInstalled);
        }

        var added = Find(project, library.Name) ?? throw new ToolException($"XAE did not add {library.Name}. Check XAE.");
        if (added.Resolved is null)
        {
            manager.RemoveReference(library.Name, null, null);
            throw new ToolException(notInstalled);
        }

        StoreNamespace((ITcSmTreeItem)manager, library.Name);
        return added;
    }

    /// <summary>
    /// AddPlaceholder leaves out the &lt;Namespace&gt; that the XAE dialog writes (the effective one is the same). It is written with the
    /// namespace XAE reports, so the .plcproj looks as if the library was added in XAE (SPEC_0_2 L4).
    /// </summary>
    private static void StoreNamespace(ITcSmTreeItem references, string placeholder)
    {
        var item = XaeSession.Children(references).FirstOrDefault(c => c.Name.Equals(placeholder, StringComparison.OrdinalIgnoreCase));
        if (item is null || XElement.Parse(item.ProduceXml(false)).Descendants("PlaceholderReference").Elements("Namespace").FirstOrDefault()?.Value is not { Length: > 0 } ns
            || !Regex.IsMatch(ns, @"^[A-Za-z_][A-Za-z0-9_.]*$"))
        {
            return;
        }

        var property = new XElement("VSProperty", new XElement("Name", "Namespace"), new XElement("Value", ns));
        item.ConsumeXml(new XElement("TreeItem", new XElement("VSProperties", property)).ToString(SaveOptions.DisableFormatting));
    }

    public static void Remove(PlcProject project, LibraryReference reference)
    {
        var manager = Manager(project);
        if (reference.Placeholder is not null)
        {
            manager.RemoveReference(reference.Placeholder, null, null);
        }
        else if (reference.Ref is ITcPlcLibrary library)
        {
            manager.RemoveReference(library.LibraryName, library.Version, library.Distributor);
        }
        else
        {
            manager.RemoveReference(reference.Name, null, null);
        }

        if (Find(project, reference.Name) is not null)
        {
            throw new ToolException($"XAE did not remove {reference.Name}. Check XAE.");
        }
    }

    /// <summary>"Tc2_Standard" from "Tc2_Standard, 3.4.7.0 (Beckhoff Automation GmbH)".</summary>
    public static string? NameOf(string display) => Display().Match(display) is { Success: true } m ? m.Groups["name"].Value : null;

    private static string Similar(PlcProject project, string name)
    {
        var similar = Installed(project).Where(l => l.Name.Contains(name, StringComparison.OrdinalIgnoreCase)
            || name.Contains(l.Name, StringComparison.OrdinalIgnoreCase)).Take(10).ToList();
        return similar.Count == 0 ? "Use search_libraries. " : $"Similar: {string.Join(", ", similar.Select(l => l.Name))}. ";
    }

    [GeneratedRegex(@"^(?<name>.+?), (?<version>\S+) \((?<company>.+)\)$")]
    private static partial Regex Display();
}
