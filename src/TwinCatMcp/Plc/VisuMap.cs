using System.Text.Json;
using System.Text.RegularExpressions;

namespace TwinCatMcp.Plc;

/// <summary>
/// One member of a visualization element. Path is the name in the property window of XAE, null for an internal member.
/// Verified: the value was seen in XAE or checked by the compiler (dev/PROBES.md V6). Missing: this TwinCAT version ignores it.
/// </summary>
public sealed record VisuProperty(
    long Id, string Node, string? Path, string? Kind, string? Default, IReadOnlyList<string> EnumValues, bool Verified, bool Missing);

public sealed record VisuType(string Type, string TypeName, IReadOnlyList<VisuProperty> Properties);

/// <summary>Resources/visu-map.json: member ids of visualization elements. Generated, see SPEC_0_5 section 5.</summary>
public static partial class VisuMap
{
    /// <summary>Tells the three shapes of VisuFbElemSimple apart.</summary>
    public const long ShapeId = 564465120;

    private static readonly Lazy<IReadOnlyList<VisuType>> Loaded = new(Load);

    /// <summary>The whole font as one value. The generator lists only its parts.</summary>
    private static readonly VisuProperty Font = new(3729828405, "m_pStaticTextProperties..Font", "Text properties.Font", null, null, [], false, false);

    private static readonly Lazy<Dictionary<long, VisuProperty>> AnyType = new(() =>
        Types.SelectMany(t => t.Properties).Append(Font).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First() with { Verified = false, Default = null }));

    [GeneratedRegex(@"^m_StaticPositionPolygon\.pPoints\.(\[\d+\])\.i([XY])$")]
    private static partial Regex Point();

    public static IReadOnlyList<VisuType> Types => Loaded.Value;

    public static VisuType Get(string type) =>
        Types.FirstOrDefault(t => t.Type.Equals(type.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new ToolException($"Unknown element type '{type}'. Known: {string.Join(", ", Types.Select(t => t.Type))}.");

    /// <param name="typeName">Type name in the file.</param>
    /// <param name="shape">Value of the shape member, only for VisuFbElemSimple.</param>
    public static VisuType? Find(string typeName, string? shape)
    {
        var types = Types.Where(t => t.TypeName == typeName).ToList();
        return types.Count <= 1 ? types.FirstOrDefault() : shape switch
        {
            "VISU_ST_RECTANGLE" => types.Single(t => t.Type == "Rectangle"),
            "VISU_ST_ROUNDRECT" => types.Single(t => t.Type == "RoundedRectangle"),
            "VISU_ST_CIRCLE" => types.Single(t => t.Type == "Ellipse"),
            _ => null,
        };
    }

    /// <summary>
    /// The ids are checksums of the member path, so a member of an unknown type has the meaning it has in a known type.
    /// </summary>
    public static VisuProperty? Property(VisuType? type, long id) =>
        type?.Properties.FirstOrDefault(p => p.Id == id) ?? AnyType.Value.GetValueOrDefault(id);

    /// <summary>The id of a path that means the same in every type, such as Position.X.</summary>
    public static long IdOf(string path) => Types.SelectMany(t => t.Properties).First(p => p.Path == path).Id;

    /// <summary>A property that the change tools may write: only verified ones (SPEC_0_5 section 5).</summary>
    public static VisuProperty Writable(VisuType type, string path)
    {
        var found = type.Properties.FirstOrDefault(p => !p.Missing && string.Equals(p.Path, path.Trim(), StringComparison.OrdinalIgnoreCase));
        if (found is { Verified: true })
        {
            return found;
        }

        var words = path.Split([' ', '.', '_', '[', ']'], StringSplitOptions.RemoveEmptyEntries);
        var near = type.Properties.Where(p => p is { Verified: true, Path: not null })
            .Select(p => (p.Path, Score: words.Count(w => p.Path!.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .Where(p => p.Score > 0).OrderByDescending(p => p.Score).Take(4).Select(p => $"'{p.Path}'").ToList();
        throw new ToolException(
            (found is null ? $"{type.Type} has no property '{path}'." : $"'{found.Path}' of {type.Type} is not verified for this TwinCAT version and cannot be written.")
            + $" Nothing was changed. {(near.Count > 0 ? $"Similar: {string.Join(", ", near)}. " : "")}See list_visu_element_types.");
    }

    private static List<VisuType> Load()
    {
        using var stream = typeof(VisuMap).Assembly.GetManifestResourceStream("TwinCatMcp.Resources.visu-map.json")
            ?? throw new InvalidOperationException("Resource visu-map.json is missing.");
        using var json = JsonDocument.Parse(stream);
        var types = json.RootElement.GetProperty("types").EnumerateArray()
            .Select(t => new VisuType(Text(t, "type")!, Text(t, "typeName")!, t.GetProperty("properties").EnumerateArray().Select(Property).ToList()))
            .ToList();

        // Rectangle, rounded rectangle and ellipse are the same function block: what is proven for one holds for all.
        var verified = types.SelectMany(t => t.Properties.Where(p => p.Verified).Select(p => (t.TypeName, p.Id))).ToHashSet();
        return types.Select(t => t with { Properties = t.Properties.Select(p => p with { Verified = verified.Contains((t.TypeName, p.Id)) }).ToList() }).ToList();
    }

    private static VisuProperty Property(JsonElement p)
    {
        var node = Text(p, "node")!;
        var point = Point().Match(node);
        var kind = Text(p, "kind");
        var value = Text(p, "default");
        return new VisuProperty(
            p.GetProperty("id").GetInt64(),
            node,
            point.Success ? $"Position.Points{point.Groups[1].Value}.{point.Groups[2].Value}" : Text(p, "path"),
            point.Success ? "int" : kind == "complex" && node.StartsWith("m_pTextPropChanges.", StringComparison.Ordinal) ? "expression" : kind,
            kind == "enum" && value == "" ? null : value, // the generator found no default
            p.TryGetProperty("enumValues", out var values) ? values.EnumerateArray().Select(v => v.GetString()!).ToList() : [],
            p.TryGetProperty("verified", out _),
            p.TryGetProperty("missing", out _));
    }

    private static string? Text(JsonElement element, string name) => !element.TryGetProperty(name, out var value) ? null : value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Null => null,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };
}
