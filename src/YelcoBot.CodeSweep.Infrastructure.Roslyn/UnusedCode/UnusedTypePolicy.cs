using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Decides which classes, structs, records, VB modules, interfaces, enums and delegates may be removed.
    /// Fixed exclusions: implicit types (top-level Program, scripts), types that contain Main (or a nested type does)
    /// and types whose name appears in a cref or in inactive #if code.
    /// Each of these protections applies only while its option in <see cref="SweepOptions"/> is on:
    /// framework types (controllers, hubs, pages, components, Unity behaviours) and types named Startup (OWIN finds
    /// them by name); types with a meaningful attribute, or with a nested type or member that has one (tests, [Export],
    /// [DataContract]…); types whose name appears in a string; types whose name appears in markup or configuration
    /// files; and types that inherit or implement. The accessibility checkboxes also come from the options.
    /// </summary>
    internal static class UnusedTypePolicy
    {
        public static bool IsRemovableKind(INamedTypeSymbol type)
        {
            if (type.IsImplicitlyDeclared || type.IsImplicitClass || type.IsScriptClass || type.Name.Length == 0)
                return false;

            return type.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Enum or TypeKind.Delegate or TypeKind.Module;
        }

        public static bool IsProtected(INamedTypeSymbol type, SweepOptions options, SolutionNames names, ISet<string> typeMarkupNames)
        {
            if (names.DisabledCodeNames.Contains(type.Name) || names.CrefNames.Contains(type.Name) || AllTypes(type).Any(HasMain))
                return true;

            if (options.UnusedMethodsProtectStringReferences && names.StringNames.Contains(type.Name))
                return true;

            if (options.UnusedMethodsProtectMarkupReferences && typeMarkupNames.Contains(type.Name))
                return true;

            if (options.UnusedMethodsProtectFrameworkEntryPoints
                && (string.Equals(type.Name, "Startup", StringComparison.OrdinalIgnoreCase) || AllTypes(type).Any(UnusedCodePolicy.IsFrameworkType)))
                return true;

            if (options.UnusedMethodsProtectInheritingTypes && InheritsOrImplements(type))
                return true;

            return options.UnusedMethodsProtectAttributed && AllTypes(type).Any(HasAttribute);
        }

        /// <summary>A base list in any part (": Base, IFoo" / Inherits / Implements). An enum's underlying type does not count.</summary>
        public static bool InheritsOrImplements(INamedTypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Enum)
                return false;

            foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
            {
                SyntaxNode node = reference.GetSyntax();
                if (node is CSSyntax.TypeDeclarationSyntax { BaseList.Types.Count: > 0 })
                    return true;

                VBSyntax.TypeBlockSyntax? block = node as VBSyntax.TypeBlockSyntax ?? node.Parent as VBSyntax.TypeBlockSyntax;
                if (block != null && (block.Inherits.Count > 0 || block.Implements.Count > 0))
                    return true;
            }

            return false;
        }

        /// <summary>The type and every type nested in it.</summary>
        public static IEnumerable<INamedTypeSymbol> AllTypes(INamedTypeSymbol type)
        {
            yield return type;
            foreach (INamedTypeSymbol nested in type.GetTypeMembers())
            {
                foreach (INamedTypeSymbol inner in AllTypes(nested))
                {
                    yield return inner;
                }
            }
        }

        /// <summary>A static Main method: the program's entry point.</summary>
        private static bool HasMain(INamedTypeSymbol type)
        {
            return type.GetMembers()
                .Any(m => !m.IsImplicitlyDeclared && m is IMethodSymbol { IsStatic: true } && string.Equals(m.Name, "Main", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The type or one of its declared members has a meaningful attribute.</summary>
        private static bool HasAttribute(INamedTypeSymbol type)
        {
            return UnusedCodePolicy.HasMeaningfulAttribute(type)
                || type.GetMembers().Any(m => !m.IsImplicitlyDeclared && UnusedCodePolicy.HasMeaningfulAttribute(m));
        }
    }
}
