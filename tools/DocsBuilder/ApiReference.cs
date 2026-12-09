using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DocsBuilder;

/// <summary>A problem that makes the whole XML doc file unusable (unreadable, not XML, no members).</summary>
internal sealed class ApiDocException : Exception
{
    public int Line { get; }
    public ApiDocException(string message, int line = 0) : base(message) => Line = line;
}

internal enum ApiMemberKind { Constructor, Property, Method, Field, Event }

/// <summary>One documented member, grouped under its declaring type.</summary>
internal sealed class ApiMember
{
    public required string Id { get; init; }
    public required ApiMemberKind Kind { get; init; }
    /// <summary>Name without parameters (a constructor is named after its type).</summary>
    public required string Name { get; init; }
    public string Signature { get; set; } = "";
    public string Anchor { get; set; } = "";
    /// <summary>For an operator (not a conversion), its metadata name such as <c>op_Equality</c>; otherwise null.
    /// The anchor is built from it, since symbols alone would make == and != (or + and -) collide.</summary>
    public string? OperatorName { get; init; }
    public int ParamCount { get; init; }
    public XElement? Doc { get; init; }
    public ApiType Type { get; set; } = null!;
}

/// <summary>One type page. Nested types are separate pages named <c>Outer.Inner</c>.</summary>
internal sealed class ApiType
{
    /// <summary>Full name as in the doc ID, without the <c>T:</c> prefix (for example <c>Demo.Core.Box`1</c>).</summary>
    public required string Key { get; init; }
    public string Namespace { get; set; } = "";
    /// <summary>Name without the namespace, dots kept for nested types (<c>Widget.Inner</c>, <c>Box`1</c>).</summary>
    public string Name { get; set; } = "";
    /// <summary>Readable name: <c>Box&lt;T&gt;</c>.</summary>
    public string Display { get; set; } = "";
    public string FileName { get; set; } = "";
    /// <summary>Type parameters of this type and every enclosing type.</summary>
    public int Arity { get; set; }
    public XElement? Doc { get; set; }
    public ApiType? Parent { get; set; }
    public List<ApiType> Nested { get; } = new();
    public List<ApiMember> Members { get; } = new();
    /// <summary>Site path of the page.</summary>
    public string Output => "api/" + FileName;
}

/// <summary>The API reference model parsed from the compiler's XML doc file (no reflection).</summary>
internal sealed class ApiReference
{
    public const string IndexOutput = "api/index.html";

    public IReadOnlyList<ApiType> Types { get; private set; } = Array.Empty<ApiType>();
    public Dictionary<string, ApiType> TypesByKey { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ApiMember> MembersById { get; } = new(StringComparer.Ordinal);
    /// <summary>Non-fatal problems (for example two types that would write the same file). Each fails the build.</summary>
    public List<string> Problems { get; } = new();

    private ApiReference() { }

    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["System.Int32"] = "int", ["System.Int64"] = "long", ["System.Int16"] = "short", ["System.UInt16"] = "ushort",
        ["System.UInt32"] = "uint", ["System.UInt64"] = "ulong", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte",
        ["System.Boolean"] = "bool", ["System.String"] = "string", ["System.Object"] = "object", ["System.Char"] = "char",
        ["System.Single"] = "float", ["System.Double"] = "double", ["System.Decimal"] = "decimal", ["System.Void"] = "void",
        ["System.IntPtr"] = "nint", ["System.UIntPtr"] = "nuint",
    };

    /// <summary>Reads and groups the doc file. Throws <see cref="ApiDocException"/> when it cannot be used at all.</summary>
    public static ApiReference Load(string path)
    {
        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex) { throw new ApiDocException("not a valid XML doc file: " + ex.Message, ex.LineNumber); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ApiDocException("cannot read the XML doc file: " + ex.Message); }

        var raw = new List<(char Kind, string Id, XElement El)>();
        var members = doc.Root?.Element("members");
        if (doc.Root?.Name.LocalName != "doc" || members == null) throw new ApiDocException("not a compiler XML doc file (expected <doc><members>)");
        foreach (var m in members.Elements("member"))
        {
            var name = (string?)m.Attribute("name");
            if (name == null || name.Length < 3 || name[1] != ':' || "TMPFE".IndexOf(name[0]) < 0) continue;
            raw.Add((name[0], name[2..], m));
        }
        if (raw.Count == 0) throw new ApiDocException("the XML doc file has no documented types or members");

        // Type keys: every T: entry, plus the declaring type of every member (a type may have no doc of its own).
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (kind, rest, _) in raw)
        {
            if (kind == 'T') keys.Add(rest);
            else if (SplitMember(rest) is { } sm) keys.Add(sm.DeclKey);
        }
        var sorted = keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var result = new ApiReference();
        var types = new List<ApiType>();
        foreach (var k in sorted)
        {
            var t = new ApiType { Key = k };
            types.Add(t);
            result.TypesByKey[k] = t;
        }
        // A type whose key starts with another type's key + '.' is nested in the longest such type.
        foreach (var t in types)
        {
            ApiType? parent = null;
            foreach (var p in types)
                if (!ReferenceEquals(p, t) && t.Key.StartsWith(p.Key + ".", StringComparison.Ordinal) && (parent == null || p.Key.Length > parent.Key.Length)) parent = p;
            t.Parent = parent;
            parent?.Nested.Add(t);
        }
        foreach (var t in types.OrderBy(t => t.Key.Length)) // parents first
        {
            var lastDot = t.Key.LastIndexOf('.');
            if (t.Parent == null)
            {
                t.Namespace = lastDot < 0 ? "" : t.Key[..lastDot];
                t.Name = lastDot < 0 ? t.Key : t.Key[(lastDot + 1)..];
            }
            else
            {
                t.Namespace = t.Parent.Namespace;
                t.Name = t.Parent.Name + "." + t.Key[(t.Parent.Key.Length + 1)..];
            }
            t.Arity = Regex.Matches(t.Name, "`(\\d+)").Sum(m => int.Parse(m.Groups[1].Value));
            t.Display = DisplayName(t.Name, t.Arity);
            t.FileName = SafeFileName(t.Name) + ".html";
        }
        foreach (var (kind, rest, el) in raw.Where(r => r.Kind == 'T'))
            result.TypesByKey[rest].Doc = el;

        foreach (var (kind, rest, el) in raw.Where(r => r.Kind != 'T'))
        {
            var sm = SplitMember(rest);
            if (sm == null) continue;
            var type = result.TypesByKey[sm.DeclKey];
            var member = BuildMember(kind, $"{kind}:{rest}", sm, type, el, result.TypesByKey);
            member.Type = type;
            type.Members.Add(member);
            result.MembersById[member.Id] = member;
        }

        foreach (var t in types)
        {
            t.Nested.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            t.Members.Sort((a, b) =>
            {
                var c = a.Kind.CompareTo(b.Kind);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = a.ParamCount.CompareTo(b.ParamCount);
                if (c == 0) c = string.CompareOrdinal(a.Signature, b.Signature);
                return c;
            });
            AssignAnchors(t);
        }

        // File names: one page per type, unique ignoring case, never index.html.
        var names = new Dictionary<string, ApiType>(StringComparer.OrdinalIgnoreCase) { ["index.html"] = null! };
        foreach (var t in types)
        {
            if (names.TryGetValue(t.FileName, out var other))
                result.Problems.Add(other == null
                    ? $"type {t.Namespace}.{t.Name} would be written to api/{t.FileName}, which is the API index"
                    : $"types {other.Namespace}.{other.Name} and {t.Namespace}.{t.Name} would both be written to api/{t.FileName}");
            else names[t.FileName] = t;
        }
        result.Types = types.OrderBy(t => t.Namespace, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return result;
    }

    /// <summary>Types grouped by namespace, both ordered by name.</summary>
    public IEnumerable<IGrouping<string, ApiType>> ByNamespace() => Types.GroupBy(t => t.Namespace);

    // ---- doc ID parsing ----

    private sealed record SplitId(string DeclKey, string Name, string? Params, string? Returns);

    private static SplitId? SplitMember(string rest)
    {
        string head = rest, tail = "";
        var paren = rest.IndexOf('(');
        if (paren >= 0) { head = rest[..paren]; tail = rest[(paren + 1)..]; }
        var dot = head.LastIndexOf('.');
        if (dot <= 0) return null;
        string? ps = null, ret = null;
        if (paren >= 0)
        {
            var close = tail.LastIndexOf(')');
            ps = close < 0 ? tail : tail[..close];
            if (close >= 0 && close + 1 < tail.Length && tail[close + 1] == '~') ret = tail[(close + 2)..];
        }
        return new SplitId(head[..dot], head[(dot + 1)..], ps, ret);
    }

    private static ApiMember BuildMember(char kind, string id, SplitId sm, ApiType type, XElement el, Dictionary<string, ApiType> known)
    {
        var simple = SimpleTypeName(type);
        var rawName = sm.Name;
        var methodArity = 0;
        var m = Regex.Match(rawName, "^(.*)``(\\d+)$");
        if (m.Success) { rawName = m.Groups[1].Value; methodArity = int.Parse(m.Groups[2].Value); }
        var isCtor = rawName is "#ctor" or "#cctor";
        var isConversion = kind == 'M' && ConversionPrefix(rawName) != null;
        var name = isCtor ? simple : MemberName(kind, rawName, sm.Returns, type.Arity, methodArity, known);

        var ptypes = sm.Params == null ? new List<TNode>() : IdTypeParser.ParseList(sm.Params);
        var parms = string.Join(", ", ptypes.Select(p => TypeText.Render(p, type.Arity, methodArity, known)));
        var generic = methodArity > 0 ? "<" + string.Join(", ", Enumerable.Range(0, methodArity).Select(i => MethodParamName(i, methodArity))) + ">" : "";

        var k = kind switch { 'M' when isCtor => ApiMemberKind.Constructor, 'M' => ApiMemberKind.Method, 'P' => ApiMemberKind.Property, 'F' => ApiMemberKind.Field, _ => ApiMemberKind.Event };
        var sig = k switch
        {
            ApiMemberKind.Constructor => (rawName == "#cctor" ? "static " : "") + name + "(" + parms + ")",
            ApiMemberKind.Property => sm.Params != null ? name + "[" + parms + "]" : name,
            // A conversion operator already names its target type, so it gets no "→ Type" suffix.
            ApiMemberKind.Method => name + generic + "(" + parms + ")" + (sm.Returns != null && !isConversion ? " → " + string.Join(", ", IdTypeParser.ParseList(sm.Returns).Select(r => TypeText.Render(r, type.Arity, methodArity, known))) : ""),
            _ => name,
        };
        var operatorName = kind == 'M' && OperatorSymbols.ContainsKey(rawName) ? rawName : null;
        return new ApiMember { Id = id, Kind = k, Name = name, Signature = sig, OperatorName = operatorName, ParamCount = ptypes.Count, Doc = el };
    }

    /// <summary>Overloadable operators: metadata name to the symbol written after <c>operator</c> (C# 14 compound assignments and C# 11 checked forms included).</summary>
    private static readonly Dictionary<string, string> OperatorSymbols = BuildOperatorSymbols();

    private static Dictionary<string, string> BuildOperatorSymbols()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["op_UnaryPlus"] = "+", ["op_UnaryNegation"] = "-", ["op_LogicalNot"] = "!", ["op_OnesComplement"] = "~",
            ["op_Increment"] = "++", ["op_Decrement"] = "--", ["op_True"] = "true", ["op_False"] = "false",
            ["op_Addition"] = "+", ["op_Subtraction"] = "-", ["op_Multiply"] = "*", ["op_Division"] = "/", ["op_Modulus"] = "%",
            ["op_BitwiseAnd"] = "&", ["op_BitwiseOr"] = "|", ["op_ExclusiveOr"] = "^",
            ["op_LeftShift"] = "<<", ["op_RightShift"] = ">>", ["op_UnsignedRightShift"] = ">>>",
            ["op_Equality"] = "==", ["op_Inequality"] = "!=",
            ["op_LessThan"] = "<", ["op_GreaterThan"] = ">", ["op_LessThanOrEqual"] = "<=", ["op_GreaterThanOrEqual"] = ">=",
        };
        // C# 11 checked operators (op_CheckedAddition ...) and C# 14 compound assignment (op_AdditionAssignment ...).
        foreach (var checkedName in new[] { "UnaryNegation", "Increment", "Decrement", "Addition", "Subtraction", "Multiply", "Division" })
            d["op_Checked" + checkedName] = "checked " + d["op_" + checkedName];
        // Compound assignment names differ from the plain ones for multiplication: op_Multiply, but op_MultiplicationAssignment
        // and op_CheckedMultiplicationAssignment. The checked form always uses the assignment spelling.
        foreach (var (assignName, baseName) in new[] { ("Increment", "Increment"), ("Decrement", "Decrement"), ("Addition", "Addition"), ("Subtraction", "Subtraction"),
                     ("Multiplication", "Multiply"), ("Division", "Division"), ("Modulus", "Modulus"), ("BitwiseAnd", "BitwiseAnd"), ("BitwiseOr", "BitwiseOr"),
                     ("ExclusiveOr", "ExclusiveOr"), ("LeftShift", "LeftShift"), ("RightShift", "RightShift"), ("UnsignedRightShift", "UnsignedRightShift") })
        {
            var symbol = d["op_" + baseName];
            var assigned = symbol is "++" or "--" ? symbol : symbol + "=";
            d["op_" + assignName + "Assignment"] = assigned;
            if (baseName is "Increment" or "Decrement" or "Addition" or "Subtraction" or "Multiply" or "Division")
                d["op_Checked" + assignName + "Assignment"] = "checked " + assigned;
        }
        return d;
    }

    /// <summary>"implicit operator" / "explicit operator" / "explicit operator checked" for a conversion operator metadata name, else null.</summary>
    private static string? ConversionPrefix(string rawName) => rawName switch
    {
        "op_Implicit" => "implicit operator",
        "op_Explicit" => "explicit operator",
        "op_CheckedExplicit" => "explicit operator checked",
        _ => null,
    };

    /// <summary>
    /// The readable member name: operators as <c>operator +</c>, conversions as <c>implicit operator Type</c>, an explicit
    /// implementation of a generic interface as <c>IEquatable&lt;Foo&gt;.Equals</c>; anything else keeps its doc-ID name with
    /// '#' turned into '.'. <paramref name="rawName"/> has no trailing <c>``n</c>.
    /// </summary>
    private static string MemberName(char kind, string rawName, string? returns, int typeArity, int methodArity, Dictionary<string, ApiType>? known)
    {
        if (kind == 'M')
        {
            if (ConversionPrefix(rawName) is { } conv)
            {
                var target = returns == null ? "" : string.Join(", ", IdTypeParser.ParseList(returns).Select(r => TypeText.Render(r, typeArity, methodArity, known)));
                return target.Length == 0 ? conv : conv + " " + target;
            }
            if (OperatorSymbols.TryGetValue(rawName, out var symbol)) return "operator " + symbol;
        }
        return ExplicitGenericInterfaceName(rawName, typeArity, methodArity, known) ?? rawName.Replace('#', '.');
    }

    /// <summary>
    /// Doc IDs write an explicit interface implementation as <c>System#IEquatable{N#Foo}#Equals</c>. When the interface is
    /// generic this returns <c>IEquatable&lt;Foo&gt;.Equals</c>; otherwise null (a non-generic one keeps its dotted full name).
    /// </summary>
    private static string? ExplicitGenericInterfaceName(string rawName, int typeArity, int methodArity, Dictionary<string, ApiType>? known)
    {
        if (rawName.IndexOf('{') < 0) return null;
        var depth = 0;
        var split = -1;
        for (var i = 0; i < rawName.Length; i++)
        {
            if (rawName[i] == '{') depth++;
            else if (rawName[i] == '}') depth--;
            else if (rawName[i] == '#' && depth == 0) split = i;
        }
        if (split <= 0 || split == rawName.Length - 1) return null;
        var iface = IdTypeParser.ParseList(rawName[..split].Replace('#', '.'));
        if (iface.Count != 1) return null;
        return TypeText.Render(iface[0], typeArity, methodArity, known) + "." + rawName[(split + 1)..];
    }

    private static string SimpleTypeName(ApiType t)
    {
        var last = t.Name[(t.Name.LastIndexOf('.') + 1)..];
        var tick = last.IndexOf('`');
        return tick < 0 ? last : last[..tick];
    }

    internal static string TypeParamName(int index, int total) => total <= 1 ? "T" : "T" + (index + 1);
    internal static string MethodParamName(int index, int total) => total <= 1 ? "TMethod" : "TMethod" + (index + 1);

    private static string DisplayName(string name, int total)
    {
        var idx = 0;
        var parts = new List<string>();
        foreach (var seg in name.Split('.'))
        {
            var tick = seg.IndexOf('`');
            if (tick < 0) { parts.Add(seg); continue; }
            var n = int.Parse(seg[(tick + 1)..]);
            parts.Add(seg[..tick] + "<" + string.Join(", ", Enumerable.Range(idx, n).Select(i => TypeParamName(i, total))) + ">");
            idx += n;
        }
        return string.Join('.', parts);
    }

    private static string SafeFileName(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
            sb.Append(c == '`' ? '-' : char.IsLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
        return sb.ToString();
    }

    private static void AssignAnchors(ApiType t)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in t.Members)
        {
            var prefix = m.Kind switch { ApiMemberKind.Constructor => "C", ApiMemberKind.Property => "P", ApiMemberKind.Method => "M", ApiMemberKind.Field => "F", _ => "E" };
            // An operator's signature starts with its name ("operator =="); swap in the metadata name so the anchor does
            // not depend on the symbol, which is all that tells == from != once the punctuation is replaced.
            var text = m.OperatorName != null ? m.OperatorName + m.Signature[m.Name.Length..] : m.Signature;
            var baseId = prefix + "_" + Regex.Replace(text, "[^A-Za-z0-9]+", "_").Trim('_');
            var id = baseId;
            for (var n = 2; !used.Add(id); n++) id = baseId + "_" + n;
            m.Anchor = id;
        }
    }

    // ---- type text from doc IDs ----

    internal abstract record TNode;
    internal sealed record TNamed(List<(string Name, List<TNode>? Args)> Segs) : TNode;
    internal sealed record TParam(int Index, bool Method) : TNode;
    internal sealed record TArray(TNode Elem, int Rank) : TNode;
    internal sealed record TRef(TNode Inner) : TNode;
    internal sealed record TPtr(TNode Inner) : TNode;
    /// <summary>A function pointer, doc-ID form <c>=FUNC:ReturnType(ParamType,...)</c>.</summary>
    internal sealed record TFunc(TNode Return, List<TNode> Params) : TNode;

    /// <summary>Parses the parameter-type syntax of doc IDs: <c>System.Func{``0,System.String}</c>, <c>System.Int32[]</c>, <c>System.String@</c>.</summary>
    internal sealed class IdTypeParser
    {
        private readonly string _s;
        private int _i;
        private IdTypeParser(string s) => _s = s;

        public static List<TNode> ParseList(string s)
        {
            var list = new List<TNode>();
            if (string.IsNullOrWhiteSpace(s)) return list;
            var p = new IdTypeParser(s);
            while (true)
            {
                list.Add(p.Parse());
                if (p._i < s.Length && s[p._i] == ',') { p._i++; continue; }
                break;
            }
            return list;
        }

        /// <summary>Reads <c>ReturnType(ParamType,...)</c> after <c>=FUNC:</c>. Lenient: a missing return type reads as void, a missing or unbalanced parameter list reads as far as it goes.</summary>
        private TNode ParseFunctionPointer()
        {
            TNode ret = _i >= _s.Length || "(),}".IndexOf(_s[_i]) >= 0
                ? new TNamed(new List<(string, List<TNode>?)> { ("System.Void", null) })
                : Parse();
            var parms = new List<TNode>();
            if (_i < _s.Length && _s[_i] == '(')
            {
                _i++;
                if (_i < _s.Length && _s[_i] != ')')
                {
                    while (true)
                    {
                        parms.Add(Parse());
                        if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                        break;
                    }
                }
                // Skip anything unreadable up to the closing parenthesis of this pointer.
                var depth = 0;
                while (_i < _s.Length && !(_s[_i] == ')' && depth == 0))
                {
                    if (_s[_i] == '(') depth++;
                    else if (_s[_i] == ')') depth--;
                    _i++;
                }
                if (_i < _s.Length) _i++;
            }
            return new TFunc(ret, parms);
        }

        private TNode Parse()
        {
            TNode node;
            if (string.CompareOrdinal(_s, _i, "=FUNC:", 0, 6) == 0)
            {
                _i += 6;
                node = ParseFunctionPointer();
            }
            else if (_i < _s.Length && _s[_i] == '`')
            {
                _i++;
                var method = false;
                if (_i < _s.Length && _s[_i] == '`') { method = true; _i++; }
                var start = _i;
                while (_i < _s.Length && char.IsDigit(_s[_i])) _i++;
                node = new TParam(_i > start ? int.Parse(_s[start.._i]) : 0, method);
            }
            else
            {
                var segs = new List<(string, List<TNode>?)>();
                while (true)
                {
                    var start = _i;
                    while (_i < _s.Length && "{},[]@*()~^!".IndexOf(_s[_i]) < 0) _i++;
                    var name = _s[start.._i];
                    List<TNode>? args = null;
                    if (_i < _s.Length && _s[_i] == '{')
                    {
                        _i++;
                        args = new List<TNode>();
                        while (true)
                        {
                            args.Add(Parse());
                            if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                            break;
                        }
                        if (_i < _s.Length && _s[_i] == '}') _i++;
                    }
                    segs.Add((name, args));
                    if (args != null && _i < _s.Length && _s[_i] == '.') { _i++; continue; }
                    break;
                }
                node = new TNamed(segs);
            }
            while (_i < _s.Length)
            {
                if (_s[_i] == '[')
                {
                    var close = _s.IndexOf(']', _i);
                    if (close < 0) close = _s.Length - 1;
                    var inner = _s[(_i + 1)..close];
                    node = new TArray(node, 1 + inner.Count(c => c == ','));
                    _i = close + 1;
                }
                else if (_s[_i] == '@') { node = new TRef(node); _i++; }
                else if (_s[_i] == '*') { node = new TPtr(node); _i++; }
                else break;
            }
            return node;
        }
    }

    /// <summary>Renders parsed doc-ID types as C#-style text: <c>int</c>, <c>List&lt;string&gt;</c>, <c>T</c>.</summary>
    internal static class TypeText
    {
        public static string Render(TNode n, int typeArity, int methodArity, Dictionary<string, ApiType>? known)
        {
            switch (n)
            {
                case TParam p: return p.Method ? MethodParamName(p.Index, methodArity) : TypeParamName(p.Index, typeArity);
                case TArray a: return Render(a.Elem, typeArity, methodArity, known) + "[" + new string(',', a.Rank - 1) + "]";
                case TRef r: return "ref " + Render(r.Inner, typeArity, methodArity, known);
                case TPtr p: return Render(p.Inner, typeArity, methodArity, known) + "*";
                case TFunc f: return "delegate*<" + string.Join(", ", f.Params.Append(f.Return).Select(x => Render(x, typeArity, methodArity, known))) + ">";
                case TNamed named: return RenderNamed(named, typeArity, methodArity, known);
                default: return "?";
            }
        }

        private static string RenderNamed(TNamed n, int ta, int ma, Dictionary<string, ApiType>? known)
        {
            string Args(List<TNode>? args) => args == null ? "" : "<" + string.Join(", ", args.Select(a => Render(a, ta, ma, known))) + ">";

            var comps = new List<(string Name, List<TNode>? Args)>();
            foreach (var (name, args) in n.Segs)
            {
                var parts = name.Split('.');
                for (var i = 0; i < parts.Length; i++) comps.Add((parts[i], i == parts.Length - 1 ? args : null));
            }
            if (known != null)
            {
                var key = new StringBuilder();
                for (var k = 0; k < comps.Count; k++)
                {
                    if (k > 0) key.Append('.');
                    key.Append(comps[k].Name);
                    if (comps[k].Args != null) key.Append('`').Append(comps[k].Args!.Count);
                    if (known.TryGetValue(key.ToString(), out var t))
                    {
                        var skip = t.Namespace.Length == 0 ? 0 : t.Namespace.Split('.').Length;
                        return string.Join('.', comps.Skip(skip).Select(c => c.Name + Args(c.Args)));
                    }
                }
            }
            var full = string.Join('.', comps.Select(c => c.Name));
            var last = comps[^1];
            if (full == "System.Nullable" && last.Args?.Count == 1) return Render(last.Args[0], ta, ma, known) + "?";
            if (full == "System.ValueTuple" && last.Args?.Count >= 2) return "(" + string.Join(", ", last.Args.Select(a => Render(a, ta, ma, known))) + ")";
            if (last.Args == null && Keywords.TryGetValue(full, out var kw)) return kw;
            return last.Name + Args(last.Args);
        }
    }

    /// <summary>The short readable label for a doc-ID type name ("Demo.Core.Box`1" gives "Box").</summary>
    internal static string ShortName(string idName)
    {
        var last = idName[(idName.LastIndexOf('.') + 1)..];
        var tick = last.IndexOf('`');
        return tick < 0 ? last : last[..tick];
    }

    /// <summary>
    /// The label for a member cref that is not in the reference: "Type.Member" (a constructor is just the type).
    /// <paramref name="kind"/> is the cref's prefix letter (M, P, F or E): only a method can be an operator. Type
    /// parameters are named from the declaring type's arity (summed over its nesting) and the method's <c>``n</c>.
    /// </summary>
    internal static string MemberShortLabel(char kind, string rest)
    {
        var sm = SplitMember(rest);
        if (sm == null) return ShortName(rest);
        var m = Regex.Match(sm.Name, "^(.*)``(\\d+)$");
        var raw = m.Success ? m.Groups[1].Value : sm.Name;
        var methodArity = m.Success ? int.Parse(m.Groups[2].Value) : 0;
        var typeArity = Regex.Matches(sm.DeclKey, "`(\\d+)").Sum(a => int.Parse(a.Groups[1].Value));
        var type = ShortName(sm.DeclKey);
        return raw is "#ctor" or "#cctor" ? type : type + "." + MemberName(kind, raw, sm.Returns, typeArity, methodArity, null);
    }
}
