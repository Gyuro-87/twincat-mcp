using System.Xml;
using System.Xml.Linq;

namespace TwinCatMcp.Plc;

/// <summary>A PLCopen XML file as far as the server has to know it: which objects it brings, and into which folders.</summary>
public sealed class PlcOpenXml
{
    private const string Namespace = "http://www.plcopen.org/xml/tc6";

    private readonly XDocument _document;

    private PlcOpenXml(XDocument document, IReadOnlyList<string> objects)
    {
        _document = document;
        Objects = objects;
    }

    /// <summary>Names of the POUs, data types, variable lists and interfaces. They are unique in a PLC project.</summary>
    public IReadOnlyList<string> Objects { get; }

    /// <summary>Programs, function blocks and functions.</summary>
    public int PouCount => _document.Descendants().Count(e => e.Name.LocalName == "pou");

    /// <summary>
    /// Variable lists whose attributes XAE drops without a message, as "GVL_A (qualified_only)": lists with different kinds of
    /// VAR_GLOBAL blocks, exported without the declaration as plain text (PROBES, PLCopen from CODESYS).
    /// </summary>
    public IReadOnlyList<string> LostAttributes => Named(_document, "globalVars")
        .Select(list => (Name: (string?)list.Attribute("name"), Data: DataOf(list)))
        .Where(l => l.Data.ContainsKey("mixedattrsvarlist") && !l.Data.ContainsKey("interfaceasplaintext") && l.Data.ContainsKey("attributes"))
        .Select(l => (l.Name, Attributes: l.Data["attributes"].Descendants()
            .Where(e => e.Name.LocalName == "Attribute").Select(e => (string?)e.Attribute("Name")).OfType<string>().ToList()))
        .Where(l => l.Attributes.Count > 0)
        .Select(l => $"{l.Name} ({string.Join(", ", l.Attributes)})")
        .ToList();

    public static PlcOpenXml Load(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, Settings());
            return Parse(XDocument.Load(reader, LoadOptions.PreserveWhitespace));
        }
        catch (XmlException e)
        {
            throw new ToolException($"{path} is not valid XML: {e.Message}", e);
        }
    }

    internal static PlcOpenXml Parse(XDocument document)
    {
        if (document.Root is not { Name: { LocalName: "project" } name } || !name.NamespaceName.StartsWith(Namespace, StringComparison.Ordinal))
        {
            throw new ToolException("The file is not PLCopen XML (root element 'project' of http://www.plcopen.org/xml/tc6...).");
        }

        // Tasks and library references of an exported project would change more than code.
        if (Named(document, "task").Any())
        {
            throw new ToolException("The file also contains tasks. Only files with code objects are imported.");
        }

        if (Named(document, "data").Any(e => ((string?)e.Attribute("name"))?.EndsWith("/libraries", StringComparison.OrdinalIgnoreCase) == true))
        {
            throw new ToolException("The file also contains library references. Only files with code objects are imported.");
        }

        var objects = document.Descendants()
            .Where(e => e.Name.LocalName is "pou" or "dataType" or "globalVars" or "Interface" or "union")
            .Select(e => (string?)e.Attribute("name"))
            .Concat(Named(document, "ProjectStructure").Descendants()
                .Where(e => e.Name.LocalName == "Object" && e.Parent!.Name.LocalName != "Object") // members are objects below an object
                .Select(e => (string?)e.Attribute("Name")))
            .OfType<string>()
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return objects.Count > 0
            ? new PlcOpenXml(document, objects)
            : throw new ToolException("The file contains no POU, data type, variable list or interface.");
    }

    /// <summary>True for a file that an export may replace.</summary>
    public static bool IsPlcOpenFile(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, Settings());
            return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "project"
                && reader.NamespaceURI.StartsWith(Namespace, StringComparison.Ordinal);
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>Puts the whole structure below these folders. XAE has no parameter for a target folder (SPEC_0_3 X1).</summary>
    public void MoveBelow(IReadOnlyList<string> folders)
    {
        if (folders.Count == 0)
        {
            return;
        }

        var structure = Named(_document, "ProjectStructure").FirstOrDefault() ?? throw new ToolException(
            "The file has no project structure, so XAE puts its objects into the root of the project. Import it without folder. Nothing was changed.");
        var content = structure.Nodes().ToList();
        structure.RemoveNodes();
        var target = structure;
        foreach (var folder in folders)
        {
            var element = new XElement(structure.Name.Namespace + "Folder", new XAttribute("Name", folder));
            target.Add(element);
            target = element;
        }

        target.Add(content);
    }

    public void Save(string path) => _document.Save(path, SaveOptions.DisableFormatting);

    /// <summary>The data elements of this object itself by the last part of their name, not those of objects below it.</summary>
    private static Dictionary<string, XElement> DataOf(XElement item) => item.Elements()
        .Where(e => e.Name.LocalName == "addData")
        .Elements()
        .GroupBy(e => ((string?)e.Attribute("name") ?? "").Split('/')[^1], StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<XElement> Named(XDocument document, string name) => document.Descendants().Where(e => e.Name.LocalName == name);

    private static XmlReaderSettings Settings() => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
}
