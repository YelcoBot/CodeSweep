using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Fields, constants, properties, indexers and events that nothing references outside their own declaration
    /// (see <see cref="UnusedMemberPolicy"/>). Any reference counts: a read, an assignment, an object initializer or nameof.
    /// In a declaration with several variables ("int a, b, c;" / "Private a, b As Integer") only the unused ones go;
    /// the whole declaration goes when all of them are unused.
    /// </summary>
    internal sealed class UnusedMemberFinder : IUnusedCodeFinder
    {
        public bool IsEnabled(SweepOptions options) => options.EnableUnusedCode && options.EnableRemoveUnusedMembers;

        public async Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
        {
            Finder finder = new Finder(model, context, UnusedCodePolicy.HasExternalFriends(model.Compilation.Assembly, context.Solution), cancellationToken);

            foreach (SyntaxNode node in root.DescendantNodes())
            {
                switch (node)
                {
                    case CSSyntax.BaseFieldDeclarationSyntax field:
                        await finder.AddVariablesAsync(field, field.Declaration.Variables.Select(v => ((SyntaxNode)v, (SyntaxNode)v, (SyntaxNode?)v.Initializer?.Value, false))).ConfigureAwait(false);
                        break;

                    case CSSyntax.PropertyDeclarationSyntax property:
                        await finder.AddAsync(property, property, property.Initializer?.Value, false).ConfigureAwait(false);
                        break;

                    case CSSyntax.IndexerDeclarationSyntax or CSSyntax.EventDeclarationSyntax:
                        await finder.AddAsync(node, node, null, false).ConfigureAwait(false);
                        break;

                    case VBSyntax.FieldDeclarationSyntax field:
                        await finder.AddVisualBasicFieldAsync(field).ConfigureAwait(false);
                        break;

                    case VBSyntax.PropertyStatementSyntax property when property.Parent is VBSyntax.TypeBlockSyntax:
                        await finder.AddAsync(property, property, property.Initializer?.Value, property.AsClause is VBSyntax.AsNewClauseSyntax).ConfigureAwait(false);
                        break;

                    case VBSyntax.PropertyBlockSyntax property:
                        await finder.AddAsync(property, property.PropertyStatement, null, false).ConfigureAwait(false);
                        break;

                    case VBSyntax.EventStatementSyntax @event when @event.Parent is VBSyntax.TypeBlockSyntax:
                        await finder.AddAsync(@event, @event, null, false).ConfigureAwait(false);
                        break;

                    case VBSyntax.EventBlockSyntax @event:
                        await finder.AddAsync(@event, @event.EventStatement, null, false).ConfigureAwait(false);
                        break;
                }
            }

            return finder.Removals;
        }

        private sealed class Finder
        {
            private readonly SemanticModel _model;
            private readonly CycleContext _context;
            private readonly bool _hasExternalFriends;
            private readonly CancellationToken _cancellationToken;

            public Finder(SemanticModel model, CycleContext context, bool hasExternalFriends, CancellationToken cancellationToken)
            {
                _model = model;
                _context = context;
                _hasExternalFriends = hasExternalFriends;
                _cancellationToken = cancellationToken;
            }

            public List<Removal> Removals { get; } = new List<Removal>();

            /// <summary>A member declared alone: the declaration node goes when it is unused.</summary>
            public async Task AddAsync(SyntaxNode declaration, SyntaxNode symbolNode, SyntaxNode? initializer, bool initializerRunsCode)
            {
                Removal? removal = await FindAsync(declaration, symbolNode, initializer, initializerRunsCode).ConfigureAwait(false);
                if (removal != null)
                {
                    Removals.Add(removal);
                }
            }

            /// <summary>Several variables in one declaration: all unused → the declaration; otherwise only the unused variables.</summary>
            public async Task AddVariablesAsync(SyntaxNode declaration, IEnumerable<(SyntaxNode Node, SyntaxNode SymbolNode, SyntaxNode? Initializer, bool InitializerRunsCode)> variables)
            {
                List<(SyntaxNode Node, SyntaxNode SymbolNode, SyntaxNode? Initializer, bool InitializerRunsCode)> list = variables.ToList();
                List<Removal> unused = new List<Removal>();

                foreach ((SyntaxNode node, SyntaxNode symbolNode, SyntaxNode? initializer, bool runsCode) in list)
                {
                    Removal? removal = await FindAsync(node, symbolNode, initializer, runsCode).ConfigureAwait(false);
                    if (removal != null)
                    {
                        unused.Add(removal);
                    }
                }

                if (unused.Count == 0)
                    return;

                if (unused.Count == list.Count)
                {
                    AddCombined(declaration, unused);
                }
                else
                {
                    Removals.AddRange(unused);
                }
            }

            /// <summary>VB: names → declarators → field, removing at the highest level where everything is unused.</summary>
            public async Task AddVisualBasicFieldAsync(VBSyntax.FieldDeclarationSyntax field)
            {
                List<Removal> fieldRemovals = new List<Removal>();
                int unusedDeclarators = 0;

                foreach (VBSyntax.VariableDeclaratorSyntax declarator in field.Declarators)
                {
                    bool runsCode = declarator.AsClause is VBSyntax.AsNewClauseSyntax;
                    List<Removal> unusedNames = new List<Removal>();

                    foreach (VBSyntax.ModifiedIdentifierSyntax name in declarator.Names)
                    {
                        Removal? removal = await FindAsync(name, name, declarator.Initializer?.Value, runsCode || name.ArrayBounds != null).ConfigureAwait(false);
                        if (removal != null)
                        {
                            unusedNames.Add(removal);
                        }
                    }

                    if (unusedNames.Count == declarator.Names.Count)
                    {
                        unusedDeclarators++;
                        fieldRemovals.Add(Combine(declarator, unusedNames));
                    }
                    else
                    {
                        fieldRemovals.AddRange(unusedNames);
                    }
                }

                if (unusedDeclarators == field.Declarators.Count && fieldRemovals.Count > 0)
                {
                    AddCombined(field, fieldRemovals);
                }
                else
                {
                    Removals.AddRange(fieldRemovals.Where(r => !_context.BlockedKeys.Contains(r.Key)));
                }
            }

            /// <summary>One removal for the whole declaration, unless that combination broke the build earlier in this run.</summary>
            private void AddCombined(SyntaxNode declaration, List<Removal> parts)
            {
                Removal combined = Combine(declaration, parts);
                if (!_context.BlockedKeys.Contains(combined.Key))
                {
                    Removals.Add(combined);
                }
            }

            private static Removal Combine(SyntaxNode declaration, List<Removal> parts)
            {
                return new Removal(string.Join("+", parts.Select(r => r.Key)), RemovalKind.Member, declaration, parts.SelectMany(r => r.Names).ToList())
                {
                    ElementKey = string.Join("+", parts.Select(r => r.ElementKey)),
                    MemberCount = parts.Count == 1 ? parts[0].MemberCount : null
                };
            }

            private async Task<Removal?> FindAsync(SyntaxNode declaration, SyntaxNode symbolNode, SyntaxNode? initializer, bool initializerRunsCode)
            {
                ISymbol? member = _model.GetDeclaredSymbol(symbolNode, _cancellationToken);
                if (member == null)
                    return null;

                if (MemberGroups.IsInheritanceMember(member))
                    return await FindGroupRemovalAsync(member, declaration).ConfigureAwait(false);

                if (!UnusedMemberPolicy.IsRemovableKind(member))
                    return null;

                Accessibility accessibility = UnusedCodePolicy.GetEffectiveAccessibility(member);
                if (!UnusedCodePolicy.IsAccessibilityIncluded(accessibility, _context.Options, _hasExternalFriends))
                    return null;

                if (UnusedMemberPolicy.IsProtected(member, _context.Options, _context.Names))
                    return null;

                if (initializerRunsCode || !UnusedMemberPolicy.IsSafeInitializer(initializer, _model, _cancellationToken))
                    return null;

                string key = ReferenceSearch.KeyOf(RemovalKind.Member, member, declaration);
                if (_context.BlockedKeys.Contains(key))
                    return null;

                if (await ReferenceSearch.IsReferencedOutsideAsync(member, new[] { declaration }, _context.Solution, _cancellationToken).ConfigureAwait(false))
                    return null;

                if (await _context.MemberGroups.ImplementsThroughDerivedAsync(member, _cancellationToken).ConfigureAwait(false))
                    return await FindGroupRemovalAsync(member, declaration).ConfigureAwait(false);

                return new Removal(key, RemovalKind.Member, declaration, new[] { member.Name });
            }

            /// <summary>A property, indexer or event of an override / implementation group: it goes only with the whole group.</summary>
            private async Task<Removal?> FindGroupRemovalAsync(ISymbol member, SyntaxNode declaration)
            {
                string? groupKey = await _context.MemberGroups.FindRemovalKeyAsync(member, _cancellationToken).ConfigureAwait(false);
                if (groupKey == null)
                    return null;

                IReadOnlyCollection<string> names = await _context.MemberGroups.NamesOfAsync(member, _cancellationToken).ConfigureAwait(false);
                return new Removal(groupKey, RemovalKind.Member, declaration, names) { ElementKey = ReferenceSearch.KeyOf(RemovalKind.Member, member, declaration), MemberCount = 1 };
            }
        }
    }
}
