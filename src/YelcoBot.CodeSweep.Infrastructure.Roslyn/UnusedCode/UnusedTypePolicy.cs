using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Decides which classes, structs, records, VB modules, interfaces, enums and delegates may be removed.
    /// Fixed exclusions: implicit types (top-level Program, scripts), types that contain Main, framework types
    /// (controllers, hubs, pages, components, Unity behaviours), types named Startup (OWIN finds them by name),
    /// types with a meaningful attribute or with a member that has one (tests, [Export], [DataContract]…) and types
    /// whose name appears in markup or configuration files, in a string, in a cref or in inactive #if code.
    /// The accessibility checkboxes and the "inherits or implements" protection come from <see cref="SweepOptions"/>.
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
            if (names.DisabledCodeNames.Contains(type.Name) || names.CrefNames.Contains(type.Name)
                || names.StringNames.Contains(type.Name) || typeMarkupNames.Contains(type.Name))
                return true;

            if (string.Equals(type.Name, "Startup", StringComparison.OrdinalIgnoreCase))
                return true;

            if (options.UnusedMethodsProtectInheritingTypes && InheritsOrImplements(type))
                return true;

            return AllTypes(type).Any(t => UnusedCodePolicy.IsFrameworkType(t) || HasAttributeOrMain(t));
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

        private static bool HasAttributeOrMain(INamedTypeSymbol type)
        {
            if (UnusedCodePolicy.HasMeaningfulAttribute(type))
                return true;

            foreach (ISymbol member in type.GetMembers())
            {
                if (member.IsImplicitlyDeclared)
                    continue;

                if (member is IMethodSymbol { IsStatic: true } method && string.Equals(method.Name, "Main", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (UnusedCodePolicy.HasMeaningfulAttribute(member))
                    return true;
            }

            return false;
        }
    }
}
