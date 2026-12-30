using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Decides which methods may be removed when nothing references them.
    /// Fixed exclusions (never configurable, removing them breaks the build or the type contract):
    /// constructors, operators, finalizers, extern, partial, Main, pattern-based methods (GetEnumerator, Dispose,
    /// Deconstruct, LINQ query methods…) and names used in inactive #if code. Override, abstract and virtual methods,
    /// interface members and implementations are not removed one by one: they go with their group (<see cref="MemberGroups"/>).
    /// Everything else depends on the accessibility checkboxes and the protections in <see cref="SweepOptions"/>.
    /// Names (strings, markup, #if) count only in the projects that can use the method (<see cref="NameLookup"/>).
    /// </summary>
    internal static class UnusedMethodPolicy
    {
        public static readonly HashSet<string> PatternMethodNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GetEnumerator", "GetAsyncEnumerator", "MoveNext", "MoveNextAsync",
            "GetAwaiter", "GetResult", "OnCompleted", "UnsafeOnCompleted",
            "Deconstruct", "Dispose", "DisposeAsync", "Add", "Slice", "GetPinnableReference",
            "Select", "SelectMany", "Where", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending",
            "GroupBy", "Join", "GroupJoin", "Cast", "Finalize"
        };

        private static readonly string[] ConventionPrefixes =
        {
            "Page_", "Application_", "Session_", "FormsAuthentication_", "WindowsAuthentication_", "Profile_",
            "OnGet", "OnPost", "OnPut", "OnDelete", "OnPatch", "OnHead", "OnOptions"
        };

        private static readonly HashSet<string> UnityMessages = new HashSet<string>(StringComparer.Ordinal)
        {
            "Awake", "Start", "Update", "FixedUpdate", "LateUpdate", "Reset"
        };

        /// <summary>Kinds of method that can never be removed, whatever the options.</summary>
        public static bool IsRemovableKind(IMethodSymbol method)
        {
            if (method.MethodKind != MethodKind.Ordinary || method.IsImplicitlyDeclared)
                return false;

            if (method.IsOverride || method.IsAbstract || method.IsVirtual || method.IsExtern)
                return false;

            if (method.IsPartialDefinition || method.PartialDefinitionPart != null || method.PartialImplementationPart != null)
                return false;

            if (!method.ExplicitInterfaceImplementations.IsEmpty)
                return false;

            if (method.ContainingType is not { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Module })
                return false;

            if (method.IsStatic && string.Equals(method.Name, "Main", StringComparison.OrdinalIgnoreCase))
                return false;

            if (PatternMethodNames.Contains(method.Name))
                return false;

            return !UnusedCodePolicy.ImplementsInterfaceMember(method);
        }

        /// <summary>The configurable protections (event handlers, conventions, frameworks, attributes, strings, markup).</summary>
        public static bool IsProtected(IMethodSymbol method, SweepOptions options, NameLookup names)
        {
            if (names.InDisabledCode(method))
                return true;

            if (options.UnusedMethodsProtectEventHandlers && IsEventHandler(method))
                return true;

            if (options.UnusedMethodsProtectNamingConventions && FollowsNamingConvention(method))
                return true;

            if (options.UnusedMethodsProtectFrameworkEntryPoints && IsFrameworkEntryPoint(method))
                return true;

            if (options.UnusedMethodsProtectAttributed && UnusedCodePolicy.HasMeaningfulAttribute(method))
                return true;

            if (options.UnusedMethodsProtectStringReferences && names.InStrings(method))
                return true;

            return options.UnusedMethodsProtectMarkupReferences && names.InMarkup(method);
        }

        private static bool IsEventHandler(IMethodSymbol method)
        {
            if (method.Parameters.Length == 2
                && method.Parameters[0].Type.SpecialType == SpecialType.System_Object
                && IsEventArgs(method.Parameters[1].Type))
                return true;

            return method.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax())
                .Select(node => node is VBSyntax.MethodBlockSyntax block ? block.SubOrFunctionStatement : node)
                .OfType<VBSyntax.MethodStatementSyntax>()
                .Any(statement => statement.HandlesClause != null);
        }

        private static bool IsEventArgs(ITypeSymbol type)
        {
            for (ITypeSymbol? current = type; current != null; current = current.BaseType)
            {
                if (current.Name.EndsWith("EventArgs", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private static bool FollowsNamingConvention(IMethodSymbol method)
        {
            if (ConventionPrefixes.Any(prefix => method.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                return true;

            string? property = method.Name.StartsWith("ShouldSerialize", StringComparison.OrdinalIgnoreCase) ? method.Name.Substring("ShouldSerialize".Length)
                : method.Name.StartsWith("Reset", StringComparison.OrdinalIgnoreCase) ? method.Name.Substring("Reset".Length)
                : null;

            return !string.IsNullOrEmpty(property) && HasProperty(method.ContainingType, property!);
        }

        private static bool HasProperty(INamedTypeSymbol type, string name)
        {
            for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
            {
                if (current.GetMembers().OfType<IPropertySymbol>().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }

            return false;
        }

        private static bool IsFrameworkEntryPoint(IMethodSymbol method)
        {
            INamedTypeSymbol type = method.ContainingType;

            if (UnusedCodePolicy.DerivesFrom(type, UnusedCodePolicy.UnityBaseTypes))
                return UnityMessages.Contains(method.Name) || method.Name.StartsWith("On", StringComparison.Ordinal);

            if (method.DeclaredAccessibility == Accessibility.Private)
                return false;

            if (UnusedCodePolicy.DerivesFrom(type, UnusedCodePolicy.EntryPointBaseTypes))
                return true;

            return method.DeclaredAccessibility == Accessibility.Public
                && type.DeclaredAccessibility == Accessibility.Public
                && type.Name.EndsWith("Controller", StringComparison.Ordinal);
        }
    }
}
