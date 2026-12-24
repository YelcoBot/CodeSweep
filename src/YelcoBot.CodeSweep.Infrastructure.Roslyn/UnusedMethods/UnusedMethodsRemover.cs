using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedMethods
{
    /// <summary>
    /// Removes C# and VB methods that nothing in the solution references, as a global phase that runs before the
    /// per-document rules. Each cycle looks for unused methods in every selected document of the current solution
    /// (references are searched in the whole solution), removes all of them together and builds a new in-memory
    /// solution; the next cycle works on that one. It ends when a cycle removes nothing: every cycle removes at least
    /// one method, so it always ends. That way a chain of methods spread over several files goes in a single run.
    /// Which accessibility levels are candidates and which protections apply come from <see cref="SweepOptions"/>;
    /// see <see cref="UnusedMethodPolicy"/> for the fixed exclusions. A document with compile errors keeps its methods.
    /// A file linked to several projects or target frameworks loses a method only when no copy uses it.
    /// </summary>
    public sealed class UnusedMethodsRemover
    {
        private readonly MarkupIdentifierIndex _markupIndex;
        private readonly SolutionNameIndex _solutionNameIndex;

        public UnusedMethodsRemover(MarkupIdentifierIndex markupIndex, SolutionNameIndex solutionNameIndex)
        {
            _markupIndex = markupIndex;
            _solutionNameIndex = solutionNameIndex;
        }

        /// <summary>
        /// Runs the cycles on <paramref name="documentIds"/> (one per file) and returns the resulting solution.
        /// Only those documents (and their linked copies) change. Throws OperationCanceledException when cancelled.
        /// </summary>
        public async Task<UnusedMethodsResult> RemoveAsync(
            Solution solution,
            IReadOnlyCollection<DocumentId> documentIds,
            SweepOptions options,
            IProgress<SweepProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            List<DocumentId> targets = GetTargets(solution, documentIds);
            if (!options.EnableRemoveUnusedMethods || targets.Count == 0)
                return new UnusedMethodsResult(solution, 0, 0, Array.Empty<SweepFailure>());

            ISet<string> markupNames = options.UnusedMethodsProtectMarkupReferences
                ? _markupIndex.GetIdentifiers(solution, options.UnusedMethodsMarkupExtensions)
                : new HashSet<string>();

            ConcurrentDictionary<DocumentId, SweepFailure> failures = new();
            Solution current = solution;
            int cycles = 0;
            int removedMethods = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                cycles++;

                SolutionNames solutionNames = await _solutionNameIndex.GetNamesAsync(current).ConfigureAwait(false);
                List<DocumentId> active = targets.Where(id => !failures.ContainsKey(id)).ToList();
                ConcurrentBag<DocumentEdit> edits = await FindEditsAsync(current, active, options, solutionNames, markupNames, failures, progress, cancellationToken).ConfigureAwait(false);

                if (edits.IsEmpty)
                    break;

                foreach (DocumentEdit edit in edits)
                {
                    current = current.WithDocumentText(edit.DocumentIds, edit.Text, PreservationMode.PreserveIdentity);
                    removedMethods += edit.RemovedCount;
                }
            }

            return new UnusedMethodsResult(current, cycles, removedMethods, failures.Values.ToList());
        }

        /// <summary>One DocumentId per file: a linked copy (another project or target framework) is handled with its file.</summary>
        private static List<DocumentId> GetTargets(Solution solution, IReadOnlyCollection<DocumentId> documentIds)
        {
            HashSet<DocumentId> seen = new HashSet<DocumentId>();
            List<DocumentId> targets = new List<DocumentId>();

            foreach (DocumentId id in documentIds)
            {
                Document? document = solution.GetDocument(id);
                if (document == null || document.Project.Language is not (LanguageNames.CSharp or LanguageNames.VisualBasic) || !seen.Add(id))
                    continue;

                targets.Add(id);
                foreach (DocumentId linked in document.GetLinkedDocumentIds())
                {
                    seen.Add(linked);
                }
            }

            return targets;
        }

        private static async Task<ConcurrentBag<DocumentEdit>> FindEditsAsync(
            Solution solution,
            List<DocumentId> targets,
            SweepOptions options,
            SolutionNames solutionNames,
            ISet<string> markupNames,
            ConcurrentDictionary<DocumentId, SweepFailure> failures,
            IProgress<SweepProgress>? progress,
            CancellationToken cancellationToken)
        {
            ConcurrentBag<DocumentEdit> edits = new();
            int started = 0;

            using (SemaphoreSlim throttler = new SemaphoreSlim(Environment.ProcessorCount))
            {
                IEnumerable<Task> tasks = targets.Select(id => Task.Run(async () =>
                {
                    await throttler.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        Document document = solution.GetDocument(id)!;
                        progress?.Report(new SweepProgress(Interlocked.Increment(ref started), targets.Count, document.FilePath ?? document.Name));

                        try
                        {
                            DocumentEdit? edit = await FindEditAsync(document, options, solutionNames, markupNames, cancellationToken).ConfigureAwait(false);
                            if (edit != null)
                            {
                                edits.Add(edit);
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            failures.TryAdd(id, new SweepFailure(document.FilePath ?? document.Name, ex.Message));
                        }
                    }
                    finally
                    {
                        throttler.Release();
                    }
                }, cancellationToken));

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return edits;
        }

        /// <summary>
        /// The methods to remove from a file: those unused in every copy of it (linked documents share the text,
        /// so the same declaration has the same span in each one). Null when nothing can be removed.
        /// </summary>
        private static async Task<DocumentEdit?> FindEditAsync(
            Document document,
            SweepOptions options,
            SolutionNames solutionNames,
            ISet<string> markupNames,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<SyntaxNode>? unused = await FindUnusedAsync(document, options, solutionNames, markupNames, cancellationToken).ConfigureAwait(false);
            if (unused == null || unused.Count == 0)
                return null;

            HashSet<TextSpan> spans = new HashSet<TextSpan>(unused.Select(n => n.Span));
            ImmutableArray<DocumentId> linkedIds = document.GetLinkedDocumentIds();

            foreach (DocumentId linkedId in linkedIds)
            {
                Document? linked = document.Project.Solution.GetDocument(linkedId);
                if (linked == null)
                    continue;

                IReadOnlyList<SyntaxNode>? linkedUnused = await FindUnusedAsync(linked, options, solutionNames, markupNames, cancellationToken).ConfigureAwait(false);
                if (linkedUnused == null)
                    return null;

                spans.IntersectWith(linkedUnused.Select(n => n.Span));
                if (spans.Count == 0)
                    return null;
            }

            List<SyntaxNode> nodesToRemove = unused.Where(n => spans.Contains(n.Span)).ToList();
            SyntaxNode root = nodesToRemove[0].SyntaxTree.GetRoot(cancellationToken);
            SyntaxNode? newRoot = root.RemoveNodes(nodesToRemove, SyntaxRemoveOptions.KeepUnbalancedDirectives);
            if (newRoot == null)
                return null;

            SourceText text = await document.WithSyntaxRoot(newRoot).GetTextAsync(cancellationToken).ConfigureAwait(false);
            return new DocumentEdit(linkedIds.Insert(0, document.Id), text, nodesToRemove.Count);
        }

        /// <summary>The unused method declarations of a document; null when it has compile errors.</summary>
        private static async Task<IReadOnlyList<SyntaxNode>?> FindUnusedAsync(
            Document document,
            SweepOptions options,
            SolutionNames solutionNames,
            ISet<string> markupNames,
            CancellationToken cancellationToken)
        {
            SemanticModel? semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (semanticModel == null || root == null)
                return null;

            if (semanticModel.GetDiagnostics(cancellationToken: cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;

            Solution solution = document.Project.Solution;
            bool hasExternalFriends = UnusedMethodPolicy.HasExternalFriends(semanticModel.Compilation.Assembly, solution);
            List<SyntaxNode> unused = new List<SyntaxNode>();

            foreach (SyntaxNode declaration in root.DescendantNodes().Where(n => n is CSSyntax.MethodDeclarationSyntax or VBSyntax.MethodBlockSyntax))
            {
                SyntaxNode symbolNode = declaration is VBSyntax.MethodBlockSyntax block ? block.SubOrFunctionStatement : declaration;
                if (semanticModel.GetDeclaredSymbol(symbolNode, cancellationToken) is not IMethodSymbol method)
                    continue;

                if (!UnusedMethodPolicy.IsRemovableKind(method))
                    continue;

                Accessibility accessibility = UnusedMethodPolicy.GetEffectiveAccessibility(method);
                if (!UnusedMethodPolicy.IsAccessibilityIncluded(accessibility, options, hasExternalFriends))
                    continue;

                if (UnusedMethodPolicy.IsProtected(method, options, solutionNames, markupNames))
                    continue;

                if (!await IsReferencedAsync(method, declaration, accessibility, solution, cancellationToken).ConfigureAwait(false))
                {
                    unused.Add(declaration);
                }
            }

            return unused;
        }

        /// <summary>Any reference outside the method's own body counts; a recursive call alone does not.</summary>
        private static async Task<bool> IsReferencedAsync(
            IMethodSymbol method,
            SyntaxNode declaration,
            Accessibility accessibility,
            Solution solution,
            CancellationToken cancellationToken)
        {
            IImmutableSet<Document>? scope = accessibility == Accessibility.Private ? GetOutermostTypeDocuments(method, solution) : null;
            IEnumerable<ReferencedSymbol> references = await SymbolFinder.FindReferencesAsync(method, solution, scope, cancellationToken).ConfigureAwait(false);

            return references
                .SelectMany(r => r.Locations)
                .Any(location => !IsInside(location.Location, declaration));
        }

        private static bool IsInside(Location location, SyntaxNode declaration)
        {
            return location.SourceTree == declaration.SyntaxTree && declaration.Span.Contains(location.SourceSpan);
        }

        /// <summary>A private member is visible to its own type and every type nested in the outermost one, across partial files.</summary>
        private static IImmutableSet<Document>? GetOutermostTypeDocuments(IMethodSymbol method, Solution solution)
        {
            INamedTypeSymbol type = method.ContainingType;
            while (type.ContainingType != null)
            {
                type = type.ContainingType;
            }

            ImmutableHashSet<Document>.Builder documents = ImmutableHashSet.CreateBuilder<Document>();
            foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
            {
                Document? document = solution.GetDocument(reference.SyntaxTree);
                if (document == null)
                    return null;

                documents.Add(document);
            }

            return documents.Count == 0 ? null : documents.ToImmutable();
        }

        private sealed class DocumentEdit
        {
            public DocumentEdit(ImmutableArray<DocumentId> documentIds, SourceText text, int removedCount)
            {
                DocumentIds = documentIds;
                Text = text;
                RemovedCount = removedCount;
            }

            public ImmutableArray<DocumentId> DocumentIds { get; }

            public SourceText Text { get; }

            public int RemovedCount { get; }
        }
    }

    /// <summary>The solution after the unused-methods phase and what that phase did.</summary>
    public sealed class UnusedMethodsResult
    {
        public UnusedMethodsResult(Solution solution, int cycles, int removedMethods, IReadOnlyList<SweepFailure> failures)
        {
            Solution = solution;
            Cycles = cycles;
            RemovedMethods = removedMethods;
            Failures = failures;
        }

        public Solution Solution { get; }

        /// <summary>Cycles run, the last one included (the one that found nothing).</summary>
        public int Cycles { get; }

        public int RemovedMethods { get; }

        /// <summary>Files whose search failed: they keep the methods removed in earlier cycles and are not searched again.</summary>
        public IReadOnlyList<SweepFailure> Failures { get; }
    }
}
