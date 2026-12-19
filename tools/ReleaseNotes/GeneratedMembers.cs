using System.Text.RegularExpressions;

namespace Broadside.Tools.ReleaseNotes;

/// <summary>
/// The API entries the compiler writes rather than the author, which the public API diff leaves out on both sides: PublicApiAnalyzers
/// 5.x lists them where 3.3.4 did not (#1004), so comparing across that upgrade would show every one of them as added. A member is
/// generated when it is one of a record's synthesized members, or the static method a C# 14 <c>extension</c> block member lowers to.
/// </summary>
internal static partial class GeneratedMembers
{
    private static readonly string[] Modifiers = ["abstract ", "static ", "virtual ", "override ", "sealed ", "readonly ", "new ", "const "];

    /// <summary>
    /// Removes the generated entries from one package's entries at the two refs compared. Records and extension blocks are recognized
    /// from both refs together, so a member the older analyzer already listed (a record struct's parameterless constructor) is left
    /// out on both sides instead of showing as removed.
    /// </summary>
    public static void RemoveFrom(HashSet<string> before, HashSet<string> after)
    {
        HashSet<string> records = new(StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> extensionMembers = new(StringComparer.Ordinal);
        HashSet<string> constructors = new(StringComparer.Ordinal);
        foreach (string entry in before.Concat(after))
        {
            // A record class has <Clone>$; a record struct has the oblivious Equals(object) the compiler synthesizes for it.
            if (CloneEntry().Match(entry) is { Success: true } clone)
            {
                records.Add(clone.Groups["type"].Value);
            }
            else if (RecordStructEquals().Match(entry) is { Success: true } equals)
            {
                records.Add(equals.Groups["type"].Value);
            }

            string core = Core(entry);
            if (ExtensionMember().Match(core) is { Success: true } extension)
            {
                string container = extension.Groups["container"].Value;
                (extensionMembers.TryGetValue(container, out HashSet<string>? names) ? names : extensionMembers[container] = new(StringComparer.Ordinal))
                    .Add(extension.Groups["name"].Value);
            }

            if (Split(core) is { } member && member.Parameters is not null && member.Name == SimpleName(member.Container))
            {
                // Default values are dropped: Deconstruct's out parameters have none.
                IEnumerable<string> parameters = SplitParameters(member.Parameters)
                    .Select(p => p.IndexOf(" = ", StringComparison.Ordinal) is var value and >= 0 ? p[..value] : p);
                constructors.Add($"{member.Container}({string.Join(", ", parameters)})");
            }
        }

        before.RemoveWhere(entry => IsGenerated(entry, records, extensionMembers, constructors));
        after.RemoveWhere(entry => IsGenerated(entry, records, extensionMembers, constructors));
    }

    private static bool IsGenerated(string entry, HashSet<string> records, Dictionary<string, HashSet<string>> extensionMembers, HashSet<string> constructors)
    {
        string core = Core(entry);
        if (Split(core) is not { } member)
        {
            return false;
        }

        if (entry.TrimStart('~').StartsWith("static ", StringComparison.Ordinal)
            && member.Parameters is not null
            && extensionMembers.TryGetValue(member.Container, out HashSet<string>? names)
            && names.Contains(member.Name.StartsWith("get_", StringComparison.Ordinal) || member.Name.StartsWith("set_", StringComparison.Ordinal) ? member.Name[4..] : member.Name))
        {
            return true;
        }

        if (!records.Contains(member.Container))
        {
            return false;
        }

        string type = member.Container;
        string[] parameters = member.Parameters is null ? [] : SplitParameters(member.Parameters);
        static bool OfType(string parameter, string expected) => TypeOf(parameter) == expected;
        return member.Name switch
        {
            "<Clone>$" or "EqualityContract" => true,
            "Equals" => parameters.Length == 1 && (OfType(parameters[0], "object") || OfType(parameters[0], type)),
            "GetHashCode" or "ToString" => parameters.Length == 0,
            "PrintMembers" => parameters.Length == 1 && OfType(parameters[0], "System.Text.StringBuilder"),
            "operator ==" or "operator !=" => parameters.Length == 2 && parameters.All(p => OfType(p, type)),
            // Only the Deconstruct a primary constructor generates: its out parameters are that constructor's parameters.
            "Deconstruct" => parameters.Length > 0
                && parameters.All(p => p.StartsWith("out ", StringComparison.Ordinal))
                && constructors.Contains($"{type}({string.Join(", ", parameters.Select(p => p[4..]))})"),
            _ when member.Name == SimpleName(type) => parameters.Length == 0 || (parameters.Length == 1 && OfType(parameters[0], type)),
            _ => false,
        };
    }

    /// <summary>An entry without its oblivious marker and modifiers.</summary>
    private static string Core(string entry)
    {
        string text = entry.Trim().TrimStart('~');
        bool stripped = true;
        while (stripped)
        {
            stripped = false;
            foreach (string modifier in Modifiers)
            {
                if (text.StartsWith(modifier, StringComparison.Ordinal))
                {
                    text = text[modifier.Length..];
                    stripped = true;
                }
            }
        }

        return text;
    }

    /// <summary>The containing type, the member's name and its parameter list (<see langword="null"/> for a property or a type).</summary>
    private static (string Container, string Name, string? Parameters)? Split(string core)
    {
        int arrow = core.IndexOf(" -> ", StringComparison.Ordinal);
        string signature = arrow >= 0 ? core[..arrow] : core;
        int open = signature.IndexOf('(', StringComparison.Ordinal);
        string path = open >= 0 ? signature[..open] : signature;
        string? parameters = open >= 0 && signature.EndsWith(')') ? signature[(open + 1)..^1] : null;
        int op = path.IndexOf(".operator ", StringComparison.Ordinal);
        if (op >= 0)
        {
            return (path[..op], path[(op + 1)..], parameters);
        }

        if (parameters is null)
        {
            foreach (string accessor in (string[])[".get", ".set", ".init"])
            {
                if (path.EndsWith(accessor, StringComparison.Ordinal))
                {
                    path = path[..^accessor.Length];
                    break;
                }
            }
        }

        int dot = path.LastIndexOf('.');
        return dot > 0 ? (path[..dot], path[(dot + 1)..], parameters) : null;
    }

    private static string SimpleName(string type)
    {
        int generic = type.IndexOf('<', StringComparison.Ordinal);
        string name = generic >= 0 ? type[..generic] : type;
        return name[(name.LastIndexOf('.') + 1)..];
    }

    /// <summary>A parameter's type without its name, nullable annotation or <c>out</c>.</summary>
    private static string TypeOf(string parameter)
    {
        string text = parameter.StartsWith("out ", StringComparison.Ordinal) ? parameter[4..] : parameter;
        int space = text.LastIndexOf(' ');
        string type = space > 0 ? text[..space] : text;
        return type.TrimEnd('?', '!');
    }

    private static string[] SplitParameters(string parameters)
    {
        List<string> parts = [];
        int depth = 0;
        int start = 0;
        for (int i = 0; i < parameters.Length; i++)
        {
            switch (parameters[i])
            {
                case '(' or '<' or '[':
                    depth++;
                    break;
                case ')' or '>' or ']':
                    depth--;
                    break;
                case ',' when depth == 0:
                    parts.Add(parameters[start..i].Trim());
                    start = i + 1;
                    break;
            }
        }

        if (parameters.Trim().Length > 0)
        {
            parts.Add(parameters[start..].Trim());
        }

        return [.. parts];
    }

    [GeneratedRegex(@"^~?(?<type>[^\s(]+)\.<Clone>\$\(\) -> ")]
    private static partial Regex CloneEntry();

    [GeneratedRegex(@"^~override (?<type>[^\s(]+)\.Equals\(object obj\) -> bool$")]
    private static partial Regex RecordStructEquals();

    [GeneratedRegex(@"^(?<container>[^\s(]+)\.extension(<[^>]*>)?\(.*?\)\.(?<name>[^\s.(]+)[(.]")]
    private static partial Regex ExtensionMember();
}
