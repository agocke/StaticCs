using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace StaticCs.Tests;

public class NoDefaultTests
{
    [Fact]
    public Task DefaultValuesAndArrayElements() =>
        Verify(
            """
            using StaticCs;

            [NoDefault] struct Token
            {
                public Token(int id) { }
            }

            [NoDefault] struct Initialized
            {
                public Initialized() { }
            }

            class C
            {
                Token Explicit() => {|STATICCS004:default(Token)|};
                Token Inferred() => {|STATICCS004:default|};
                Token ImplicitConstruction() => {|STATICCS004:new()|};
                Initialized UserConstructor() => new();
                int Ordinary() => default;
                Token[] Buffer(int n) => {|STATICCS004:new Token[n]|};
                Token[,] Matrix() => {|STATICCS004:new Token[1, 2]|};
                Token[,] EmptyMatrix(int n) => new Token[n, 0];
                Token[] Filled() => new[] { new Token(1) };
                Token[][] Jagged() => new Token[1][];
                T Generic<[NoDefault] T>() => {|STATICCS004:default|};
                T[] GenericBuffer<[NoDefault] T>(int size) => {|STATICCS004:new T[size]|};
                T NewGeneric<[NoDefault] T>() where T : new() => {|STATICCS004:new T()|};
                T NewReference<[NoDefault] T>() where T : class, new() => new T();
                unsafe Token UnsafeMember() => default;
                Token UnsafeBlock() { unsafe { return default; } }
                unsafe class UnsafeType { Token M() => default; }
            }
            """
        );

    [Fact]
    public Task NullCannotBeSuppliedAsAProtectedType() =>
        Verify(
            """
            using StaticCs;

            [NoDefault] class Token { }
            class C
            {
                Token Implicit() => {|STATICCS004:null|}!;
                Token Parenthesized() => ({|STATICCS004:null|});
                Token Nested() => (({|STATICCS004:null|})!);
                object ParenthesizedCast() => {|STATICCS004:(Token)(null)|};
                object Explicit() => {|STATICCS004:(Token)null!|};
                Token Coalesce(Token value) => value ?? {|STATICCS004:null|};
                Token[] Buffer() => {|STATICCS004:new Token[1]|};
                Token Conditional(bool pick, Token value) => pick ? {|STATICCS004:null|} : value;
                void Use(Token value) { }
                void Call() => Use({|STATICCS004:null|});
                bool Test(Token value) => value is null || value == null;
                object Ordinary() => null;
                unsafe Token Escape() => null;
            }
            """
        );

    [Fact]
    public Task SubstitutionsRequireAnAnnotatedParameterEvenInUnsafeCode() =>
        Verify(
            """
            using System;
            using StaticCs;

            [NoDefault] struct Token { }
            delegate Token TokenDelegate(Token value);
            class Open<T> { }
            class Allowed<[NoDefault] T> { }
            class Outer<T> { public class Inner<TInner> { } }
            class Initializer : System.Collections.IEnumerable
            {
                public void Add<T>(T value) { }
                public System.Collections.IEnumerator GetEnumerator() => throw new Exception();
            }
            class C : Open<{|STATICCS005:Token|}>
            {
                Open<{|STATICCS005:Token|}> Direct() => throw new Exception();
                Allowed<Token> Accepted() => new();
                Allowed<int> Ordinary() => new();
                Outer<{|STATICCS005:Token|}>.Inner<{|STATICCS005:Token|}> Nested() => throw new Exception();
                {|STATICCS005:Token?|} Nullable() => null;
                {|STATICCS005:(Token, int)|} Tuple() => throw new Exception();
                {|STATICCS005:(int, int, int, int, int, int, int, Token)|} LongTuple() => throw new Exception();
                object InferredTuple(Token value) => {|STATICCS005:(value, 0)|};
                static T Identity<T>(T value) => value;
                static T Forward<[NoDefault] T>(T value) => value;
                T BadForward<[NoDefault] T>(T value) => {|STATICCS005:Identity|}(value);
                T GoodForward<[NoDefault] T>(T value) => Forward(value);
                Token Inferred(Token value) => {|STATICCS005:Identity|}(value);
                TokenDelegate Group() => {|STATICCS005:Identity|};
                TokenDelegate ExplicitGroup() => Identity<{|STATICCS005:Token|}>;
                Initializer ImplicitCall(Token value) => new Initializer { {|STATICCS005:value|} };
                unsafe Token Explicit(Token value) => Identity<{|STATICCS005:Token|}>(value);
            }
            """
        );

    [Fact]
    public Task ConstructorsMustInitializeProtectedFieldsOnEveryNormalPath() =>
        Verify(
            """
            using StaticCs;

            [NoDefault] struct Token { public Token(int id) { } }

            class Implicit
            {
                public Token {|STATICCS006:Missing|};
                public static Token {|STATICCS006:StaticMissing|};
                public Token Initialized = new Token(1);
            }

            class Paths
            {
                readonly Token field;
                public Token Property { get; }

                public Paths(bool choose)
                {
                    if (choose) { field = new Token(1); Property = field; }
                    else { field = new Token(2); Property = field; }
                }

                public Paths() : this(true) { }

                public {|#0:Paths|}(Token other, bool choose)
                {
                    if (choose) { field = other; Property = other; }
                }
            }

            class Other
            {
                public Token Field;
                public {|STATICCS006:Other|}(Other other, Token value) { other.Field = value; }
            }

            class Flow
            {
                readonly Token field;
                static Token shared;
                static Flow() { shared = new Token(3); }

                public Flow(Token value)
                {
                    try { return; } finally { field = value; }
                }

                public Flow(bool stop)
                {
                    if (stop) throw new System.Exception();
                    field = new Token(1);
                    try { } catch { }
                }

                public {|STATICCS006:Flow|}(int id)
                {
                    try { field = new Token(id); }
                    catch { }
                }

                public unsafe Flow() { }
            }

            class {|STATICCS006:Primary|}(int id)
            {
                public Token Field;
                public Token Initialized = new Token(id);
            }

            record Record(Token Value)
            {
                public Record(Token value, int id) : this(value) { }
            }
            """,
            DiagnosticResult
                .CompilerError("STATICCS006")
                .WithLocation(0)
                .WithArguments("field", "Token"),
            DiagnosticResult
                .CompilerError("STATICCS006")
                .WithLocation(0)
                .WithArguments("Property", "Token")
        );

    [Fact]
    public Task StructStorageAlsoRequiresInitialization() =>
        Verify(
            """
            using StaticCs;

            [NoDefault] struct Token { public Token(int id) { } }

            struct Wrapper<[NoDefault] T>
            {
                public T Value;
                public Wrapper(T value) { Value = value; }
            }

            struct Value
            {
                public Token Token;
                public {|STATICCS006:Value|}(int id) { }
                public Value(Token token) : this() { Token = token; }
            }

            class C
            {
                Wrapper<Wrapper<Token>> Nested() => {|STATICCS004:default|};
                Wrapper<int> Ordinary() => default;
                Value New() => {|STATICCS004:new Value()|};
                Value[] Array() => {|STATICCS004:new Value[1]|};
            }
            """
        );

    [Fact]
    public async Task RecognizesTheAttributeFromAReferencedAssembly()
    {
        var test = CreateTest(
            """
            class C
            {
                Token Default() => {|STATICCS004:default|};
                Token Allowed(Token token) => Library.Accept(token);
                Token Rejected(Token token) => Library.{|STATICCS005:Reject|}(token);
            }
            """
        );
        var references = await test.ReferenceAssemblies.ResolveAsync(
            LanguageNames.CSharp,
            CancellationToken.None
        );
        var dependency = CSharpCompilation.Create(
            "Library",
            new[]
            {
                CSharpSyntaxTree.ParseText(File.ReadAllText(AttributePath())),
                CSharpSyntaxTree.ParseText(
                    """
                    using StaticCs;
                    [NoDefault] public struct Token { }
                    public static class Library
                    {
                        public static T Accept<[NoDefault] T>(T value) => value;
                        public static T Reject<T>(T value) => value;
                    }
                    """
                ),
            },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var image = new MemoryStream();
        var result = dependency.Emit(image);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        test.TestState.AdditionalReferences.Add(MetadataReference.CreateFromImage(image.ToArray()));
        await test.RunAsync();
    }

    private static Task Verify(string source, params DiagnosticResult[] diagnostics)
    {
        var test = CreateTest(source);
        test.ExpectedDiagnostics.AddRange(diagnostics);
        return test.RunAsync();
    }

    private static SuppressorTest<NoDefaultAnalyzer> CreateTest(string source)
    {
        var test = new SuppressorTest<NoDefaultAnalyzer>
        {
            TestCode = source,
            ReferenceAssemblies = ReferenceAssemblies.Net.Net60,
            TestBehaviors = TestBehaviors.SkipSuppressionCheck,
        };
        test.TestState.Sources.Add(File.ReadAllText(AttributePath()));
        return test;
    }

    private static string AttributePath([CallerFilePath] string path = "") =>
        Path.Combine(path, "../../../src/StaticCs.ContentFiles/NoDefaultAttribute.cs");
}
