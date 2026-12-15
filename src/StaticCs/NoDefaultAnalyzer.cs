using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace StaticCs;

[DiagnosticAnalyzer("C#")]
public sealed class NoDefaultAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor DefaultCreation = new(
        DiagId.NoDefaultInSafeContext.ToIdString(),
        "Default value requires an unsafe context",
        "Creating a default value of '{0}' requires an unsafe context",
        "StaticCs",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor TypeArgument = new(
        DiagId.NoDefaultTypeArgument.ToIdString(),
        "Type parameter must be marked NoDefault",
        "Type argument '{0}' requires type parameter '{1}' to be marked [NoDefault]",
        "StaticCs",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DefaultCreation, TypeArgument, NoDefaultFields.UninitializedMember);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics
        );
        context.RegisterOperationAction(
            CheckCreation,
            OperationKind.DefaultValue,
            OperationKind.Conversion,
            OperationKind.ObjectCreation,
            OperationKind.TypeParameterObjectCreation,
            OperationKind.ArrayCreation
        );
        context.RegisterSyntaxNodeAction(
            CheckTypeArguments,
            SyntaxKind.GenericName,
            SyntaxKind.NullableType,
            SyntaxKind.TupleType,
            SyntaxKind.TupleExpression
        );
        context.RegisterOperationAction(
            CheckInferredMethodTypeArguments,
            OperationKind.Invocation,
            OperationKind.MethodReference
        );
        context.RegisterSymbolAction(NoDefaultFields.Check, SymbolKind.NamedType);
    }

    private static void CheckCreation(OperationAnalysisContext context)
    {
        var operation = context.Operation;
        var type = operation switch
        {
            IDefaultValueOperation { IsImplicit: false } => operation.Type,
            IConversionOperation conversion when ProducesNull(conversion) => operation.Type,
            IObjectCreationOperation
            {
                Constructor: { IsImplicitlyDeclared: true, ContainingType.IsValueType: true }
            } => operation.Type,
            ITypeParameterObjectCreationOperation { Type.IsReferenceType: false } => operation.Type,
            IArrayCreationOperation { Type: IArrayTypeSymbol array, Initializer: null } creation
                when !creation.DimensionSizes.Any(size =>
                    size.ConstantValue is { HasValue: true, Value: 0 }
                ) => array.ElementType,
            _ => null,
        };

        if (type is not null && NoDefaultContract.Protects(type) && !IsUnsafe(operation.Syntax))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(DefaultCreation, operation.Syntax.GetLocation(), type)
            );
        }
    }

    private static bool ProducesNull(IConversionOperation conversion)
    {
        if (
            conversion.Conversion.IsUserDefined
            || conversion.Operand
                is not ILiteralOperation { ConstantValue: { HasValue: true, Value: null } }
        )
            return false;

        // A built-in null test does not supply a null value to user code.
        return conversion.Parent
            is not (
                IIsPatternOperation
                or IPatternOperation
                or IBinaryOperation
                {
                    OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals,
                    OperatorMethod: null
                }
            );
    }

    private static void CheckTypeArguments(SyntaxNodeAnalysisContext context)
    {
        var node = context.Node;
        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
        if (
            node is TupleExpressionSyntax
            && IsDeconstructionTarget(model.GetOperation(node, cancellationToken))
        )
            return;

        var symbol = node is SimpleNameSyntax name
            ? model.GetSymbolInfo(name, cancellationToken).Symbol
            : model.GetTypeInfo(node, cancellationToken).Type;

        switch (symbol)
        {
            case IMethodSymbol { IsGenericMethod: true } method:
                Check(method.TypeArguments, method.TypeParameters);
                break;
            case INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } type:
                type = type.TupleUnderlyingType ?? type;
                var isTuple = node is TupleTypeSyntax or TupleExpressionSyntax;
                do
                {
                    // Tuples of more than seven elements encode the remaining elements as a nested tuple.
                    var rest =
                        isTuple && type.TypeArguments.Length == 8
                            ? type.TypeArguments[7] as INamedTypeSymbol
                            : null;
                    if (rest is not { IsTupleType: true })
                    {
                        Check(type.TypeArguments, type.TypeParameters);
                        break;
                    }
                    Check(type.TypeArguments.RemoveAt(7), type.TypeParameters);
                    type = rest.TupleUnderlyingType ?? rest;
                } while (true);
                break;
        }

        void Check(
            ImmutableArray<ITypeSymbol> arguments,
            ImmutableArray<ITypeParameterSymbol> parameters
        ) => ReportTypeArguments(arguments, parameters, node, context.ReportDiagnostic);
    }

    private static bool IsDeconstructionTarget(IOperation? operation)
    {
        while (operation?.Parent is ITupleOperation tuple)
            operation = tuple;
        return operation?.Parent is IDeconstructionAssignmentOperation deconstruction
            && deconstruction.Target == operation;
    }

    private static void CheckInferredMethodTypeArguments(OperationAnalysisContext context)
    {
        var method = context.Operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IMethodReferenceOperation methodReference => methodReference.Method,
            _ => null,
        };
        if (method is not { IsGenericMethod: true })
            return;

        var syntax = context.Operation.Syntax;
        if (syntax is InvocationExpressionSyntax invocationSyntax)
            syntax = invocationSyntax.Expression;
        if (syntax is MemberAccessExpressionSyntax access)
            syntax = access.Name;
        else if (syntax is MemberBindingExpressionSyntax binding)
            syntax = binding.Name;

        if (syntax is not GenericNameSyntax)
            ReportTypeArguments(
                method.TypeArguments,
                method.TypeParameters,
                syntax,
                context.ReportDiagnostic
            );
    }

    private static void ReportTypeArguments(
        ImmutableArray<ITypeSymbol> arguments,
        ImmutableArray<ITypeParameterSymbol> parameters,
        SyntaxNode node,
        Action<Diagnostic> report
    )
    {
        for (var i = 0; i < arguments.Length; i++)
        {
            if (
                !NoDefaultContract.IsMarked(parameters[i])
                && NoDefaultContract.Protects(arguments[i])
            )
            {
                var location = node is GenericNameSyntax generic
                    ? generic.TypeArgumentList.Arguments[i].GetLocation()
                    : node.GetLocation();
                report(Diagnostic.Create(TypeArgument, location, arguments[i], parameters[i].Name));
            }
        }
    }

    internal static bool IsUnsafe(SyntaxNode node) =>
        node.AncestorsAndSelf()
            .Any(n =>
                n is UnsafeStatementSyntax
                || n.ChildTokens().Any(token => token.IsKind(SyntaxKind.UnsafeKeyword))
            );
}
