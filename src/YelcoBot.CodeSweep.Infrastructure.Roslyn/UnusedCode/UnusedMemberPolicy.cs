using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Decides which fields, constants, properties, indexers and events may be removed when nothing references them.
    /// Fixed exclusions: enum values, record parameters and their properties, backing fields, extern / partial members,
    /// VB WithEvents variables and Default properties,
    /// fields of structs and StructLayout types (also auto-properties and field-like events there), fields and
    /// properties of data types (<see cref="UnusedCodePolicy.IsDataType"/>), names in inactive #if code or in a cref.
    /// Override, abstract and virtual members, interface members and implementations are not removed one by one: they go
    /// with their group (<see cref="MemberGroups"/>). Names count only in the projects that can use the member (<see cref="NameLookup"/>).
    /// </summary>
    internal static class UnusedMemberPolicy
    {
        public static bool IsRemovableKind(ISymbol member)
        {
            if (member is not (IFieldSymbol or IPropertySymbol or IEventSymbol) || member.IsImplicitlyDeclared)
                return false;

            if (member.ContainingType is not { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Module })
                return false;

            if (member.IsOverride || member.IsAbstract || member.IsVirtual || member.IsExtern)
                return false;

            if (member is IFieldSymbol { AssociatedSymbol: not null } or IFieldSymbol { IsFixedSizeBuffer: true })
                return false;

            if (member is IPropertySymbol property && (property.IsWithEvents || IsDefaultProperty(property)))
                return false;

            if (member.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is CSSyntax.ParameterSyntax))
                return false;

            if (UnusedCodePolicy.IsDeclaredPartial(member) || UnusedCodePolicy.ImplementsInterfaceMember(member))
                return false;

            return !(UnusedCodePolicy.HasFieldLayout(member.ContainingType) && StoresData(member));
        }

        /// <summary>The configurable protections (frameworks, attributes, strings, markup) and the fixed ones (#if, cref, data types).</summary>
        public static bool IsProtected(ISymbol member, SweepOptions options, NameLookup names)
        {
            if (names.InDisabledCode(member) || names.InCref(member))
                return true;

            if (member is not IEventSymbol && UnusedCodePolicy.IsDataType(member.ContainingType, names))
                return true;

            if (options.UnusedMethodsProtectFrameworkEntryPoints && IsFrameworkMember(member))
                return true;

            if (options.UnusedMethodsProtectAttributed && UnusedCodePolicy.HasMeaningfulAttribute(member))
                return true;

            if (options.UnusedMethodsProtectStringReferences && names.InStrings(member))
                return true;

            return options.UnusedMethodsProtectMarkupReferences && names.InMarkup(member);
        }

        /// <summary>
        /// The initializer is a constant, default, typeof, nameof or a lambda: removing it runs nothing less.
        /// Calls, new, await, property reads (which may run code) and anything else keep the member.
        /// </summary>
        public static bool IsSafeInitializer(SyntaxNode? value, SemanticModel model, CancellationToken cancellationToken)
        {
            if (value == null)
                return true;

            if (model.GetConstantValue(value, cancellationToken).HasValue)
                return true;

            return value is CSSyntax.DefaultExpressionSyntax
                or CSSyntax.TypeOfExpressionSyntax
                or CSSyntax.AnonymousFunctionExpressionSyntax
                or VBSyntax.GetTypeExpressionSyntax
                or VBSyntax.LambdaExpressionSyntax
                || value is CSSyntax.LiteralExpressionSyntax literal && literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.DefaultLiteralExpression);
        }

        /// <summary>Unity serializes public fields and [SerializeField] ones; controllers, pages and components bind non-private properties.</summary>
        private static bool IsFrameworkMember(ISymbol member)
        {
            INamedTypeSymbol type = member.ContainingType;
            if (UnusedCodePolicy.DerivesFrom(type, UnusedCodePolicy.UnityBaseTypes))
                return true;

            return member.DeclaredAccessibility != Accessibility.Private && UnusedCodePolicy.IsFrameworkType(type);
        }

        /// <summary>A field, an auto-property (it has a backing field) or a field-like event.</summary>
        public static bool StoresData(ISymbol member)
        {
            if (member is IFieldSymbol)
                return true;

            return member.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, member));
        }

        public static bool IsDefaultProperty(IPropertySymbol property)
        {
            return property.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax())
                .OfType<VBSyntax.PropertyStatementSyntax>()
                .Any(statement => statement.Modifiers.Any(m => m.ValueText.Equals("Default", StringComparison.OrdinalIgnoreCase)));
        }
    }
}
