using System.Reflection;
using MimVnaRetrieval.Tests.XmlDocs.Samples;

namespace MimVnaRetrieval.Tests.XmlDocs;

public class DocIdBuilderTests
{
    private const string N = "MimVnaRetrieval.Tests.XmlDocs.Samples.";
    private const string G = N + "DocIdSample`1";
    private const BindingFlags All = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static
                                     | BindingFlags.Public | BindingFlags.NonPublic;

    private static string[] Ids(IEnumerable<MemberInfo> members) =>
        members.Select(XmlDocCoverage.DocId).OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static string[] Sorted(params string[] ids) => ids.OrderBy(s => s, StringComparer.Ordinal).ToArray();

    // ---- T: ----

    [Fact]
    public void Type_plain_class() =>
        Assert.Equal("T:" + N + "DocIdPlain", XmlDocCoverage.DocId(typeof(DocIdPlain)));

    [Fact]
    public void Type_generic_class_has_backtick_arity() =>
        Assert.Equal("T:" + G, XmlDocCoverage.DocId(typeof(DocIdSample<>)));

    [Fact]
    public void Type_nested_types_are_joined_with_dot()
    {
        Assert.Equal("T:" + N + "DocIdPlain.Nested", XmlDocCoverage.DocId(typeof(DocIdPlain.Nested)));
        Assert.Equal("T:" + G + ".Inner", XmlDocCoverage.DocId(typeof(DocIdSample<>.Inner)));
        Assert.Equal("T:" + G + ".Inner2`1", XmlDocCoverage.DocId(typeof(DocIdSample<>.Inner2<>)));
    }

    [Fact]
    public void Type_enum_record_and_global_namespace_types()
    {
        Assert.Equal("T:" + N + "SampleEnum", XmlDocCoverage.DocId(typeof(SampleEnum)));
        Assert.Equal("T:" + N + "PositionalRecord", XmlDocCoverage.DocId(typeof(PositionalRecord)));
        // The top-level-statements Program type of the real assembly lives in the global namespace.
        Assert.Equal("T:Program", XmlDocCoverage.DocId(typeof(ServiceSetup).Assembly.GetType("Program")!));
    }

    // ---- M: constructors ----

    [Fact]
    public void Constructors_use_ctor_and_parameter_lists()
    {
        var ctors = typeof(DocIdSample<>).GetConstructors(BindingFlags.Instance | BindingFlags.Public);
        Assert.Equal(Sorted("M:" + G + ".#ctor", "M:" + G + ".#ctor(System.Int32)"), Ids(ctors));
    }

    [Fact]
    public void Static_constructor_is_cctor() =>
        Assert.Equal("M:" + G + ".#cctor", XmlDocCoverage.DocId(typeof(DocIdSample<>).TypeInitializer!));

    // ---- M: methods ----

    [Fact]
    public void Method_without_parameters_has_no_parentheses() =>
        Assert.Equal("M:" + G + ".Plain", XmlDocCoverage.DocId(typeof(DocIdSample<>).GetMethod("Plain")!));

    [Fact]
    public void Overloads_encode_arrays_ref_and_out()
    {
        var over = typeof(DocIdSample<>).GetMethods(All).Where(m => m.Name == "Over");
        Assert.Equal(Sorted(
            "M:" + G + ".Over(System.Int32)",
            "M:" + G + ".Over(System.String)",
            "M:" + G + ".Over(System.Int32[])",
            "M:" + G + ".Over(System.Int32[0:,0:])",
            "M:" + G + ".Over(System.Int32[][])",
            "M:" + G + ".Over(System.Int64@)"), Ids(over));
        Assert.Equal("M:" + G + ".Out(System.Int32@)", XmlDocCoverage.DocId(typeof(DocIdSample<>).GetMethod("Out")!));
    }

    [Fact]
    public void Generic_method_uses_double_backtick_arity_and_positions()
    {
        Assert.Equal("M:" + G + ".Map``1(System.Func{`0,``0})",
            XmlDocCoverage.DocId(typeof(DocIdSample<>).GetMethod("Map")!));
        Assert.Equal("M:" + G + ".Gen``2(``0,``1,System.Collections.Generic.Dictionary{``0,System.Collections.Generic.List{``1}})",
            XmlDocCoverage.DocId(typeof(DocIdSample<>).GetMethod("Gen")!));
    }

    [Fact]
    public void Type_parameters_of_nested_generic_types_continue_the_numbering()
    {
        Assert.Equal("M:" + G + ".Inner.Go(`0)", XmlDocCoverage.DocId(typeof(DocIdSample<>.Inner).GetMethod("Go")!));
        Assert.Equal("M:" + G + ".Inner2`1.Go(`0,`1,System.Collections.Generic.List{`0})",
            XmlDocCoverage.DocId(typeof(DocIdSample<>.Inner2<>).GetMethod("Go")!));
    }

    [Fact]
    public void Operators_use_op_names_and_conversions_append_the_return_type()
    {
        Assert.Equal("M:" + G + ".op_Addition(" + N + "DocIdSample{`0}," + N + "DocIdSample{`0})",
            XmlDocCoverage.DocId(typeof(DocIdSample<>).GetMethod("op_Addition")!));
        Assert.Equal("M:" + G + ".op_Implicit(" + N + "DocIdSample{`0})~System.Int32",
            XmlDocCoverage.DocId(typeof(DocIdSample<>).GetMethod("op_Implicit")!));
    }

    [Fact]
    public void Explicit_interface_implementations_replace_dots_with_hashes()
    {
        var explicitMethods = typeof(DocIdPlain).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(m => m.IsPrivate && m.IsFinal);
        Assert.Equal(Sorted(
            "M:" + N + "DocIdPlain.System#IDisposable#Dispose",
            "M:" + N + "DocIdPlain.System#Collections#Generic#IEnumerable{System#String}#GetEnumerator",
            "M:" + N + "DocIdPlain.System#Collections#IEnumerable#GetEnumerator"), Ids(explicitMethods));
    }

    // ---- P:, F:, E: ----

    [Fact]
    public void Property_field_const_and_event()
    {
        Assert.Equal("P:" + G + ".Prop", XmlDocCoverage.DocId(typeof(DocIdSample<>).GetProperty("Prop")!));
        Assert.Equal("F:" + G + ".Field", XmlDocCoverage.DocId(typeof(DocIdSample<>).GetField("Field")!));
        Assert.Equal("F:" + G + ".Const", XmlDocCoverage.DocId(typeof(DocIdSample<>).GetField("Const")!));
        Assert.Equal("E:" + G + ".Changed", XmlDocCoverage.DocId(typeof(DocIdSample<>).GetEvent("Changed")!));
    }

    [Fact]
    public void Indexer_includes_its_parameter_types() =>
        Assert.Equal("P:" + G + ".Item(System.Int32,System.String)",
            XmlDocCoverage.DocId(typeof(DocIdSample<>).GetProperty("Item")!));

    [Fact]
    public void Enum_member_is_a_field() =>
        Assert.Equal("F:" + N + "SampleEnum.One", XmlDocCoverage.DocId(typeof(SampleEnum).GetField("One")!));

    // ---- Round trip against the compiler ----

    [Fact]
    public void Every_entry_the_compiler_wrote_for_the_real_assembly_maps_back_to_a_member()
    {
        var xml = Path.Combine(AppContext.BaseDirectory, "MimVnaRetrieval.xml");
        var fromCompiler = XmlDocCoverage.LoadDocIds(xml);

        var asm = typeof(ServiceSetup).Assembly;
        var mine = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in asm.GetTypes())
        {
            mine.Add(XmlDocCoverage.DocId(t));
            foreach (var m in t.GetMembers(All))
                if (m.MemberType != MemberTypes.NestedType)
                    mine.Add(XmlDocCoverage.DocId(m));
        }

        var unmatched = fromCompiler.Where(id => !mine.Contains(id)).OrderBy(s => s).ToList();
        Assert.True(unmatched.Count == 0, "Compiler IDs with no matching member ID:\n" + string.Join("\n", unmatched));
    }

    // The other direction: every member the coverage check looks at must be found in the compiler's file under the ID
    // DocId builds, unless the checker itself does not require an entry for it (a lone implicit-looking parameterless
    // constructor, a positional-record property documented by <param>). A DocId that disagrees with the compiler would
    // otherwise make a documented member look missing, or hide behind an exemption.
    [Fact]
    public void Every_documented_member_the_coverage_check_looks_at_has_its_DocId_in_the_compiler_file()
    {
        var xml = Path.Combine(AppContext.BaseDirectory, "MimVnaRetrieval.xml");
        var fromCompiler = XmlDocCoverage.LoadDocIds(xml);
        var asm = typeof(ServiceSetup).Assembly;

        var checkedIds = new List<(string Id, bool EntryOptional)>();
        foreach (var t in XmlDocCoverage.CheckedTypes(asm))
        {
            checkedIds.Add((XmlDocCoverage.DocId(t), false));
            foreach (var m in XmlDocCoverage.CheckedMembers(t))
                checkedIds.Add((m.Id, m.EntryOptional));
        }

        var missing = checkedIds.Where(x => !x.EntryOptional && !fromCompiler.Contains(x.Id))
            .Select(x => x.Id).OrderBy(s => s, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, "Checked members whose DocId is not in MimVnaRetrieval.xml:\n" + string.Join("\n", missing));

        // Not vacuous: the file has plenty of entries and most of them belong to checked members.
        var hits = checkedIds.Count(x => fromCompiler.Contains(x.Id));
        Assert.True(hits > 100, $"Only {hits} checked members were found in MimVnaRetrieval.xml.");
    }
}
