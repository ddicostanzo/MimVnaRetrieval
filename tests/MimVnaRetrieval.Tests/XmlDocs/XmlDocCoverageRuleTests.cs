using System.Reflection;
using MimVnaRetrieval.Tests.XmlDocs.Samples;

namespace MimVnaRetrieval.Tests.XmlDocs;

// Rule tests: each runs the checker over sample types against the hand-written fixture SampleDocs.xml.
public class XmlDocCoverageRuleTests
{
    private const string N = "MimVnaRetrieval.Tests.XmlDocs.Samples.";
    private static readonly Assembly SampleAssembly = typeof(FullyDocumented).Assembly;
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "XmlDocs", "SampleDocs.xml");

    private const BindingFlags AllNested = BindingFlags.Public | BindingFlags.NonPublic;

    private static IEnumerable<Type> WithNested(Type t)
    {
        yield return t;
        foreach (var n in t.GetNestedTypes(AllNested))
            foreach (var x in WithNested(n))
                yield return x;
    }

    private static List<string> Run(params Type[] types) =>
        XmlDocCoverage.FindUndocumented(SampleAssembly, Fixture, types.SelectMany(WithNested));

    private static string[] OffenderIds(params Type[] types) =>
        Run(types).Select(o => o.Split(' ')[0]).OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static string[] Sorted(params string[] ids) => ids.OrderBy(s => s, StringComparer.Ordinal).ToArray();

    // ---- Inclusion: effective accessibility ----

    [Fact]
    public void Fully_documented_type_has_no_offenders() =>
        Assert.Empty(Run(typeof(FullyDocumented)));

    [Fact]
    public void Public_protected_internal_and_protected_internal_members_count_private_and_private_protected_do_not()
    {
        Assert.Equal(Sorted(
            "M:" + N + "AccessibilityMix.PubMethod",
            "M:" + N + "AccessibilityMix.ProtMethod",
            "M:" + N + "AccessibilityMix.IntMethod",
            "M:" + N + "AccessibilityMix.ProtIntMethod",
            "M:" + N + "AccessibilityMix.Touch",
            "F:" + N + "AccessibilityMix.PubField",
            "P:" + N + "AccessibilityMix.AutoProp",
            "E:" + N + "AccessibilityMix.Raised",
            "M:" + N + "AccessibilityMix.op_Addition(" + N + "AccessibilityMix," + N + "AccessibilityMix)"),
            OffenderIds(typeof(AccessibilityMix)));
    }

    [Fact]
    public void Undocumented_type_is_reported() =>
        Assert.Equal(new[] { "T:" + N + "NoTypeEntry" }, OffenderIds(typeof(NoTypeEntry)));

    [Fact]
    public void Public_members_of_an_internal_type_count_private_ones_do_not() =>
        Assert.Equal(Sorted("M:" + N + "InternalHolder.Pub", "M:" + N + "InternalHolder.Touch"),
            OffenderIds(typeof(InternalHolder)));

    [Fact]
    public void Nested_types_follow_effective_accessibility()
    {
        // Hidden is private, so it and its public member are out. Shown and the protected nested type are in.
        Assert.Equal(Sorted(
            "T:" + N + "WithNested.Shown",
            "M:" + N + "WithNested.Shown.M",
            "T:" + N + "WithNested.ProtNested",
            "M:" + N + "WithNested.ProtNested.M",
            "P:" + N + "WithNested.HiddenType"),
            OffenderIds(typeof(WithNested)));
    }

    [Fact]
    public void Declared_operator_counts_but_property_and_event_accessors_do_not()
    {
        var ids = OffenderIds(typeof(AccessibilityMix));
        Assert.Contains(ids, i => i.Contains(".op_Addition("));
        Assert.DoesNotContain(ids, i => i.Contains("get_") || i.Contains("set_") || i.Contains("add_") || i.Contains("remove_"));
    }

    [Fact]
    public void Overloads_and_generic_methods_are_reported_individually() =>
        Assert.Equal(Sorted("M:" + N + "Overloads.Do(System.String)", "M:" + N + "Overloads.Pick``1(``0)"),
            OffenderIds(typeof(Overloads)));

    [Fact]
    public void Offender_text_starts_with_the_doc_id_and_says_why()
    {
        var offender = Run(typeof(NoTypeEntry)).Single();
        Assert.StartsWith("T:" + N + "NoTypeEntry ", offender);
        Assert.Contains("no XML doc entry", offender);
    }

    [Fact]
    public void Without_a_type_filter_the_whole_assembly_is_checked() =>
        Assert.Contains(
            XmlDocCoverage.FindUndocumented(SampleAssembly, Fixture),
            o => o.StartsWith("T:" + N + "NoTypeEntry ", StringComparison.Ordinal));

    // ---- Exclusions ----

    [Fact]
    public void Compiler_generated_members_and_types_are_excluded()
    {
        // GeneratedMembers has a lambda cache class and async/local-function members with '<' in their names.
        var all = WithNested(typeof(GeneratedMembers)).ToList();
        Assert.Contains(all, t => t.Name.Contains('<'));
        Assert.Contains(typeof(GeneratedMembers).GetMembers(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly),
            m => m.Name.Contains('<'));
        Assert.Empty(Run(typeof(GeneratedMembers)));      // [CompilerGenerated] Synth() is excluded too
        Assert.Empty(Run(typeof(GeneratedType)));         // [CompilerGenerated] type and its public member
    }

    [Fact]
    public void Names_containing_an_angle_bracket_count_as_generated()
    {
        Assert.True(XmlDocCoverage.IsGeneratedName("<Clone>$"));
        Assert.True(XmlDocCoverage.IsGeneratedName("<>c__DisplayClass0_0"));
        Assert.False(XmlDocCoverage.IsGeneratedName("ToString"));
    }

    [Fact]
    public void Record_synthesized_members_are_excluded_but_handwritten_overrides_count()
    {
        // PositionalRecord has Equals/GetHashCode/ToString/PrintMembers/Deconstruct/<Clone>$/EqualityContract/==/!=;
        // none show up. RecordWithOverride's own ToString does.
        Assert.DoesNotContain(OffenderIds(typeof(PositionalRecord)), i => i.Contains("Equals") || i.Contains("GetHashCode")
            || i.Contains("ToString") || i.Contains("PrintMembers") || i.Contains("Deconstruct") || i.Contains("Clone")
            || i.Contains("EqualityContract") || i.Contains("op_Equality") || i.Contains("op_Inequality"));
        Assert.Equal(new[] { "M:" + N + "RecordWithOverride.ToString" }, OffenderIds(typeof(RecordWithOverride)));
    }

    [Fact]
    public void Enum_value__field_is_excluded() =>
        Assert.Equal(new[] { "F:" + N + "SampleEnum.Two" }, OffenderIds(typeof(SampleEnum)));

    [Fact]
    public void Top_level_statements_Program_type_is_excluded()
    {
        var program = typeof(ServiceSetup).Assembly.GetType("Program")!;
        var emptyDocs = Path.Combine(Path.GetTempPath(), "xmldoc-empty-" + Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(emptyDocs, "<doc><members></members></doc>");
        try
        {
            Assert.Empty(XmlDocCoverage.FindUndocumented(typeof(ServiceSetup).Assembly, emptyDocs, WithNested(program)));
        }
        finally { File.Delete(emptyDocs); }
    }

    [Fact]
    public void Parameterless_constructor_without_an_entry_is_excluded_only_when_it_is_the_only_constructor()
    {
        Assert.Empty(Run(typeof(ImplicitCtorOnly)));
        Assert.Empty(Run(typeof(AbstractImplicitCtor)));      // protected implicit constructor
        Assert.Empty(Run(typeof(ExplicitCtorOnly)));          // known blind spot: explicit looks like implicit
        Assert.Equal(Sorted("M:" + N + "TwoCtors.#ctor", "M:" + N + "TwoCtors.#ctor(System.Int32)"),
            OffenderIds(typeof(TwoCtors)));
    }

    // ---- Positional records ----

    [Fact]
    public void Positional_property_is_documented_only_by_a_param_tag_on_the_type()
    {
        // Documented has a <param> (and no P: entry); Undocumented has neither; Extra is not positional.
        var offenders = Run(typeof(PositionalRecord));
        Assert.Equal(Sorted("P:" + N + "PositionalRecord.Undocumented", "P:" + N + "PositionalRecord.Extra"),
            offenders.Select(o => o.Split(' ')[0]).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.Contains(offenders, o => o.StartsWith("P:" + N + "PositionalRecord.Undocumented ") && o.Contains("<param name=\"Undocumented\">"));
    }

    [Fact]
    public void A_property_entry_does_not_substitute_for_the_param_tag_on_a_record() =>
        Assert.Equal(new[] { "P:" + N + "ParamlessRecord.Name" }, OffenderIds(typeof(ParamlessRecord)));

    [Fact]
    public void A_property_matching_a_ctor_parameter_of_a_plain_class_needs_a_normal_entry() =>
        Assert.Empty(Run(typeof(NotARecord)));

    [Fact]
    public void A_record_without_a_generated_Deconstruct_is_not_positional_even_if_a_ctor_parameter_matches_a_property()
    {
        // NonPositionalRecord: <param Named> on the type does not document the property, a normal P: entry does.
        var offenders = Run(typeof(NonPositionalRecord));
        Assert.Equal(new[] { "P:" + N + "NonPositionalRecord.Named" }, offenders.Select(o => o.Split(' ')[0]).ToArray());
        Assert.DoesNotContain("positional", offenders.Single());
    }

    [Fact]
    public void A_handwritten_Deconstruct_does_not_make_a_record_positional() =>
        Assert.Equal(new[] { "P:" + N + "RecordWithHandwrittenDeconstruct.Name" }, OffenderIds(typeof(RecordWithHandwrittenDeconstruct)));

    [Fact]
    public void Only_the_constructor_matching_Deconstruct_exempts_properties()
    {
        // A is positional (documented by <param> only). Extra matches a parameter of another constructor, so it
        // needs its own P: entry, which the fixture has.
        Assert.Empty(Run(typeof(PositionalWithExtraCtor)));
    }

    [Fact]
    public void A_positional_record_struct_is_exempt_by_param_tag() =>
        Assert.Empty(Run(typeof(SampleRecordStruct)));

    // ---- Doc entry lookup ----

    [Fact]
    public void Doc_entries_expose_param_tags()
    {
        var entries = XmlDocCoverage.LoadDocEntries(Fixture);
        var rec = entries["T:" + N + "PositionalRecord"];
        Assert.Equal(new[] { "Documented" }, rec.Elements("param").Select(p => (string?)p.Attribute("name")).ToArray());
        Assert.Contains("T:" + N + "FullyDocumented", XmlDocCoverage.LoadDocIds(Fixture));
    }

    // ---- TypesDeclaredIn ----

    [Fact]
    public void TypesDeclaredIn_reads_declarations_from_source_and_ignores_comments()
    {
        var file = Path.Combine(Path.GetTempPath(), "xmldoc-src-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(file, """
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;

            // The class NoTypeEntry is documented elsewhere.
            /// <summary>An interface Overloads lives elsewhere too.</summary>
            /* class TwoCtors { } */
            public sealed record PositionalRecord(string Documented, int Undocumented);
            public class SampleBox<T> where T : class { }
            public static class WithNested { public class Shown { } }
            public enum SampleEnum : byte { One }
            public readonly record struct SampleRecordStruct(int V);
            [Serializable] public struct SampleStruct { }
            public interface ISampleInterface { }
            public abstract partial class ImplicitCtorOnly { }
            """);
        try
        {
            var names = XmlDocCoverage.TypesDeclaredIn(SampleAssembly, new[] { file }).Select(t => t.Name).OrderBy(s => s).ToArray();
            Assert.Equal(new[]
            {
                "ISampleInterface", "ImplicitCtorOnly", "PositionalRecord", "SampleBox`1", "SampleEnum",
                "SampleRecordStruct", "SampleStruct", "Shown", "WithNested"
            }.OrderBy(s => s).ToArray(), names);
        }
        finally { File.Delete(file); }
    }

    private static string[] DeclaredIn(string source)
    {
        var file = Path.Combine(Path.GetTempPath(), "xmldoc-src-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(file, source);
        try
        {
            return XmlDocCoverage.TypesDeclaredIn(SampleAssembly, new[] { file })
                .Select(t => XmlDocCoverage.DocId(t)).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void TypesDeclaredIn_does_not_return_a_same_named_type_of_another_namespace()
    {
        Assert.Equal(new[] { "T:" + N + "NoTypeEntry" }, DeclaredIn("""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class NoTypeEntry { }
            """));
        Assert.Equal(new[] { "T:" + N + "Other.NoTypeEntry" }, DeclaredIn("""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples.Other
            {
                public class NoTypeEntry { }
            }
            """));
    }

    [Fact]
    public void TypesDeclaredIn_reads_nested_block_namespaces_and_ignores_a_type_in_a_namespace_the_file_does_not_declare()
    {
        Assert.Equal(new[] { "T:" + N + "NoTypeEntry" }, DeclaredIn("""
            namespace MimVnaRetrieval.Tests.XmlDocs
            {
                namespace Samples
                {
                    public class NoTypeEntry { }
                }
            }
            """));
        Assert.Empty(DeclaredIn("""
            namespace Samples;
            public class NoTypeEntry { }
            """));
        Assert.Empty(DeclaredIn("public class NoTypeEntry { }"));
    }

    [Fact]
    public void TypesDeclaredIn_matches_the_enclosing_type_chain()
    {
        Assert.Equal(new[] { "T:" + N + "WithNested", "T:" + N + "WithNested.Shown" }, DeclaredIn("""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public static class WithNested { public class Shown { } }
            """));
        // Shown of OtherOuter (same namespace) is not Shown of WithNested.
        Assert.Equal(new[] { "T:" + N + "OtherOuter", "T:" + N + "OtherOuter.Shown" }, DeclaredIn("""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter
            {
                public class Shown { }
            }
            """));
        // A top-level declaration named Shown does not match a nested Shown.
        Assert.Empty(DeclaredIn("""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class Shown { }
            """));
    }

    [Fact]
    public void TypesDeclaredIn_is_not_confused_by_braces_in_strings_and_comments_or_by_member_bodies()
    {
        Assert.Equal(new[] { "T:" + N + "NoTypeEntry", "T:" + N + "OtherOuter", "T:" + N + "OtherOuter.Shown" }, DeclaredIn("""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples
            {
                // } stray brace in a comment
                public class OtherOuter
                {
                    private const string S = "} { \" }";
                    private const char C = '{';
                    public void M() { if (S.Length > 0) { var x = new { A = 1 }; } }
                    public class Shown { }
                }
                public class NoTypeEntry { /* { */ }
            }
            """));
    }

    [Fact]
    public void TypesDeclaredIn_finds_nested_and_top_level_types_of_a_real_source_file()
    {
        var realAssembly = typeof(ServiceSetup).Assembly;
        var mim = Path.Combine(XmlDocCoverage.FindRepoRoot(), "src", "MimVnaRetrieval", "Mim.cs");
        var types = XmlDocCoverage.TypesDeclaredIn(realAssembly, new[] { mim });
        Assert.Contains(types, t => t.Name == "TransferResult");
        Assert.All(types, t => Assert.Same(realAssembly, t.Assembly));
    }

    private static IEnumerable<string> EnclosingNames(Type t)
    {
        for (var x = t; x != null; x = x.DeclaringType) yield return x.Name;
    }

    [Fact]
    public void TypesDeclaredIn_over_all_real_source_files_finds_every_handwritten_non_delegate_type()
    {
        var realAssembly = typeof(ServiceSetup).Assembly;
        var files = Directory.GetFiles(Path.Combine(XmlDocCoverage.FindRepoRoot(), "src", "MimVnaRetrieval"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .ToList();
        var found = XmlDocCoverage.TypesDeclaredIn(realAssembly, files).ToHashSet();

        var missed = realAssembly.GetTypes()
            .Where(t => !EnclosingNames(t).Any(XmlDocCoverage.IsGeneratedName) && t.Name != "Program" && !t.IsSubclassOf(typeof(MulticastDelegate)))
            .Where(t => !found.Contains(t))
            .Select(t => XmlDocCoverage.DocId(t)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(missed.Count == 0, "Types the source scan did not find:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    // ---- TypesDeclaredIn: string-literal blanking (verbatim prefixes, interpolation holes) ----
    //
    // Fixtures sit in four-quote raw literals because they contain """. A phantom payload ("} class NoTypeEntry {")
    // is a field initializer inside OtherOuter, so that if the literal is mis-blanked the exposed '}' closes OtherOuter
    // and the phantom NoTypeEntry is declared at namespace scope, where a SampleAssembly type matches it.

    private static readonly string[] OuterOnly = { "T:" + N + "OtherOuter" };
    private static readonly string[] OuterAndNoTypeEntry = { "T:" + N + "NoTypeEntry", "T:" + N + "OtherOuter" };
    private static readonly string[] OuterAndExplicitCtorOnly = { "T:" + N + "ExplicitCtorOnly", "T:" + N + "OtherOuter" };

    [Theory]
    [InlineData("@")]
    [InlineData("$@")]
    [InlineData("@$")]
    public void A_verbatim_prefix_before_three_quotes_is_a_verbatim_string_not_a_raw_string(string prefix)
    {
        var source = """"
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = PFX"""abc"; }
            public class NoTypeEntry { }
            """".Replace("PFX", prefix);
        Assert.Equal(OuterAndNoTypeEntry, DeclaredIn(source));
    }

    [Fact]
    public void A_brace_and_declaration_inside_a_string_in_an_interpolation_hole_are_not_declared()
    {
        Assert.Equal(OuterOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $"{(x ? "} class NoTypeEntry {" : "b")}"; }
            """"));
    }

    [Fact]
    public void A_nested_interpolated_string_in_a_hole_is_skipped_and_a_later_declaration_is_found()
    {
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $"{$"{y}" + "} class NoTypeEntry {"}"; }
            public class ExplicitCtorOnly { }
            """"));
    }

    [Theory]
    [InlineData("$@")]
    [InlineData("@$")]
    public void A_verbatim_interpolated_string_hole_is_skipped_and_a_later_declaration_is_found(string prefix)
    {
        var source = """"
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = PFX"{(x ? "} class NoTypeEntry {" : "b")}"; }
            public class ExplicitCtorOnly { }
            """".Replace("PFX", prefix);
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(source));
    }

    [Fact]
    public void Inside_a_verbatim_interpolated_hole_two_quotes_are_an_empty_string_and_outside_it_they_are_an_escaped_quote()
    {
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $@"say ""hi"" {(x ? "" : "} class NoTypeEntry {")}"; }
            public class ExplicitCtorOnly { }
            """"));
    }

    [Fact]
    public void A_newline_inside_a_hole_does_not_end_an_interpolated_string()
    {
        // Line 2 closes the hole and the literal. If the literal ended at the newline, line 2 would be read as code,
        // its '}' would close OtherOuter and the string "} class NoTypeEntry {" after it would expose a phantom.
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter
            {
                string s = $"{(x ? "} class NoTypeEntry {" : "b")
                    }"; string t = "} class NoTypeEntry {";
            }
            public class ExplicitCtorOnly { }
            """"));
    }

    [Fact]
    public void Outside_a_hole_a_non_verbatim_interpolated_string_still_ends_at_a_newline()
    {
        Assert.Equal(OuterAndNoTypeEntry, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $"unterminated
            }
            public class NoTypeEntry { }
            """"));
    }

    [Fact]
    public void A_char_literal_holding_a_quote_inside_a_hole_does_not_end_the_string()
    {
        Assert.Equal(OuterOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $"{(c == '"' ? "} class NoTypeEntry {" : "")}"; }
            """"));
    }

    [Fact]
    public void Doubled_braces_outside_a_hole_are_text_not_a_scope()
    {
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $"{{ class NoTypeEntry }}"; string t = $"a}}b{{c"; }
            public class ExplicitCtorOnly { }
            """"));
    }

    [Fact]
    public void Raw_strings_and_interpolated_raw_strings_are_still_blanked()
    {
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter
            {
                string s = """} class NoTypeEntry {""";
                string t = $"""{(x ? "a" : "b")} } class NoTypeEntry { """;
                string u = """
                    } class NoTypeEntry {
                    """;
            }
            public class ExplicitCtorOnly { }
            """"));
    }

    [Theory]
    [InlineData("$\"{(x ? \"")]   // a string literal inside the hole breaks at the newline
    [InlineData("$\"{(c == '")]   // so does a char literal
    [InlineData("$\"{x")]         // the hole spans a line, but the literal never closes after it
    public void A_malformed_hole_ends_at_its_line_and_a_later_declaration_is_still_found(string literal)
    {
        // Line 2's '}' closes OtherOuter. A hole that ran on to it would hide that brace, and NoTypeEntry would be read
        // as nested in OtherOuter.
        var source = """"
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = LIT
            }
            public class NoTypeEntry { }
            """".Replace("LIT", literal);
        Assert.Equal(OuterAndNoTypeEntry, DeclaredIn(source));
    }

    [Fact]
    public void A_block_comment_inside_a_hole_is_skipped()
    {
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $"{x /* " */}"; }
            public class ExplicitCtorOnly { }
            """"));
    }

    [Fact]
    public void A_line_comment_inside_a_hole_is_skipped()
    {
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(""""
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter
            {
                string s = $"{x // }" } class NoTypeEntry {
                    }";
            }
            public class ExplicitCtorOnly { }
            """"));
    }

    [Theory]
    [InlineData("{d:dd MMM 'yy}")]          // an unmatched quote in a format clause is text
    [InlineData("{d:hh\\\\:mm}")]           // an escaped colon in the format
    [InlineData("{(x ? 'a' : 'b'):X}")]    // a ternary's colon inside parens is not the format colon
    [InlineData("{global::System.Int32.MaxValue}")]
    public void A_format_clause_is_text_up_to_the_closing_brace(string hole)
    {
        var source = """"
            namespace MimVnaRetrieval.Tests.XmlDocs.Samples;
            public class OtherOuter { string s = $"HOLE"; }
            public class ExplicitCtorOnly { }
            """".Replace("HOLE", hole);
        Assert.Equal(OuterAndExplicitCtorOnly, DeclaredIn(source));
    }

    [Theory]
    [InlineData("public class OtherOuter { string s = $\"{x /*")]
    [InlineData("public class OtherOuter { string s = $\"{x //")]
    [InlineData("public class OtherOuter { string s = $\"{d:")]
    [InlineData("public class OtherOuter { string s = $\"{d:x")]
    [InlineData("public class OtherOuter { string s = $@\"{d:\"\"")]
    [InlineData("public class OtherOuter { string s = $\"{(x ? \"")]
    [InlineData("public class OtherOuter { string s = $\"{")]
    [InlineData("public class OtherOuter { string s = $@\"{$\"{y}")]
    [InlineData("public class OtherOuter { string s = @\"abc")]
    [InlineData("public class OtherOuter { string s = $@\"a \"\"b {(x ? \"\" : \"")]
    [InlineData("public class OtherOuter { string s = \"\"\"abc")]
    [InlineData("public class OtherOuter { char c = '")]
    [InlineData("public class OtherOuter { string s = $\"{'")]
    [InlineData("public class OtherOuter { string s = $\"{(c == '\"'")]
    public void Malformed_or_unterminated_literals_never_throw(string tail)
    {
        var source = "namespace MimVnaRetrieval.Tests.XmlDocs.Samples;\n" + tail;
        Assert.NotNull(DeclaredIn(source));
        Assert.NotNull(DeclaredIn(source + "\n"));
    }

    [Fact]
    public void FindRepoRoot_returns_the_folder_holding_the_solution() =>
        Assert.True(File.Exists(Path.Combine(XmlDocCoverage.FindRepoRoot(), "MimVnaRetrieval.sln")));
}
