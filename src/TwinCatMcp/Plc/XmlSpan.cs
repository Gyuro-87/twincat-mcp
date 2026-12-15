using System.Xml;

namespace TwinCatMcp.Plc;

/// <summary>
/// An XML element with its place in the text, so that a change can replace just this part and keep every other byte.
/// Text[Start..End] is the element, Text[ContentStart..ContentEnd] what is between its tags.
/// </summary>
public sealed class XmlSpan
{
    private XmlSpan(string text, string tag, string? name, XmlSpan? parent, int start, int contentStart)
    {
        Text = text;
        Tag = tag;
        Name = name;
        Parent = parent;
        Start = start;
        ContentStart = contentStart;
    }

    public string Text { get; }

    public string Tag { get; }

    /// <summary>The attribute n, the name of a value in an XML archive of XAE.</summary>
    public string? Name { get; }

    public XmlSpan? Parent { get; }

    public List<XmlSpan> Children { get; } = [];

    public int Start { get; }

    public int ContentStart { get; }

    public int ContentEnd { get; private set; }

    public int End { get; private set; }

    public string Outer => Text[Start..End];

    /// <summary>The raw text between the tags, with entities.</summary>
    public string Content => Text[ContentStart..ContentEnd];

    /// <summary>Start of the line of the element when only white space is before it, otherwise the element itself.</summary>
    public int LineStart
    {
        get
        {
            var i = Start;
            while (i > 0 && Text[i - 1] is ' ' or '\t')
            {
                i--;
            }

            return i == 0 || Text[i - 1] == '\n' ? i : Start;
        }
    }

    /// <summary>End of the line of the element with the line end, when nothing else follows on it.</summary>
    public int LineEnd
    {
        get
        {
            var i = End;
            if (i < Text.Length && Text[i] == '\r')
            {
                i++;
            }

            return i < Text.Length && Text[i] == '\n' ? i + 1 : End;
        }
    }

    public string Indent => Text[LineStart..Start];

    public XmlSpan? Child(string name) => Children.FirstOrDefault(c => c.Name == name);

    /// <summary>The text with this element replaced.</summary>
    public string Replace(string outer) => string.Concat(Text.AsSpan(0, Start), outer, Text.AsSpan(End));

    /// <summary>The text without the lines of this element.</summary>
    public string Remove() => string.Concat(Text.AsSpan(0, LineStart), Text.AsSpan(LineEnd));

    /// <param name="text">XML without byte order mark.</param>
    public static XmlSpan Parse(string text)
    {
        // The reader gives line and column only.
        var lines = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                lines.Add(i + 1);
            }
        }

        using var reader = XmlReader.Create(new StringReader(text));
        var position = (IXmlLineInfo)reader;
        int Offset() => lines[position.LineNumber - 1] + position.LinePosition - 1;

        XmlSpan? root = null;
        XmlSpan? current = null;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                var start = Offset() - 1;
                var end = TagEnd(text, start);
                var span = new XmlSpan(text, reader.LocalName, reader.GetAttribute("n"), current, start, end);
                current?.Children.Add(span);
                root ??= span;
                if (reader.IsEmptyElement)
                {
                    span.ContentEnd = end;
                    span.End = end;
                }
                else
                {
                    current = span;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                current!.ContentEnd = Offset() - 2;
                current.End = TagEnd(text, current.ContentEnd);
                current = current.Parent;
            }
        }

        return root!;
    }

    private static int TagEnd(string text, int start)
    {
        var quote = '\0';
        for (var i = start; i < text.Length; i++)
        {
            if (quote != '\0')
            {
                quote = text[i] == quote ? '\0' : quote;
            }
            else if (text[i] is '"' or '\'')
            {
                quote = text[i];
            }
            else if (text[i] == '>')
            {
                return i + 1;
            }
        }

        throw new InvalidOperationException("Tag without end.");
    }
}
