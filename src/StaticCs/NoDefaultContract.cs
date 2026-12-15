using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace StaticCs;

internal static class NoDefaultContract
{
    public static bool IsMarked(ISymbol symbol)
    {
        foreach (var candidate in symbol.GetAttributes())
        {
            // Package content files define a separate copy of the attribute in each consumer.
            if (
                candidate.AttributeClass
                    is { MetadataName: "NoDefaultAttribute", ContainingType: null } attribute
                && attribute.ContainingNamespace
                    is { Name: "StaticCs", ContainingNamespace.IsGlobalNamespace: true }
            )
                return true;
        }

        return false;
    }

    private static readonly ImmutableHashSet<INamedTypeSymbol> EmptyLayouts =
        ImmutableHashSet.Create<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    public static bool Protects(ITypeSymbol type) =>
        Protects(type, substitutions: null, EmptyLayouts);

    private static bool Protects(
        ITypeSymbol type,
        Substitution? substitutions,
        ImmutableHashSet<INamedTypeSymbol> layouts
    )
    {
        if (type is ITypeParameterSymbol parameter)
        {
            for (var scope = substitutions; scope is not null; scope = scope.Outer)
            {
                for (
                    INamedTypeSymbol? current = scope.Type;
                    current is not null;
                    current = current.ContainingType
                )
                {
                    if (
                        SymbolEqualityComparer.Default.Equals(
                            parameter.ContainingSymbol,
                            current.OriginalDefinition
                        )
                    )
                    {
                        // An argument comes from the caller's layout, not from this struct's fields.
                        return Protects(
                            current.TypeArguments[parameter.Ordinal],
                            scope.Outer,
                            scope.Layouts
                        );
                    }
                }
            }

            return IsMarked(parameter);
        }

        if (IsMarked(type))
            return true;

        if (
            type is not INamedTypeSymbol { TypeKind: TypeKind.Struct } named
            || named.OriginalDefinition.SpecialType != SpecialType.None
        )
            return false;

        var definition = named.OriginalDefinition;
        if (layouts.Contains(definition))
            return false;

        var scopeForFields = new Substitution(named, substitutions, layouts);
        var fieldLayouts = layouts.Add(definition);
        foreach (var member in definition.GetMembers())
        {
            if (
                member is IFieldSymbol { IsStatic: false } field
                && Protects(field.Type, scopeForFields, fieldLayouts)
            )
                return true;
        }

        return false;
    }

    private sealed class Substitution(
        INamedTypeSymbol type,
        Substitution? outer,
        ImmutableHashSet<INamedTypeSymbol> layouts
    )
    {
        public INamedTypeSymbol Type { get; } = type;
        public Substitution? Outer { get; } = outer;
        public ImmutableHashSet<INamedTypeSymbol> Layouts { get; } = layouts;
    }
}
