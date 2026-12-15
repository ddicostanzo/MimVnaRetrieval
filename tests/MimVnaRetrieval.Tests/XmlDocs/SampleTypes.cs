using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

// Sample types for the XML-doc checker unit tests. They are never used by production code. The tests run the
// checker over these types against the hand-written fixture SampleDocs.xml, so what is (and is not) in the
// fixture is part of each test's setup.
//
// DocIdSample<T> carries real "///" comments on every member so that compiling this file with
// GenerateDocumentationFile reproduces the compiler's own IDs (that is how the expected IDs were verified).

namespace MimVnaRetrieval.Tests.XmlDocs.Samples
{
    /// <summary>Every member kind, for the doc-ID builder tests.</summary>
    public class DocIdSample<T>
    {
        /// <summary>Nested type in a generic type.</summary>
        public class Inner
        {
            /// <summary>Uses the outer type parameter.</summary>
            public void Go(T item) { }
        }

        /// <summary>Generic nested type in a generic type.</summary>
        public class Inner2<U>
        {
            /// <summary>Uses both type parameters.</summary>
            public void Go(T a, U b, List<T> c) { }
        }

        /// <summary>Static constructor.</summary>
        static DocIdSample() { }

        /// <summary>Parameterless constructor.</summary>
        public DocIdSample() { }

        /// <summary>Constructor with a parameter.</summary>
        public DocIdSample(int x) { }

        /// <summary>A field.</summary>
        public int Field;

        /// <summary>A constant.</summary>
        public const string Const = "x";

        /// <summary>A property.</summary>
        public int Prop { get; set; }

        /// <summary>An indexer.</summary>
        public int this[int i, string s] { get => i + s.Length; set { } }

        /// <summary>An event.</summary>
        public event EventHandler? Changed;

        /// <summary>No parameters.</summary>
        public void Plain() { Changed?.Invoke(this, EventArgs.Empty); }

        /// <summary>Overload: int.</summary>
        public void Over(int a) { }

        /// <summary>Overload: string.</summary>
        public void Over(string a) { }

        /// <summary>Overload: SZ array.</summary>
        public void Over(int[] a) { }

        /// <summary>Overload: rank-2 array.</summary>
        public void Over(int[,] a) { }

        /// <summary>Overload: jagged array.</summary>
        public void Over(int[][] a) { }

        /// <summary>Overload: ref.</summary>
        public void Over(ref long a) { }

        /// <summary>Out parameter.</summary>
        public void Out(out int a) { a = 0; }

        /// <summary>Generic method using the type parameter.</summary>
        public TOut Map<TOut>(Func<T, TOut> f) => f(default!);

        /// <summary>Generic method with two method type parameters.</summary>
        public void Gen<TA, TB>(TA a, TB b, Dictionary<TA, List<TB>> d) where TA : notnull { }

        /// <summary>Binary operator.</summary>
        public static DocIdSample<T> operator +(DocIdSample<T> a, DocIdSample<T> b) => a;

        /// <summary>Conversion operator (return type is part of the ID).</summary>
        public static implicit operator int(DocIdSample<T> a) => 0;
    }

    /// <summary>Non-generic type with a non-generic nested type and an explicit interface implementation.</summary>
    public class DocIdPlain : IDisposable, IEnumerable<string>
    {
        /// <summary>Nested type.</summary>
        public class Nested
        {
            /// <summary>Member of the nested type.</summary>
            public int Value;
        }

        /// <summary>Explicit implementation.</summary>
        void IDisposable.Dispose() { }

        /// <summary>Explicit generic-interface implementation.</summary>
        IEnumerator<string> IEnumerable<string>.GetEnumerator() { yield break; }

        /// <summary>Explicit non-generic implementation.</summary>
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { yield break; }
    }

    // ---- Rule-test samples (the fixture documents only part of each type) ----

    public class FullyDocumented
    {
        public FullyDocumented(int x) { }
        public int Field;
        public int Prop { get; set; }
        public event EventHandler? Raised;
        public void Method() { Raised?.Invoke(this, EventArgs.Empty); }
    }

    public class AccessibilityMix
    {
        public AccessibilityMix(int x) { }
        public void PubMethod() { }
        protected void ProtMethod() { }
        internal void IntMethod() { }
        protected internal void ProtIntMethod() { }
        private void PrivMethod() { }
        private protected void PrivProtMethod() { }
        public int PubField;
        public int AutoProp { get; set; }
        public event EventHandler? Raised;
        public static AccessibilityMix operator +(AccessibilityMix a, AccessibilityMix b) => a;
        // Silence "never used" for the private members; they exist to prove they are excluded.
        internal void Touch() { PrivMethod(); PrivProtMethod(); Raised?.Invoke(this, EventArgs.Empty); }
    }

    public class NoTypeEntry { }

    internal class InternalHolder
    {
        public void Pub() { }
        private void Priv() { }
        internal void Touch() => Priv();
    }

    public class WithNested
    {
        private class Hidden { public void M() { } }
        public class Shown { public void M() { } }
        protected class ProtNested { public void M() { } }
        internal static Type HiddenType => typeof(Hidden);
    }

    public sealed record PositionalRecord(string Documented, int Undocumented)
    {
        public string Extra { get; init; } = "";
    }

    public sealed record ParamlessRecord(string Name);

    public sealed record RecordWithOverride(string A)
    {
        public override string ToString() => A;
    }

    public sealed class NotARecord
    {
        public NotARecord(string name) { Name = name; }
        public string Name { get; }
    }

    public enum SampleEnum { One, Two }

    public class ImplicitCtorOnly { }

    public abstract class AbstractImplicitCtor { }

    public class ExplicitCtorOnly
    {
        public ExplicitCtorOnly() { }
    }

    public class TwoCtors
    {
        public TwoCtors() { }
        public TwoCtors(int x) { }
    }

    public class Overloads
    {
        public void Do(int a) { }
        public void Do(string a) { }
        public void Pick<TItem>(TItem item) { }
    }

    public class GeneratedMembers
    {
        [CompilerGenerated] public void Synth() { }

        public int[] Run() => Array.ConvertAll(new[] { 1, 2 }, x => x + 1);

        public async Task RunAsync() { await Task.Yield(); Local(); void Local() { } }
    }

    [CompilerGenerated]
    public class GeneratedType
    {
        public void M() { }
    }

    // Name-only sample types for the TypesDeclaredIn tests.
    public struct SampleStruct { public int X; }
    public interface ISampleInterface { }
    public class SampleBox<T> { }
    public readonly record struct SampleRecordStruct(int V);

    // A same-named type in the same namespace but another enclosing type (TypesDeclaredIn must tell them apart).
    public class OtherOuter
    {
        public class Shown { }
    }

    // Records for the positional-record rule. NonPositionalRecord has an ordinary constructor whose parameter names
    // match its properties but no compiler-generated Deconstruct, so nothing is exempt. PositionalWithExtraCtor is
    // positional on (A) only; the second constructor must not exempt Extra. RecordWithHandwrittenDeconstruct has a
    // Deconstruct that the compiler did not generate, so it is not positional either.
    public sealed record NonPositionalRecord
    {
        public NonPositionalRecord(string Named, string Listed) { this.Named = Named; this.Listed = Listed; }
        public string Named { get; }
        public string Listed { get; }
    }

    public sealed record PositionalWithExtraCtor(string A)
    {
        public PositionalWithExtraCtor(string Extra, int count) : this(Extra) { this.Extra = Extra + count; }
        public string Extra { get; init; } = "";
    }

    public sealed record RecordWithHandwrittenDeconstruct
    {
        public RecordWithHandwrittenDeconstruct(string Name) { this.Name = Name; }
        public string Name { get; }
        public void Deconstruct(out string name) { name = Name; }
    }
}

// Same type names as above in another namespace: the old name-only TypesDeclaredIn pulled these in too.
namespace MimVnaRetrieval.Tests.XmlDocs.Samples.Other
{
    public class NoTypeEntry { }

    public static class WithNested
    {
        public class Shown { }
    }
}
