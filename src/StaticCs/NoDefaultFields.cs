using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace StaticCs;

internal static class NoDefaultFields
{
    internal static readonly DiagnosticDescriptor UninitializedMember = new(
        DiagId.UninitializedNoDefaultMember.ToIdString(),
        "Protected member must be initialized",
        "'{0}' of type '{1}' is not initialized on every constructor path",
        "StaticCs",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static void Check(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface))
            return;

        var fields = type.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(field => NoDefaultContract.Protects(field.Type))
            .Select(field => (Field: field, Storage: field.AssociatedSymbol ?? field))
            .Where(pair =>
                pair.Storage.DeclaringSyntaxReferences.Any(reference =>
                    NeedsInitialization(reference.GetSyntax(context.CancellationToken))
                )
            )
            .ToArray();

        if (fields.Length == 0)
            return;

        CheckConstructors(isStatic: true);
        CheckConstructors(isStatic: false);

        void CheckConstructors(bool isStatic)
        {
            var relevant = fields.Where(pair => pair.Field.IsStatic == isStatic).ToArray();
            if (relevant.Length == 0)
                return;

            var constructors = isStatic ? type.StaticConstructors : type.InstanceConstructors;
            bool hasExplicitConstructor = false;
            foreach (var constructor in constructors)
            {
                if (constructor.IsImplicitlyDeclared)
                    continue;

                foreach (var reference in constructor.DeclaringSyntaxReferences)
                {
                    hasExplicitConstructor = true;
                    var syntax = reference.GetSyntax(context.CancellationToken);
                    if (NoDefaultAnalyzer.IsUnsafe(syntax))
                        continue;

                    var model = context.Compilation.GetSemanticModel(syntax.SyntaxTree);
                    if (
                        syntax is ConstructorDeclarationSyntax { Initializer: { } initializer }
                        && initializer.ThisOrBaseKeyword.IsKind(SyntaxKind.ThisKeyword)
                        && model.GetSymbolInfo(initializer, context.CancellationToken).Symbol
                            is IMethodSymbol { IsImplicitlyDeclared: false }
                    )
                        continue;

                    var graph = ControlFlowGraph.Create(syntax, model, context.CancellationToken);
                    var flow = graph is null
                        ? null
                        : new ConstructorFlow(graph, context.CancellationToken);
                    foreach (var (field, storage) in relevant)
                    {
                        if (flow is null || flow.CanCompleteWithoutAssignment(field))
                            Report(
                                syntax switch
                                {
                                    ConstructorDeclarationSyntax declaration =>
                                        declaration.Identifier.GetLocation(),
                                    TypeDeclarationSyntax declaration =>
                                        declaration.Identifier.GetLocation(),
                                    _ => syntax.GetLocation(),
                                },
                                field,
                                storage
                            );
                    }
                }
            }

            // Structs' implicit parameterless constructor is checked at the creation site.
            if (!hasExplicitConstructor && (isStatic || type.IsReferenceType))
            {
                foreach (var (field, storage) in relevant)
                    Report(storage.Locations[0], field, storage);
            }
        }

        void Report(Location location, IFieldSymbol field, ISymbol storage) =>
            context.ReportDiagnostic(
                Diagnostic.Create(UninitializedMember, location, storage.Name, field.Type)
            );
    }

    private static bool NeedsInitialization(SyntaxNode syntax) =>
        syntax
            is (
                VariableDeclaratorSyntax { Initializer: null }
                or PropertyDeclarationSyntax { Initializer: null }
            )
        && !NoDefaultAnalyzer.IsUnsafe(syntax);

    private sealed class ConstructorFlow
    {
        private readonly ControlFlowGraph _graph;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<int, List<int>> _handlers = new();

        public ConstructorFlow(ControlFlowGraph graph, CancellationToken cancellationToken)
        {
            _graph = graph;
            _cancellationToken = cancellationToken;
            MapHandlers(graph.Root);
        }

        private void MapHandlers(ControlFlowRegion region)
        {
            if (region.Kind == ControlFlowRegionKind.TryAndCatch)
            {
                var tryEntry = region.NestedRegions[0].FirstBlockOrdinal;
                if (!_handlers.TryGetValue(tryEntry, out var handlers))
                    _handlers.Add(tryEntry, handlers = new List<int>());
                for (int i = 1; i < region.NestedRegions.Length; i++)
                    handlers.Add(region.NestedRegions[i].FirstBlockOrdinal);
            }

            foreach (var nested in region.NestedRegions)
                MapHandlers(nested);
        }

        public bool CanCompleteWithoutAssignment(IFieldSymbol field) =>
            CanCompleteWithoutAssignment(
                field,
                _graph.Root,
                new Dictionary<ControlFlowRegion, bool>()
            );

        private bool CanCompleteWithoutAssignment(
            IFieldSymbol field,
            ControlFlowRegion region,
            Dictionary<ControlFlowRegion, bool> finallyResults
        )
        {
            var pending = new Stack<int>();
            var visited = new HashSet<int>();
            var writes = new FieldWrites(field);
            pending.Push(region.FirstBlockOrdinal);
            while (pending.Count != 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var ordinal = pending.Pop();
                var block = _graph.Blocks[ordinal];
                if (!block.IsReachable || !visited.Add(ordinal))
                    continue;

                if (block.Kind == BasicBlockKind.Exit)
                    return true;

                // An exception may enter a handler before any assignments in its try region.
                if (_handlers.TryGetValue(ordinal, out var handlers))
                {
                    foreach (var handler in handlers)
                        pending.Push(handler);
                }

                foreach (var operation in block.Operations)
                    writes.Visit(operation);
                writes.Visit(block.BranchValue);
                if (writes.Assigned)
                {
                    writes.Assigned = false;
                    continue;
                }

                if (Follow(block.FallThroughSuccessor) || Follow(block.ConditionalSuccessor))
                    return true;
            }

            return false;

            bool Follow(ControlFlowBranch? branch)
            {
                if (branch is null)
                    return false;

                foreach (var finallyRegion in branch.FinallyRegions)
                {
                    if (!finallyResults.TryGetValue(finallyRegion, out var canComplete))
                    {
                        canComplete = CanCompleteWithoutAssignment(
                            field,
                            finallyRegion,
                            finallyResults
                        );
                        finallyResults.Add(finallyRegion, canComplete);
                    }
                    if (!canComplete)
                        return false;
                }

                if (branch.Destination is { } destination)
                {
                    if (
                        destination.Ordinal >= region.FirstBlockOrdinal
                        && destination.Ordinal <= region.LastBlockOrdinal
                    )
                        pending.Push(destination.Ordinal);
                    return false;
                }

                if (
                    region.Kind != ControlFlowRegionKind.Finally
                    || branch.Semantics != ControlFlowBranchSemantics.StructuredExceptionHandling
                )
                    return false;

                for (
                    var enclosing = branch.Source.EnclosingRegion;
                    enclosing is not null;
                    enclosing = enclosing.EnclosingRegion
                )
                {
                    if (
                        enclosing.Kind
                        is ControlFlowRegionKind.Finally
                            or ControlFlowRegionKind.Filter
                    )
                        return enclosing == region;
                }
                return false;
            }
        }

        private sealed class FieldWrites(IFieldSymbol field) : OperationWalker
        {
            public bool Assigned { get; set; }

            public override void Visit(IOperation? operation)
            {
                if (
                    Assigned
                    || operation
                        is IFlowAnonymousFunctionOperation
                            or ILocalFunctionOperation
                            or INameOfOperation
                )
                    return;

                var target = operation switch
                {
                    ISimpleAssignmentOperation assignment => assignment.Target,
                    IDeconstructionAssignmentOperation deconstruction => deconstruction.Target,
                    IArgumentOperation { Parameter.RefKind: RefKind.Out } argument =>
                        argument.Value,
                    _ => null,
                };
                if (target is not null && IsTarget(target, field))
                    Assigned = true;
                else
                    base.Visit(operation);
            }
        }

        private static bool IsTarget(IOperation target, IFieldSymbol field) =>
            target switch
            {
                ITupleOperation tuple => tuple.Elements.Any(element => IsTarget(element, field)),
                IInstanceReferenceOperation
                {
                    ReferenceKind: InstanceReferenceKind.ContainingTypeInstance
                } => !field.IsStatic && field.ContainingType.IsValueType,
                IFieldReferenceOperation reference => IsOwnInstance(reference)
                    && SymbolEqualityComparer.Default.Equals(reference.Field, field),
                IPropertyReferenceOperation reference => IsOwnInstance(reference)
                    && SymbolEqualityComparer.Default.Equals(
                        reference.Property,
                        field.AssociatedSymbol
                    ),
                _ => false,
            };

        private static bool IsOwnInstance(IMemberReferenceOperation reference) =>
            reference.Instance
                is null
                    or IInstanceReferenceOperation
                    {
                        ReferenceKind: InstanceReferenceKind.ContainingTypeInstance
                    };
    }
}
