using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Rules shared by methods, members and types: effective accessibility and its checkboxes, attributes that
    /// protect, framework types, interface implementations and the "looks like data" test for properties.
    /// </summary>
    internal static class UnusedCodePolicy
    {
        private static readonly HashSet<string> InformativeAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "ObsoleteAttribute", "DebuggerStepThroughAttribute", "DebuggerHiddenAttribute", "DebuggerNonUserCodeAttribute",
            "SuppressMessageAttribute", "MethodImplAttribute", "PureAttribute", "ExcludeFromCodeCoverageAttribute",
            "DescriptionAttribute", "EditorBrowsableAttribute"
        };

        public static readonly HashSet<string> EntryPointBaseTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Microsoft.AspNetCore.Mvc.ControllerBase",
            "Microsoft.AspNetCore.Mvc.ViewComponent",
            "Microsoft.AspNetCore.Mvc.RazorPages.PageModel",
            "Microsoft.AspNetCore.Components.ComponentBase",
            "Microsoft.AspNetCore.SignalR.Hub",
            "Microsoft.AspNetCore.Razor.TagHelpers.TagHelper",
            "Microsoft.AspNet.SignalR.Hub",
            "System.Web.Mvc.ControllerBase",
            "System.Web.Http.ApiController",
            "System.Web.UI.Page",
            "System.Web.UI.UserControl",
            "System.Web.UI.MasterPage",
            "System.Web.HttpApplication",
            "System.Web.Services.WebService"
        };

        public static readonly HashSet<string> UnityBaseTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "UnityEngine.MonoBehaviour", "UnityEngine.ScriptableObject", "UnityEditor.Editor", "UnityEditor.EditorWindow"
        };

        private static readonly string[] DataAttributeNamespaces =
        {
            "System.Runtime.Serialization", "System.Text.Json", "Newtonsoft.Json", "System.Xml.Serialization",
            "System.ComponentModel.DataAnnotations", "Microsoft.EntityFrameworkCore", "System.Data.Linq.Mapping",
            "System.Data.Entity", "ProtoBuf", "MessagePack", "MongoDB.Bson", "Dapper", "LinqToDB"
        };

        private static readonly HashSet<string> DataBaseTypeNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "DbContext", "ObjectContext", "DataContext", "ApplicationSettingsBase", "ConfigurationSection",
            "ConfigurationElement", "TableEntity", "ObservableObject", "ViewModelBase", "BindableBase"
        };

        private static readonly HashSet<string> DataInterfaceNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "INotifyPropertyChanged", "INotifyPropertyChanging", "IDataErrorInfo", "INotifyDataErrorInfo", "ISerializable", "IXmlSerializable"
        };

        /// <summary>
        /// Accessibility from the outside, combining the symbol with every containing type:
        /// a public member of a private nested class is private, protected in a sealed class is private.
        /// </summary>
        public static Accessibility GetEffectiveAccessibility(ISymbol symbol)
        {
            Accessibility result = Narrow(symbol.DeclaredAccessibility, symbol.ContainingType);

            for (INamedTypeSymbol? type = symbol.ContainingType; type != null; type = type.ContainingType)
            {
                Accessibility typeAccessibility = type.ContainingType == null ? type.DeclaredAccessibility : Narrow(type.DeclaredAccessibility, type.ContainingType);
                result = Intersect(result, typeAccessibility);
            }

            return result;
        }

        public static bool IsAccessibilityIncluded(Accessibility accessibility, SweepOptions options, bool hasExternalFriends)
        {
            return accessibility switch
            {
                Accessibility.Private => options.UnusedMethodsIncludePrivate,
                Accessibility.ProtectedAndInternal => options.UnusedMethodsIncludePrivateProtected,
                Accessibility.Internal => options.UnusedMethodsIncludeInternal && !hasExternalFriends,
                Accessibility.Protected => options.UnusedMethodsIncludeProtected,
                Accessibility.ProtectedOrInternal => options.UnusedMethodsIncludeProtectedInternal && !hasExternalFriends,
                Accessibility.Public => options.UnusedMethodsIncludePublic,
                _ => false
            };
        }

        /// <summary>An InternalsVisibleTo pointing to an assembly that is not in the solution: its references cannot be searched.</summary>
        public static bool HasExternalFriends(IAssemblySymbol assembly, Solution solution)
        {
            HashSet<string> solutionAssemblies = new HashSet<string>(solution.Projects.Select(p => p.AssemblyName), StringComparer.OrdinalIgnoreCase);

            foreach (AttributeData attribute in assembly.GetAttributes())
            {
                if (attribute.AttributeClass?.Name != "InternalsVisibleToAttribute" || attribute.ConstructorArguments.Length == 0)
                    continue;

                string friend = (attribute.ConstructorArguments[0].Value as string ?? string.Empty).Split(',')[0].Trim();
                if (friend.Length > 0 && !solutionAssemblies.Contains(friend))
                    return true;
            }

            return false;
        }

        /// <summary>Any attribute except the purely informative ones ([Obsolete], [SuppressMessage]…).</summary>
        public static bool HasMeaningfulAttribute(ISymbol symbol)
        {
            return symbol.GetAttributes().Any(a => a.AttributeClass == null || !InformativeAttributes.Contains(a.AttributeClass.Name));
        }

        public static bool DerivesFrom(INamedTypeSymbol type, HashSet<string> baseTypes)
        {
            for (INamedTypeSymbol? current = type.BaseType; current != null; current = current.BaseType)
            {
                if (baseTypes.Contains(current.ContainingNamespace.ToDisplayString() + "." + current.Name))
                    return true;
            }

            return false;
        }

        /// <summary>Controllers, hubs, pages, components, Web Forms pages, Global.asax, web services and Unity behaviours.</summary>
        public static bool IsFrameworkType(INamedTypeSymbol type)
        {
            if (DerivesFrom(type, EntryPointBaseTypes) || DerivesFrom(type, UnityBaseTypes))
                return true;

            return type.Name.EndsWith("Controller", StringComparison.Ordinal) || type.Name.EndsWith("Hub", StringComparison.Ordinal);
        }

        /// <summary>The member implements an interface member, implicitly or explicitly (VB Implements included).</summary>
        public static bool ImplementsInterfaceMember(ISymbol member)
        {
            bool isExplicit = member switch
            {
                IMethodSymbol method => !method.ExplicitInterfaceImplementations.IsEmpty,
                IPropertySymbol property => !property.ExplicitInterfaceImplementations.IsEmpty,
                IEventSymbol @event => !@event.ExplicitInterfaceImplementations.IsEmpty,
                _ => false
            };
            if (isExplicit)
                return true;

            INamedTypeSymbol? type = member.ContainingType;
            if (type == null)
                return false;

            foreach (INamedTypeSymbol @interface in type.AllInterfaces)
            {
                foreach (ISymbol candidate in @interface.GetMembers(member.Name))
                {
                    if (SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(candidate), member))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// A type whose properties may be read or written without Roslyn seeing it: serializers, EF, data binding,
        /// model binding. Records, DTO-shaped types (properties and no methods), types with serialization or EF
        /// attributes, types used as a generic argument or in typeof (DbSet&lt;T&gt;, Deserialize&lt;T&gt;,
        /// List&lt;T&gt; bound to a grid), types named in markup (@model, ItemType, DataType) and view models.
        /// Generic arguments and markup count only in the projects that can use the type (<see cref="NameLookup"/>).
        /// </summary>
        public static bool IsDataType(INamedTypeSymbol type, NameLookup names)
        {
            if (type.IsRecord)
                return true;

            if (names.InTypeArguments(type) || names.InTypeMarkup(type))
                return true;

            if (type.AllInterfaces.Any(i => DataInterfaceNames.Contains(i.Name)))
                return true;

            for (INamedTypeSymbol? current = type.BaseType; current != null; current = current.BaseType)
            {
                if (DataBaseTypeNames.Contains(current.Name))
                    return true;
            }

            if (HasDataAttribute(type) || type.GetMembers().Any(HasDataAttribute))
                return true;

            List<ISymbol> declared = type.GetMembers().Where(m => !m.IsImplicitlyDeclared).ToList();
            return declared.OfType<IPropertySymbol>().Any()
                && !declared.OfType<IMethodSymbol>().Any(m => m.MethodKind == MethodKind.Ordinary && m.AssociatedSymbol == null && !m.IsOverride);
        }

        /// <summary>The struct layout depends on the fields: they are never removed from structs or StructLayout types.</summary>
        public static bool HasFieldLayout(INamedTypeSymbol type)
        {
            return type.TypeKind == TypeKind.Struct || type.GetAttributes().Any(a => a.AttributeClass?.Name == "StructLayoutAttribute");
        }

        /// <summary>Declared with the partial modifier (C#) or Partial (VB), in any of its declarations.</summary>
        public static bool IsDeclaredPartial(ISymbol symbol)
        {
            foreach (SyntaxReference reference in symbol.DeclaringSyntaxReferences)
            {
                SyntaxNode node = reference.GetSyntax();
                SyntaxTokenList modifiers = node switch
                {
                    CSSyntax.MemberDeclarationSyntax member => member.Modifiers,
                    VBSyntax.PropertyStatementSyntax property => property.Modifiers,
                    VBSyntax.MethodBaseSyntax method => method.Modifiers,
                    _ => default
                };

                if (modifiers.Any(m => m.ValueText.Equals("partial", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }

            return false;
        }

        private static bool HasDataAttribute(ISymbol symbol)
        {
            foreach (AttributeData attribute in symbol.GetAttributes())
            {
                INamedTypeSymbol? attributeClass = attribute.AttributeClass;
                if (attributeClass == null)
                    return true;

                if (attributeClass.Name is "SerializableAttribute" or "NonSerializedAttribute")
                    return true;

                string ns = attributeClass.ContainingNamespace?.ToDisplayString() ?? string.Empty;
                if (DataAttributeNamespaces.Any(prefix => ns.StartsWith(prefix, StringComparison.Ordinal)))
                    return true;
            }

            return false;
        }

        private static Accessibility Narrow(Accessibility accessibility, INamedTypeSymbol? containingType)
        {
            if (containingType == null || !(containingType.IsSealed || containingType.IsStatic || containingType.TypeKind is TypeKind.Struct or TypeKind.Module))
                return accessibility;

            return accessibility switch
            {
                Accessibility.Protected => Accessibility.Private,
                Accessibility.ProtectedAndInternal => Accessibility.Private,
                Accessibility.ProtectedOrInternal => Accessibility.Internal,
                _ => accessibility
            };
        }

        [Flags]
        private enum Audience
        {
            None = 0,
            DerivedInAssembly = 1,
            DerivedOutside = 2,
            Assembly = 4,
            Outside = 8
        }

        private static Accessibility Intersect(Accessibility left, Accessibility right)
        {
            return ToAccessibility(ToAudience(left) & ToAudience(right));
        }

        private static Audience ToAudience(Accessibility accessibility)
        {
            return accessibility switch
            {
                Accessibility.ProtectedAndInternal => Audience.DerivedInAssembly,
                Accessibility.Protected => Audience.DerivedInAssembly | Audience.DerivedOutside,
                Accessibility.Internal => Audience.DerivedInAssembly | Audience.Assembly,
                Accessibility.ProtectedOrInternal => Audience.DerivedInAssembly | Audience.DerivedOutside | Audience.Assembly,
                Accessibility.Public => Audience.DerivedInAssembly | Audience.DerivedOutside | Audience.Assembly | Audience.Outside,
                _ => Audience.None
            };
        }

        private static Accessibility ToAccessibility(Audience audience)
        {
            if (audience.HasFlag(Audience.Outside))
                return Accessibility.Public;

            if (audience.HasFlag(Audience.Assembly))
                return audience.HasFlag(Audience.DerivedOutside) ? Accessibility.ProtectedOrInternal : Accessibility.Internal;

            if (audience.HasFlag(Audience.DerivedOutside))
                return Accessibility.Protected;

            return audience.HasFlag(Audience.DerivedInAssembly) ? Accessibility.ProtectedAndInternal : Accessibility.Private;
        }
    }
}
