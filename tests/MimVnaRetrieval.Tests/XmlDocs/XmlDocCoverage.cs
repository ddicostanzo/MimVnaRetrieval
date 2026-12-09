using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MimVnaRetrieval.Tests.XmlDocs;

/// <summary>
/// XML documentation coverage checker. Self-contained on purpose (no dependency on other test files) so that it can
/// be compile-linked into another test project. It provides:
/// <list type="bullet">
/// <item>a reflection-to-XML-doc-ID builder that follows the C# compiler's ID rules;</item>
/// <item>a coverage check that lists members of an assembly that have no entry in its generated XML file;</item>
/// <item>a source scan that maps .cs files to the types they declare, for incremental ("slice") checks.</item>
/// </list>
/// Known limits: explicit interface implementations of generic interfaces that mention a type parameter get an ID
/// that differs from the compiler's (they are private, so they are never counted); delegate types are not matched by
/// <see cref="TypesDeclaredIn"/>.
/// </summary>
internal static class XmlDocCoverage
{
    private const BindingFlags DeclaredMembers = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static
                                                  | BindingFlags.Public | BindingFlags.NonPublic;

    private const BindingFlags DeclaredCtors = BindingFlags.DeclaredOnly | BindingFlags.Instance
                                                | BindingFlags.Public | BindingFlags.NonPublic;

    // ------------------------------------------------------------------------------------------------ doc IDs

    /// <summary>Returns the XML doc ID of a type or member, for example <c>M:Ns.Type.#ctor(System.Int32)</c>.</summary>
    public static string DocId(MemberInfo member) => member switch
    {
        Type t => "T:" + TypeName(t),
        ConstructorInfo c => "M:" + TypeName(Declaring(c)) + "." + (c.IsStatic ? "#cctor" : "#ctor") + ParameterList(c.GetParameters()),
        MethodInfo m => "M:" + TypeName(Declaring(m)) + "." + MethodName(m) + ParameterList(m.GetParameters()) + ConversionSuffix(m),
        PropertyInfo p => "P:" + TypeName(Declaring(p)) + "." + EscapeName(p.Name) + ParameterList(p.GetIndexParameters()),
        FieldInfo f => "F:" + TypeName(Declaring(f)) + "." + EscapeName(f.Name),
        EventInfo e => "E:" + TypeName(Declaring(e)) + "." + EscapeName(e.Name),
        _ => throw new NotSupportedException($"No doc ID for {member.MemberType} {member.Name}")
    };

    private static Type Declaring(MemberInfo m)
    {
        var t = m.DeclaringType ?? throw new InvalidOperationException("Global members are not supported: " + m.Name);
        return t.IsGenericType && !t.IsGenericTypeDefinition ? t.GetGenericTypeDefinition() : t;
    }

    // Name of a type as it appears in a "T:" ID or as the owner of a member: namespace, then nested names joined
    // with '.', each keeping its own `arity suffix (Type.Name already carries it).
    private static string TypeName(Type t)
    {
        var sb = new StringBuilder();
        AppendNamed(sb, t, args: null);
        return sb.ToString();
    }

    // Appends "Namespace.Outer.Inner". With args == null every level keeps its raw name (`1 suffix included). With
    // args (a constructed type) each generic level becomes Name{arg,arg}; a nested type's arguments follow its
    // outer types' arguments, so each level consumes the next 'arity' of them.
    private static void AppendNamed(StringBuilder sb, Type t, Type[]? args)
    {
        var chain = new List<Type>();
        for (var x = t; x != null; x = x.DeclaringType) chain.Insert(0, x);

        if (!string.IsNullOrEmpty(chain[0].Namespace)) sb.Append(chain[0].Namespace).Append('.');
        var next = 0;
        for (var i = 0; i < chain.Count; i++)
        {
            if (i > 0) sb.Append('.');
            var name = chain[i].Name;
            if (args == null) { sb.Append(name); continue; }

            sb.Append(StripArity(name));
            var arity = ArityOf(name);
            if (arity == 0) continue;
            sb.Append('{');
            for (var k = 0; k < arity; k++)
            {
                if (k > 0) sb.Append(',');
                sb.Append(TypeRef(args[next + k]));
            }
            sb.Append('}');
            next += arity;
        }
    }

    private static int ArityOf(string name)
    {
        var i = name.LastIndexOf('`');
        return i < 0 ? 0 : int.Parse(name[(i + 1)..], CultureInfo.InvariantCulture);
    }

    private static string StripArity(string name)
    {
        var i = name.IndexOf('`');
        return i < 0 ? name : name[..i];
    }

    // Type as it appears inside a parameter list (or as the return type of a conversion operator).
    private static string TypeRef(Type t)
    {
        if (t.IsByRef) return TypeRef(t.GetElementType()!) + "@";
        if (t.IsPointer) return TypeRef(t.GetElementType()!) + "*";
        if (t.IsArray)
        {
            var rank = t.GetArrayRank();
            var suffix = rank == 1 ? "[]" : "[" + string.Join(",", Enumerable.Repeat("0:", rank)) + "]";
            return TypeRef(t.GetElementType()!) + suffix;
        }
        if (t.IsGenericParameter)
            return (t.DeclaringMethod != null ? "``" : "`") + t.GenericParameterPosition;

        var sb = new StringBuilder();
        // A non-generic type (or a nested type of one) is written with raw names; a generic one with {args}.
        AppendNamed(sb, t, t.IsGenericType ? t.GetGenericArguments() : null);
        return sb.ToString();
    }

    private static string ParameterList(ParameterInfo[] parameters) =>
        parameters.Length == 0 ? "" : "(" + string.Join(",", parameters.Select(p => TypeRef(p.ParameterType))) + ")";

    private static string MethodName(MethodInfo m)
    {
        var name = EscapeName(m.Name);
        return m.IsGenericMethodDefinition ? name + "``" + m.GetGenericArguments().Length : name;
    }

    // Conversion operators carry their return type in the ID: op_Implicit(From)~To.
    private static string ConversionSuffix(MethodInfo m) =>
        m.Name is "op_Implicit" or "op_Explicit" ? "~" + TypeRef(m.ReturnType) : "";

    // Explicit interface implementations are named "Ns.IFace.Member"; the ID spells the dots as '#'.
    private static string EscapeName(string name) => name.Replace('.', '#').Replace('<', '{').Replace('>', '}');

    // ------------------------------------------------------------------------------------------------ XML

    /// <summary>All doc entries of the XML file, keyed by doc ID (the <c>name</c> attribute of each <c>member</c>).</summary>
    public static Dictionary<string, XElement> LoadDocEntries(string xmlPath)
    {
        var doc = XDocument.Load(xmlPath);
        var entries = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var member in doc.Descendants("member"))
        {
            var name = (string?)member.Attribute("name");
            if (!string.IsNullOrEmpty(name)) entries[name] = member;
        }
        return entries;
    }

    /// <summary>The set of doc IDs present in the XML file.</summary>
    public static HashSet<string> LoadDocIds(string xmlPath) =>
        new(LoadDocEntries(xmlPath).Keys, StringComparer.Ordinal);

    // ------------------------------------------------------------------------------------------------ coverage

    /// <summary>
    /// Lists members (and types) declared in <paramref name="assembly"/> that have no entry in the XML file. Counted:
    /// effective accessibility public, internal, protected or protected internal (so public members of internal types
    /// count). Excluded: compiler-generated types/members (the attribute, or a '&lt;' in the name), accessors other
    /// than declared operators, an enum's <c>value__</c>, the top-level-statements <c>Program</c> type, delegate
    /// plumbing, and a parameterless constructor with no entry on a type with no other constructor. A positional
    /// record property is documented only by a <c>&lt;param name&gt;</c> on its type.
    /// </summary>
    /// <param name="assembly">Assembly to inspect.</param>
    /// <param name="xmlPath">The compiler-generated (or hand-written) XML documentation file.</param>
    /// <param name="onlyTypes">When given, only these types are checked (nested types must be listed too).</param>
    /// <returns>One line per offender, starting with its doc ID, then " - " and the reason.</returns>
    public static List<string> FindUndocumented(Assembly assembly, string xmlPath, IEnumerable<Type>? onlyTypes = null)
    {
        var entries = LoadDocEntries(xmlPath);
        var only = onlyTypes == null ? null : new HashSet<Type>(onlyTypes);
        var offenders = new List<string>();

        foreach (var type in CheckedTypes(assembly))
        {
            if (only != null && !only.Contains(type)) continue;

            var typeId = DocId(type);
            entries.TryGetValue(typeId, out var typeEntry);
            if (typeEntry == null) offenders.Add(typeId + " - no XML doc entry");

            foreach (var checkedMember in CheckedMembers(type))
            {
                var id = checkedMember.Id;

                if (checkedMember.ImplicitCtorCandidate && !entries.ContainsKey(id))
                    continue;

                if (checkedMember.PositionalProperty)
                {
                    var name = ((PropertyInfo)checkedMember.Member).Name;
                    var hasParam = typeEntry != null
                        && typeEntry.Elements("param").Any(e => (string?)e.Attribute("name") == name);
                    if (!hasParam)
                        offenders.Add($"{id} - positional record property has no <param name=\"{name}\"> on {typeId}");
                    continue;
                }

                if (!entries.ContainsKey(id)) offenders.Add(id + " - no XML doc entry");
            }
        }
        return offenders;
    }

    /// <summary>
    /// A member the coverage check looks at. <see cref="ImplicitCtorCandidate"/>: the only declared constructor and it
    /// takes no parameters, so a missing entry is excused (it cannot be told from the implicit one).
    /// <see cref="PositionalProperty"/>: a positional-record property, documented by a param tag on the type instead.
    /// </summary>
    public readonly record struct CheckedMember(MemberInfo Member, string Id, bool ImplicitCtorCandidate, bool PositionalProperty)
    {
        /// <summary>True when the checker does not require an entry under <see cref="Id"/>.</summary>
        public bool EntryOptional => ImplicitCtorCandidate || PositionalProperty;
    }

    /// <summary>The types of <paramref name="assembly"/> the check looks at, ordered by doc ID.</summary>
    public static IEnumerable<Type> CheckedTypes(Assembly assembly) =>
        assembly.GetTypes().Where(TypeIsChecked).OrderBy(DocId, StringComparer.Ordinal);

    /// <summary>
    /// The members of a checked type the check looks at, ordered by doc ID: not compiler-generated, not an accessor
    /// (other than a declared operator), not an enum's <c>value__</c>, with checked accessibility. A delegate type has
    /// none (its members are runtime-provided).
    /// </summary>
    public static List<CheckedMember> CheckedMembers(Type type)
    {
        var result = new List<CheckedMember>();
        if (type.IsSubclassOf(typeof(MulticastDelegate))) return result;

        var positional = PositionalRecordProperties(type);
        var declaredCtorCount = type.GetConstructors(DeclaredCtors).Count(c => !IsGenerated(c));

        var members = type.GetMembers(DeclaredMembers)
            .Where(m => m.MemberType is MemberTypes.Constructor or MemberTypes.Method or MemberTypes.Property
                                     or MemberTypes.Field or MemberTypes.Event)
            .Select(m => (Member: m, Id: DocId(m)))
            .OrderBy(x => x.Id, StringComparer.Ordinal);

        foreach (var (m, id) in members)
        {
            if (IsGenerated(m)) continue;
            if (m is MethodInfo mi && mi.IsSpecialName && !mi.Name.StartsWith("op_", StringComparison.Ordinal)) continue;
            if (type.IsEnum && m is FieldInfo { IsSpecialName: true }) continue;     // value__
            if (!AccessIsChecked(m)) continue;

            var implicitCtor = m is ConstructorInfo { IsStatic: false } ctor && ctor.GetParameters().Length == 0
                               && declaredCtorCount == 1;
            var positionalProperty = m is PropertyInfo p && p.GetIndexParameters().Length == 0 && positional.Contains(p.Name);
            result.Add(new CheckedMember(m, id, implicitCtor, positionalProperty));
        }
        return result;
    }

    /// <summary>True for a name the compiler invented, such as <c>&lt;Clone&gt;$</c> or <c>&lt;&gt;c__DisplayClass0_0</c>.</summary>
    public static bool IsGeneratedName(string name) => name.Contains('<');

    private static bool IsGenerated(MemberInfo m) =>
        m.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) || IsGeneratedName(m.Name);

    private static bool IsTopLevelProgram(Type t) =>
        t.DeclaringType == null && t.Name == "Program" && string.IsNullOrEmpty(t.Namespace);

    // A type is checked when it and every enclosing type is public/internal/protected/protected internal and none
    // is compiler-generated or the top-level-statements Program (skipped by name).
    private static bool TypeIsChecked(Type type)
    {
        for (var t = type; t != null; t = t.DeclaringType)
        {
            if (IsGenerated(t) || IsTopLevelProgram(t)) return false;
            var visible = t.DeclaringType == null
                ? t.IsPublic || t.IsNotPublic
                : t.IsNestedPublic || t.IsNestedFamily || t.IsNestedFamORAssem || t.IsNestedAssembly;
            if (!visible) return false;
        }
        return true;
    }

    private static bool AccessIsChecked(MemberInfo m) => m switch
    {
        MethodBase mb => MethodAccessIsChecked(mb),
        FieldInfo f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly || f.IsAssembly,
        PropertyInfo p => p.GetAccessors(nonPublic: true).Any(MethodAccessIsChecked),
        EventInfo e => new[] { e.AddMethod, e.RemoveMethod }.Any(a => a != null && MethodAccessIsChecked(a)),
        _ => false
    };

    private static bool MethodAccessIsChecked(MethodBase mb) =>
        mb.IsPublic || mb.IsFamily || mb.IsFamilyOrAssembly || mb.IsAssembly;

    // Property names that match a parameter of a positional record's primary constructor. A type is a positional
    // record only when it has a compiler-generated Deconstruct (the compiler writes one exactly for a primary
    // constructor with parameters; a handwritten Deconstruct is not marked). The primary constructor is then the
    // constructor whose parameter names and types equal Deconstruct's out parameters, in order. Any other
    // constructor, of a record or not, exempts nothing.
    private static HashSet<string> PositionalRecordProperties(Type type)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var deconstruct = type.GetMethods(DeclaredMembers)
            .FirstOrDefault(m => m.Name == "Deconstruct" && m.IsDefined(typeof(CompilerGeneratedAttribute), false));
        if (deconstruct == null) return names;

        var outs = deconstruct.GetParameters();
        var propertyNames = type.GetProperties(DeclaredMembers).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var ctor in type.GetConstructors(DeclaredCtors))
        {
            if (IsGenerated(ctor)) continue;
            var ps = ctor.GetParameters();
            if (ps.Length != outs.Length) continue;
            var matches = true;
            for (var i = 0; i < ps.Length && matches; i++)
                matches = ps[i].Name == outs[i].Name
                    && ps[i].ParameterType == (outs[i].ParameterType.IsByRef ? outs[i].ParameterType.GetElementType() : outs[i].ParameterType);
            if (!matches) continue;

            foreach (var p in ps)
                if (p.Name != null && propertyNames.Contains(p.Name)) names.Add(p.Name);
        }
        return names;
    }

    // ------------------------------------------------------------------------------------------------ source scan

    // A declaration starts a line (or follows '{', '}' or ';' on the same line), optionally preceded by attributes and
    // modifiers. That keeps "where T : class" and words inside // and /// comments from matching.
    private static readonly Regex DeclarationPattern = new(
        @"(?:^|(?<=[{};]))[ \t]*(?:\[[^\]\r\n]*\][ \t]*)*(?:(?:public|internal|protected|private|static|sealed|abstract|partial|readonly|unsafe|ref|file|new)[ \t]+)*"
        + @"(?:class|struct|interface|enum|record(?:[ \t]+(?:class|struct))?)[ \t]+(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    // "namespace A.B;" (file-scoped) or "namespace A.B {" (block), ending at the ';' or '{', which is not consumed.
    private static readonly Regex NamespacePattern = new(
        @"\bnamespace[ \t\r\n]+(?<name>[A-Za-z_][A-Za-z0-9_.]*)[ \t\r\n]*(?=[;{])",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Types of <paramref name="assembly"/> declared (class, record, struct, interface, enum, nested included) in the
    /// given .cs files. A type matches when its namespace (file-scoped or block, nested blocks joined with '.') and its
    /// enclosing-type chain equal the declaration's, with the generic arity stripped from every name; a same-named type
    /// of another namespace or another outer type is not returned. Comments and string/char literals are ignored.
    /// </summary>
    public static List<Type> TypesDeclaredIn(Assembly assembly, IEnumerable<string> sourceFilePaths)
    {
        var declared = new HashSet<(string Namespace, string Chain)>();
        foreach (var path in sourceFilePaths)
            foreach (var key in DeclarationsIn(File.ReadAllText(path)))
                declared.Add(key);

        return assembly.GetTypes()
            .Where(t => declared.Contains((t.Namespace ?? "", ChainOf(t))))
            .OrderBy(DocId, StringComparer.Ordinal)
            .ToList();
    }

    private static string ChainOf(Type t)
    {
        var names = new List<string>();
        for (var x = t; x != null; x = x.DeclaringType) names.Insert(0, StripArity(x.Name));
        return string.Join("+", names);
    }

    private enum ScopeKind { Namespace, Type, Other }

    // Walks the source once, tracking '{' '}' nesting, and returns (namespace, enclosing-type chain) of every type
    // declaration that sits directly in a namespace or a type (nothing declared inside a method body or accessor).
    private static List<(string Namespace, string Chain)> DeclarationsIn(string source)
    {
        var text = Blank(source);
        var decls = DeclarationPattern.Matches(text).ToDictionary(m => m.Index);
        var spaces = NamespacePattern.Matches(text).ToDictionary(m => m.Index);

        var result = new List<(string, string)>();
        var scopes = new List<(ScopeKind Kind, string Name)>();
        var fileNamespace = "";
        string? pendingNamespace = null;
        string? pendingType = null;
        var parens = 0;

        for (var i = 0; i < text.Length; i++)
        {
            if (spaces.TryGetValue(i, out var ns))
            {
                pendingNamespace = ns.Groups["name"].Value;
                i += ns.Length - 1;
                continue;
            }
            if (decls.TryGetValue(i, out var decl))
            {
                var inCode = scopes.Count == 0 || scopes[^1].Kind != ScopeKind.Other;
                if (inCode)
                {
                    var name = StripArity(decl.Groups["name"].Value);
                    var chain = scopes.Where(s => s.Kind == ScopeKind.Type).Select(s => s.Name).Append(name);
                    var namespaces = scopes.Where(s => s.Kind == ScopeKind.Namespace).Select(s => s.Name);
                    if (fileNamespace.Length > 0) namespaces = namespaces.Prepend(fileNamespace);
                    result.Add((string.Join(".", namespaces), string.Join("+", chain)));
                    pendingType = name;
                    parens = 0;
                }
                i += decl.Length - 1;
                continue;
            }

            switch (text[i])
            {
                case '(' when pendingType != null: parens++; break;
                case ')' when pendingType != null: parens--; break;
                case ';':
                    if (pendingNamespace != null) { fileNamespace = pendingNamespace; pendingNamespace = null; }
                    else if (parens == 0) pendingType = null;      // positional record or other type without a body
                    break;
                case '{':
                    if (pendingNamespace != null) scopes.Add((ScopeKind.Namespace, pendingNamespace));
                    else if (pendingType != null && parens == 0) scopes.Add((ScopeKind.Type, pendingType));
                    else scopes.Add((ScopeKind.Other, ""));
                    pendingNamespace = null;
                    if (scopes[^1].Kind != ScopeKind.Other || parens == 0) pendingType = null;
                    break;
                case '}':
                    if (scopes.Count > 0) scopes.RemoveAt(scopes.Count - 1);
                    break;
            }
        }
        return result;
    }

    // Replaces comments and the contents of string and char literals with spaces (newlines kept), so that braces and
    // keywords inside them are invisible to the scan. Handles //, /* */, "...", @"...", $"...", """raw""" and '.'.
    private static string Blank(string s)
    {
        var sb = new StringBuilder(s);
        void Fill(int from, int to) { for (var k = from; k < to && k < sb.Length; k++) if (sb[k] != '\r' && sb[k] != '\n') sb[k] = ' '; }

        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                var end = s.IndexOf('\n', i);
                end = end < 0 ? s.Length : end;
                Fill(i, end);
                i = end;
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? s.Length : end + 2;
                Fill(i, end);
                i = end;
            }
            else if (c == '"')
            {
                var unterminated = false;
                var end = SkipString(s, i, ref unterminated);
                if (unterminated && end >= s.Length)
                {
                    // A hole that never closes: blank to the end of the line (or the input) rather than the whole rest.
                    // A malformed hole that SkipString cut short already ends at a newline, so it is left alone.
                    var eol = s.IndexOf('\n', i);
                    end = eol < 0 ? s.Length : eol;
                }
                Fill(i, end);
                i = end;
            }
            else if (c == '\'')
            {
                var end = SkipChar(s, i);
                Fill(i, end);
                i = end;
            }
            else i++;
        }
        return sb.ToString();
    }

    // Returns the index just past the string literal whose opening quote is s[i]. The prefix before the quote decides
    // the kind: '@' (also '$@' and '@$') is verbatim ("" is an escaped quote, a newline is allowed), and that is
    // checked before the raw-string case, so @"""abc" is a verbatim string. Otherwise three or more quotes open a raw
    // string, which ends at the next run of at least as many quotes (its contents are not parsed). '$' marks an
    // interpolated string: "{{" and "}}" are escapes, and a single '{' opens a hole that SkipHole consumes. A
    // non-verbatim string that is unterminated ends at its newline; an unterminated verbatim one ends at the input's end.
    // unterminated is set when a hole is malformed: it runs to the end of the input, or SkipHole cut it short at a
    // newline (the return value is then that newline), or a non-verbatim literal never closes after a hole that spanned
    // a line (the return value is then the hole's first newline, so the lines after it are read as code again).
    private static int SkipString(string s, int i, ref bool unterminated)
    {
        var verbatim = (i > 0 && s[i - 1] == '@') || (i > 1 && s[i - 1] == '$' && s[i - 2] == '@');
        var interpolated = (i > 0 && s[i - 1] == '$') || (i > 1 && s[i - 1] == '@' && s[i - 2] == '$');

        if (!verbatim)
        {
            var quotes = 1;
            while (i + quotes < s.Length && s[i + quotes] == '"') quotes++;
            if (quotes >= 3)
            {
                var close = s.IndexOf(new string('"', quotes), i + quotes, StringComparison.Ordinal);
                return close < 0 ? s.Length : close + quotes;
            }
            if (quotes == 2) return i + 2;                         // empty string ""
        }

        var k = i + 1;
        var holeNewline = -1;                                      // the first newline inside any hole of this literal
        while (k < s.Length)
        {
            var c = s[k];
            var next = k + 1 < s.Length ? s[k + 1] : '\0';
            if (c == '"')
            {
                if (verbatim && next == '"') { k += 2; continue; }
                return k + 1;
            }
            if (!verbatim && c == '\\') { k += 2; continue; }
            if (!verbatim && c == '\n') return Unclosed(k + 1, ref unterminated);
            if (interpolated && c == '{')
            {
                if (next == '{') { k += 2; continue; }
                var end = SkipHole(s, k + 1, verbatim, ref unterminated);
                if (unterminated && end < s.Length) return end;    // cut short at a newline: propagate as is
                if (holeNewline < 0)
                {
                    var nl = s.IndexOf('\n', k + 1, end - (k + 1));
                    if (nl >= 0) holeNewline = nl;
                }
                k = end;
                continue;
            }
            if (interpolated && c == '}' && next == '}') { k += 2; continue; }
            k++;
        }
        return verbatim ? s.Length : Unclosed(s.Length, ref unterminated);

        // A non-verbatim literal that never closes. After a hole that spanned a line, that hole was malformed: end the
        // literal at the hole's first newline instead of past the lines it swallowed.
        int Unclosed(int end, ref bool flag)
        {
            if (holeNewline < 0) return end;
            flag = true;
            return holeNewline;
        }
    }

    // Returns the index just past the '}' that closes an interpolation hole whose '{' was just before s[k]. Holes may
    // span newlines and may hold nested braces, comments, string literals (verbatim, interpolated or raw, recursively)
    // and char literals, all skipped whole so that a quote or brace inside one cannot end the hole. A ':' outside any
    // nested bracket starts the format clause, which is text up to the closing '}' ("::" is an alias qualifier, not a
    // format). The hole is malformed, and sets unterminated, when it never closes (the return value is the end of the
    // input) or when a nested non-verbatim string or char literal breaks at a newline (the return value is that newline).
    private static int SkipHole(string s, int k, bool verbatim, ref bool unterminated)
    {
        var depth = 0;                                             // nested (), [] and {}
        while (k < s.Length)
        {
            var c = s[k];
            var next = k + 1 < s.Length ? s[k + 1] : '\0';
            if (c == '"' || c == '\'')
            {
                var end = c == '"' ? SkipString(s, k, ref unterminated) : SkipChar(s, k);
                if (unterminated && end < s.Length) return end;
                if (end < s.Length && s[end - 1] == '\n') { unterminated = true; return end - 1; }
                k = end;
            }
            else if (c == '/' && next == '/')
            {
                var eol = s.IndexOf('\n', k);
                k = eol < 0 ? s.Length : eol;
            }
            else if (c == '/' && next == '*')
            {
                var close = s.IndexOf("*/", k + 2, StringComparison.Ordinal);
                k = close < 0 ? s.Length : close + 2;
            }
            else if (c == ':' && next == ':') k += 2;
            else if (c == ':' && depth == 0) return SkipFormat(s, k + 1, verbatim, ref unterminated);
            else if (c is '{' or '(' or '[') { depth++; k++; }
            else if (c is '}' or ')' or ']')
            {
                if (depth == 0 && c == '}') return k + 1;
                if (depth > 0) depth--;
                k++;
            }
            else k++;
        }
        unterminated = true;
        return s.Length;
    }

    // Returns the index just past the '}' that closes a format clause starting at s[k]. The clause is literal text: in
    // a non-verbatim string '\' escapes the next char, and a newline is malformed (unterminated, ending at the newline);
    // in a verbatim string "" is an escaped quote. Any other '"' ends the literal itself, so the clause stops before it.
    private static int SkipFormat(string s, int k, bool verbatim, ref bool unterminated)
    {
        while (k < s.Length)
        {
            var c = s[k];
            if (c == '}') return k + 1;
            if (c == '"')
            {
                if (verbatim && k + 1 < s.Length && s[k + 1] == '"') { k += 2; continue; }
                return k;
            }
            if (!verbatim && c == '\\') { k += 2; continue; }
            if (!verbatim && c == '\n') { unterminated = true; return k; }
            k++;
        }
        unterminated = true;
        return s.Length;
    }

    // Returns the index just past the char literal whose opening quote is s[i] (to the end of the line if unterminated).
    private static int SkipChar(string s, int i)
    {
        var k = i + 1;
        for (; k < s.Length && s[k] != '\'' && s[k] != '\n'; k++)
            if (s[k] == '\\') k++;
        return Math.Min(k + 1, s.Length);
    }

    // ------------------------------------------------------------------------------------------------ repo

    /// <summary>Walks up from the test output folder to the folder containing <c>MimVnaRetrieval.sln</c>.</summary>
    public static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MimVnaRetrieval.sln")))
                return dir.FullName;
        throw new DirectoryNotFoundException("MimVnaRetrieval.sln not found above " + AppContext.BaseDirectory);
    }
}
