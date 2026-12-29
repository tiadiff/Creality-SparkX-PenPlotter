using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SparkXPenPlotter.Services;

/// <summary>
/// The style of the elements of an SVG: their attributes and the rules of its style sheet. The selectors known are the ones
/// written by the drawing programs: names, classes and ids, also one inside the other. cli/pen_plotter.py contains the same
/// code: keep them aligned.
/// </summary>
public sealed class SvgStyle
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/|<!--|-->", RegexOptions.Singleline);
    private static readonly Regex BraceRegex = new("[{}]");
    private static readonly Regex NeverRegex = new(":(?:hover|active|focus|visited|:)"); // On paper there is no mouse
    private static readonly Regex PartRegex = new(@"^(\*|[a-zA-Z][\w-]*)?((?:[.#][\w-]+)*)$");
    private static readonly Regex NameRegex = new("[.#][^.#]+");

    // What can make something invisible
    private static readonly string[] HidingProperties =
    {
        "display", "visibility", "opacity", "fill", "fill-opacity", "stroke", "stroke-opacity"
    };

    /// <summary>An element in a selector. A child is directly inside the one before it, the others at any depth.</summary>
    private sealed record Part(string Tag, string[] Ids, string[] Classes, bool IsChild);

    private sealed record Rule(Part[] Parts, int Priority, Dictionary<string, string> Properties);

    private readonly List<Rule> _rules = new();

    /// <summary>False when a rule that can hide something is too complex: nothing can be left out as invisible.</summary>
    public bool IsUnderstood { get; private set; } = true;

    public SvgStyle(XElement root)
    {
        foreach (XElement sheet in root.DescendantsAndSelf().Where(element => element.Name.LocalName == "style"))
        {
            ReadSheet(CommentRegex.Replace(sheet.Value, " "));
        }

        List<Rule> sorted = _rules.OrderBy(rule => rule.Priority).ToList(); // With the same priority the last one prevails
        _rules = sorted;
    }

    /// <summary>The properties of an element. The style sheet prevails over its attributes, and its own style over everything.</summary>
    public Dictionary<string, string> Read(XElement element)
    {
        // The attributes with a prefix belong to the drawing programs
        var style = element.Attributes()
            .Where(attribute => attribute.Name.Namespace == XNamespace.None)
            .ToDictionary(attribute => attribute.Name.LocalName, attribute => attribute.Value.Trim());

        string[] classes = GetClasses(element);
        foreach (Rule rule in _rules)
        {
            if (!IsMatch(rule.Parts[^1], element, classes) || !IsInside(element, rule.Parts, rule.Parts.Length - 1)) continue;
            foreach ((string name, string value) in rule.Properties) style[name] = value;
        }

        foreach ((string name, string value) in ReadProperties(element.Attribute("style")?.Value ?? "")) style[name] = value;
        return style;
    }

    #region Style sheet

    /// <summary>The blocks that begin with @ are for fonts, animations and other media: they are left out.</summary>
    private void ReadSheet(string sheet)
    {
        int position = 0;
        int open;
        while ((open = sheet.IndexOf('{', position)) >= 0)
        {
            int end = FindEnd(sheet, open);
            string selectors = sheet[position..open];
            selectors = selectors[(selectors.LastIndexOf(';') + 1)..].Trim(); // After the lines without a block, like @import
            if (!selectors.StartsWith('@')) AddRules(selectors, ReadProperties(sheet[(open + 1)..end]));
            position = Math.Min(end + 1, sheet.Length);
        }
    }

    private static int FindEnd(string sheet, int open)
    {
        int depth = 0;
        foreach (Match brace in BraceRegex.Matches(sheet, open))
        {
            depth += brace.Value == "{" ? 1 : -1;
            if (depth == 0) return brace.Index;
        }
        return sheet.Length;
    }

    private void AddRules(string selectors, Dictionary<string, string> properties)
    {
        foreach (string selector in selectors.Split(','))
        {
            if (NeverRegex.IsMatch(selector)) continue;

            if (ReadSelector(selector) is Part[] parts)
            {
                int priority = parts.Sum(part => 10000 * part.Ids.Length + 100 * part.Classes.Length + (part.Tag == "*" ? 0 : 1));
                _rules.Add(new Rule(parts, priority, properties));
            }
            else if (HidingProperties.Any(properties.ContainsKey))
            {
                IsUnderstood = false;
            }
        }
    }

    /// <summary>Returns null when there is something not known.</summary>
    private static Part[]? ReadSelector(string selector)
    {
        var parts = new List<Part>();
        bool isChild = false;
        foreach (string word in selector.Replace(">", " > ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word == ">")
            {
                isChild = true;
                continue;
            }

            Match match = PartRegex.Match(word);
            if (!match.Success) return null;

            string[] names = NameRegex.Matches(match.Groups[2].Value).Select(name => name.Value).ToArray();
            parts.Add(new Part(
                match.Groups[1].Success ? match.Groups[1].Value : "*",
                names.Where(name => name[0] == '#').Select(name => name[1..]).ToArray(),
                names.Where(name => name[0] == '.').Select(name => name[1..]).ToArray(),
                isChild));
            isChild = false;
        }
        return parts.Count == 0 || isChild ? null : parts.ToArray();
    }

    private static Dictionary<string, string> ReadProperties(string text)
    {
        var properties = new Dictionary<string, string>();
        foreach (string declaration in text.Split(';'))
        {
            string[] parts = declaration.Split(':', 2);
            if (parts.Length == 2) properties[parts[0].Trim().ToLowerInvariant()] = parts[1].Replace("!important", "").Trim();
        }
        return properties;
    }

    #endregion

    #region Selectors

    private static string[] GetClasses(XElement element) =>
        element.Attribute("class")?.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();

    private static bool IsMatch(Part part, XElement element, string[] classes) =>
        (part.Tag == "*" || part.Tag == element.Name.LocalName)
        && part.Classes.All(classes.Contains)
        && part.Ids.All(id => id == element.Attribute("id")?.Value);

    /// <summary>Whether the containers of an element are the ones that its part of the selector has before it.</summary>
    private static bool IsInside(XElement element, Part[] parts, int index)
    {
        if (index == 0) return true;

        for (XElement? container = element.Parent; container != null; container = container.Parent)
        {
            if (IsMatch(parts[index - 1], container, GetClasses(container)) && IsInside(container, parts, index - 1)) return true;
            if (parts[index].IsChild) return false;
        }
        return false;
    }

    #endregion
}
