using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Removes unused C# and VB code as a global phase that runs before the per-document rules: dead code inside
    /// methods, methods, members and types, as each option allows. Each cycle looks in every selected document of the
    /// current solution (references are searched in the whole solution), removes everything it found together and
    /// builds a new in-memory solution; the next cycle works on that one. It ends when a cycle removes nothing, so a
    /// chain spread over several files (a class that uses a method that uses a field) goes in a single run.
    ///
    /// After each cycle the compile errors of the changed projects and of every project that depends on them are
    /// compared with the original ones (<see cref="CompilationVerifier"/>). A new error undoes the removals that caused
    /// it (they are blocked for the rest of the run) and the cycle is checked again; when the cause cannot be told,
    /// the whole cycle is discarded and the phase ends. A result with new errors is never returned.
    ///
    /// A document with compile errors keeps its code. A file linked to several projects or target frameworks loses
    /// something only when no copy uses it. Only the given documents change.
    /// </summary>
    public sealed class UnusedCodeRemover
    {
        private const int MaxVerifyAttempts = 4;

        private const string ExtraTypeNameExtensions = ".config;.json;.resx;.settings;.svc";

        private static readonly Regex QuotedName = new Regex(@"'([^']+)'", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly SyntaxAnnotation RemoveMark = new SyntaxAnnotation("CodeSweep.Remove");

        /// <summary>An empty namespace with a comment before it (a license header, a note): the comment stays.</summary>
        private static readonly SyntaxAnnotation RemoveKeepingLeadingMark = new SyntaxAnnotation("CodeSweep.RemoveKeepingLeading");

        private readonly MarkupIdentifierIndex _markupIndex;
        private readonly MarkupIdentifierIndex _typeNameIndex = new MarkupIdentifierIndex();
        private readonly SolutionNameIndex _solutionNameIndex;
        private readonly IReadOnlyList<IUnusedCodeFinder> _finders;

        public UnusedCodeRemover(MarkupIdentifierIndex markupIndex, SolutionNameIndex solutionNameIndex)
            : this(markupIndex, solutionNameIndex, new IUnusedCodeFinder[] { new DeadCodeFinder(), new UnusedMethodFinder(), new UnusedMemberFinder(), new UnusedTypeFinder(), new EmptyNamespaceFinder() })
        {
        }

        internal UnusedCodeRemover(MarkupIdentifierIndex markupIndex, SolutionNameIndex solutionNameIndex, IReadOnlyList<IUnusedCodeFinder> finders)
        {
            _markupIndex = markupIndex;
            _solutionNameIndex = solutionNameIndex;
            _finders = finders;
        }

        /// <summary>
        /// Runs the cycles on <paramref name="documentIds"/> (one per file) and returns the resulting solution.
        /// Only those documents (and their linked copies) change. Throws OperationCanceledException when cancelled.
        /// </summary>
        public async Task<UnusedCodeResult> RemoveAsync(
            Solution solution,
            IReadOnlyCollection<DocumentId> documentIds,
            SweepOptions options,
            IProgress<SweepProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            List<DocumentId> targets = GetTargets(solution, documentIds);
            List<IUnusedCodeFinder> finders = _finders.Where(f => f.IsEnabled(options)).ToList();
            if ((finders.Count == 0 && !options.IsEmptyFileDeletionEnabled) || targets.Count == 0)
                return UnusedCodeResult.Unchanged(solution);

            MarkupNames markupNames = options.UnusedMethodsProtectMarkupReferences
                ? _markupIndex.GetNames(solution, options.UnusedMethodsMarkupExtensions)
                : new MarkupNames();
            MarkupNames typeMarkupNames = options.EnableUnusedCode && (options.EnableRemoveUnusedTypes || options.EnableRemoveUnusedMembers)
                ? _typeNameIndex.GetNames(solution, options.UnusedMethodsMarkupExtensions + ";" + SweepOptions.DefaultUnusedMethodsMarkupExtensions + ";" + ExtraTypeNameExtensions)
                : new MarkupNames();
            ProjectScopes projectScopes = new ProjectScopes(solution);

            Dictionary<string, DocumentId> targetsByPath = targets.ToDictionary(id => solution.GetDocument(id)!.FilePath!, id => id, StringComparer.OrdinalIgnoreCase);
            HashSet<string> targetPaths = new HashSet<string>(targetsByPath.Keys, StringComparer.OrdinalIgnoreCase);
            HashSet<string> blockedKeys = new HashSet<string>(StringComparer.Ordinal);
            CompilationVerifier verifier = new CompilationVerifier(solution);
            ConcurrentDictionary<DocumentId, SweepFailure> failures = new();
            UnusedCodeResult.Builder result = new UnusedCodeResult.Builder();
            Solution current = solution;

            while (finders.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Cycles++;

                SolutionNames names = await _solutionNameIndex.GetNamesAsync(current).ConfigureAwait(false);
                NameLookup lookup = new NameLookup(current, projectScopes, names, markupNames, typeMarkupNames);
                CycleContext context = new CycleContext(current, options, lookup, targetPaths, blockedKeys);
                List<DocumentId> active = targets.Where(id => !failures.ContainsKey(id)).ToList();

                List<Removal> removals = await FindRemovalsAsync(context, active, finders, failures, progress, cancellationToken).ConfigureAwait(false);
                removals = await KeepImportedNamespacesAliveAsync(removals, names, context, cancellationToken).ConfigureAwait(false);
                if (removals.Count == 0)
                    break;

                (Solution? accepted, List<Removal>? applied) = await ApplyVerifiedAsync(current, removals, targetsByPath, verifier, blockedKeys, result, cancellationToken).ConfigureAwait(false);
                if (accepted == null || applied == null)
                    break;

                current = accepted;
                result.Count(applied);
            }

            if (result.RemovedTypes > 0)
            {
                await AddFilesWithoutTypesAsync(solution, current, targets, result, cancellationToken).ConfigureAwait(false);
            }

            if (options.IsEmptyFileDeletionEnabled)
            {
                List<DocumentId> searched = targets.Where(id => !failures.ContainsKey(id)).ToList();
                result.EmptyFiles.AddRange(await EmptyFiles.FindDeletableAsync(current, searched, verifier, options, cancellationToken).ConfigureAwait(false));
            }

            return result.Build(current, failures.Values.ToList());
        }

        /// <summary>One DocumentId per file: a linked copy (another project or target framework) is handled with its file.</summary>
        private static List<DocumentId> GetTargets(Solution solution, IReadOnlyCollection<DocumentId> documentIds)
        {
            HashSet<DocumentId> seen = new HashSet<DocumentId>();
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<DocumentId> targets = new List<DocumentId>();

            foreach (DocumentId id in documentIds)
            {
                Document? document = solution.GetDocument(id);
                if (document?.FilePath == null || document.Project.Language is not (LanguageNames.CSharp or LanguageNames.VisualBasic) || !seen.Add(id) || !paths.Add(document.FilePath))
                    continue;

                targets.Add(id);
                foreach (DocumentId linked in document.GetLinkedDocumentIds())
                {
                    seen.Add(linked);
                }
            }

            return targets;
        }

        private static async Task<List<Removal>> FindRemovalsAsync(
            CycleContext context,
            List<DocumentId> targets,
            List<IUnusedCodeFinder> finders,
            ConcurrentDictionary<DocumentId, SweepFailure> failures,
            IProgress<SweepProgress>? progress,
            CancellationToken cancellationToken)
        {
            ConcurrentBag<Removal> found = new();
            int started = 0;

            using (SemaphoreSlim throttler = new SemaphoreSlim(Environment.ProcessorCount))
            {
                IEnumerable<Task> tasks = targets.Select(id => Task.Run(async () =>
                {
                    await throttler.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        Document document = context.Solution.GetDocument(id)!;
                        progress?.Report(new SweepProgress(Interlocked.Increment(ref started), targets.Count, document.FilePath ?? document.Name));

                        try
                        {
                            foreach (Removal removal in await FindInAllCopiesAsync(document, finders, context, cancellationToken).ConfigureAwait(false))
                            {
                                found.Add(removal);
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
            return found
                .GroupBy(r => r.Location)
                .Select(g => g.First())
                .OrderBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Span.Start)
                .ToList();
        }

        /// <summary>
        /// What can go from a file: what every copy of it agrees on (linked documents share the text, so the same
        /// node has the same span in each one). Empty when any copy has compile errors.
        /// </summary>
        private static async Task<List<Removal>> FindInAllCopiesAsync(Document document, List<IUnusedCodeFinder> finders, CycleContext context, CancellationToken cancellationToken)
        {
            List<Removal>? removals = await FindInDocumentAsync(document, finders, context, cancellationToken).ConfigureAwait(false);
            if (removals == null || removals.Count == 0)
                return new List<Removal>();

            HashSet<(string, TextSpan, RemovalAction)> agreed = new HashSet<(string, TextSpan, RemovalAction)>(removals.Select(r => r.Location));
            foreach (DocumentId linkedId in document.GetLinkedDocumentIds())
            {
                Document? linked = context.Solution.GetDocument(linkedId);
                if (linked == null)
                    continue;

                List<Removal>? linkedRemovals = await FindInDocumentAsync(linked, finders, context, cancellationToken).ConfigureAwait(false);
                if (linkedRemovals == null)
                    return new List<Removal>();

                agreed.IntersectWith(linkedRemovals.Select(r => r.Location));
                if (agreed.Count == 0)
                    return new List<Removal>();
            }

            return removals.Where(r => agreed.Contains(r.Location)).ToList();
        }

        private static async Task<List<Removal>?> FindInDocumentAsync(Document document, List<IUnusedCodeFinder> finders, CycleContext context, CancellationToken cancellationToken)
        {
            SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (model == null || root == null || await context.HasErrorsAsync(document, cancellationToken).ConfigureAwait(false))
                return null;

            List<Removal> removals = new List<Removal>();
            foreach (IUnusedCodeFinder finder in finders)
            {
                removals.AddRange(await finder.FindAsync(document, model, root, context, cancellationToken).ConfigureAwait(false));
            }

            List<TextSpan> conditional = ConditionalBlocks(root);
            return conditional.Count == 0
                ? removals
                : removals.Where(r => !conditional.Any(block => block.OverlapsWith(r.Span) && !r.Span.Contains(block))).ToList();
        }

        /// <summary>
        /// Spans from each #if to its #endif. Code inside one depends on the build configuration, so nothing inside is
        /// removed (it would also leave an empty #if block); removing a whole element that contains the block is fine.
        /// </summary>
        internal static List<TextSpan> ConditionalBlocks(SyntaxNode root)
        {
            List<TextSpan> blocks = new List<TextSpan>();
            Stack<int> open = new Stack<int>();
            foreach (SyntaxTrivia trivia in root.DescendantTrivia())
            {
                if (!trivia.IsDirective)
                    continue;

                if (trivia.IsKind(CS.SyntaxKind.IfDirectiveTrivia) || trivia.IsKind(VB.SyntaxKind.IfDirectiveTrivia))
                {
                    open.Push(trivia.FullSpan.Start);
                }
                else if ((trivia.IsKind(CS.SyntaxKind.EndIfDirectiveTrivia) || trivia.IsKind(VB.SyntaxKind.EndIfDirectiveTrivia)) && open.Count > 0)
                {
                    blocks.Add(TextSpan.FromBounds(open.Pop(), trivia.FullSpan.End));
                }
            }

            while (open.Count > 0)
            {
                blocks.Add(TextSpan.FromBounds(open.Pop(), root.FullSpan.End));
            }

            return blocks;
        }

        /// <summary>
        /// Removing every type of a namespace that some file imports (using / Imports) would leave that import empty:
        /// those types stay, unless every import of it is a plain directive in a selected file that no longer uses the
        /// namespace once this cycle's removals are done (<see cref="ImportReleases"/>). Then those directives go too, in
        /// the same cycle and under one removal key with the types, so the compile check keeps or undoes them together.
        /// Imports in files that are not selected and VB project imports always keep the types.
        /// </summary>
        private static async Task<List<Removal>> KeepImportedNamespacesAliveAsync(List<Removal> removals, SolutionNames names, CycleContext context, CancellationToken cancellationToken)
        {
            HashSet<string> keptKeys = new HashSet<string>(StringComparer.Ordinal);
            List<(HashSet<string> TypeKeys, string Key, List<SyntaxNode> Directives, string Namespace)> releases = new List<(HashSet<string>, string, List<SyntaxNode>, string)>();

            foreach (IGrouping<string, Removal> group in removals.Where(r => r.Kind == RemovalKind.Type && r.Namespace != null).GroupBy(r => r.Namespace!, StringComparer.OrdinalIgnoreCase))
            {
                int removedTypes = group.Select(r => r.ElementKey).Distinct().Count();
                if (removedTypes < group.First().NamespaceMemberCount || !names.ImportedNamespaces.Contains(group.Key))
                    continue;

                HashSet<string> typeKeys = new HashSet<string>(group.Select(r => r.Key), StringComparer.Ordinal);
                string key = "Imports|" + group.Key + "|" + string.Join("+", typeKeys.OrderBy(k => k, StringComparer.Ordinal));
                List<SyntaxNode>? directives = context.BlockedKeys.Contains(key)
                    ? null
                    : await ImportReleases.FindAsync(group.Key, context, removals, cancellationToken).ConfigureAwait(false);

                if (directives == null)
                {
                    keptKeys.UnionWith(typeKeys);
                }
                else
                {
                    releases.Add((typeKeys, key, directives, group.Key));
                }
            }

            if (keptKeys.Count == 0 && releases.Count == 0)
                return removals;

            List<Removal> result = removals.Where(r => !keptKeys.Contains(r.Key)).ToList();
            Dictionary<string, string> renamed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach ((HashSet<string> typeKeys, string key, List<SyntaxNode> directives, string ns) in releases.Where(r => !r.TypeKeys.Overlaps(keptKeys)))
            {
                string shared = key;
                foreach (string typeKey in typeKeys.Where(renamed.ContainsKey).ToList())
                {
                    string previous = renamed[typeKey];
                    foreach (string other in renamed.Where(pair => pair.Value == previous).Select(pair => pair.Key).ToList())
                    {
                        renamed[other] = shared;
                    }

                    foreach (Removal removal in result.Where(r => r.Key == previous))
                    {
                        removal.Key = shared;
                    }
                }

                foreach (string typeKey in typeKeys)
                {
                    renamed[typeKey] = shared;
                }

                foreach (SyntaxNode directive in directives)
                {
                    result.Add(new Removal(shared, RemovalKind.Import, directive, ns.Split('.'))
                    {
                        ElementKey = RemovalKind.Import + "|" + directive.SyntaxTree.FilePath.ToUpperInvariant() + "|" + ns
                    });
                }
            }

            foreach (Removal removal in result.Where(r => renamed.ContainsKey(r.Key)))
            {
                removal.Key = renamed[removal.Key];
            }

            return result
                .GroupBy(r => r.Location)
                .Select(g => g.First())
                .OrderBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Span.Start)
                .ToList();
        }

        /// <summary>
        /// Applies the removals and checks the build. New errors block the removals that caused them and the rest is
        /// checked again. Null when nothing can be applied: the cause of an error cannot be told (the cycle is
        /// discarded), the attempts run out, or every removal got blocked.
        /// </summary>
        private static async Task<(Solution? Solution, List<Removal>? Applied)> ApplyVerifiedAsync(
            Solution current,
            List<Removal> removals,
            Dictionary<string, DocumentId> targetsByPath,
            CompilationVerifier verifier,
            HashSet<string> blockedKeys,
            UnusedCodeResult.Builder result,
            CancellationToken cancellationToken)
        {
            for (int attempt = 0; attempt < MaxVerifyAttempts && removals.Count > 0; attempt++)
            {
                (Solution candidate, List<DocumentId> changed, List<Removal> applied) = await ApplyAsync(current, removals, targetsByPath, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<Diagnostic> newErrors = await verifier.FindNewErrorsAsync(candidate, changed, cancellationToken).ConfigureAwait(false);
                if (newErrors.Count == 0)
                    return (candidate, applied);

                HashSet<string>? culprits = FindCulprits(newErrors, applied);
                if (culprits == null)
                {
                    result.DiscardedCycles++;
                    return (null, null);
                }

                blockedKeys.UnionWith(culprits);
                blockedKeys.UnionWith(removals.Where(r => culprits.Contains(r.Key)).Select(r => r.ElementKey));
                result.UndoneRemovals += culprits.Count;
                removals = removals.Where(r => !culprits.Contains(r.Key)).ToList();
            }

            if (removals.Count > 0)
            {
                result.DiscardedCycles++;
            }

            return (null, null);
        }

        /// <summary>
        /// The removals behind each new error: those whose name the message quotes ('Name'), otherwise every removal
        /// in the file of the error. Null when an error matches none.
        /// </summary>
        private static HashSet<string>? FindCulprits(IReadOnlyList<Diagnostic> errors, List<Removal> removals)
        {
            HashSet<string> culprits = new HashSet<string>(StringComparer.Ordinal);

            foreach (Diagnostic error in errors)
            {
                HashSet<string> quoted = new HashSet<string>(
                    QuotedName.Matches(error.GetMessage(CultureInfo.InvariantCulture)).Cast<Match>().SelectMany(m => MarkupIdentifierIndex.Tokenize(m.Groups[1].Value)),
                    StringComparer.OrdinalIgnoreCase);

                List<string> matched = removals.Where(r => r.Names.Any(quoted.Contains)).Select(r => r.Key).ToList();
                if (matched.Count == 0)
                {
                    string? path = error.Location.SourceTree?.FilePath;
                    matched = removals.Where(r => path != null && string.Equals(r.FilePath, path, StringComparison.OrdinalIgnoreCase)).Select(r => r.Key).ToList();
                }

                if (matched.Count == 0)
                    return null;

                culprits.UnionWith(matched);
            }

            return culprits;
        }

        /// <summary>The solution with the removals applied to each file and its linked copies, and the removals that took effect.</summary>
        private static async Task<(Solution Solution, List<DocumentId> Changed, List<Removal> Applied)> ApplyAsync(
            Solution current,
            List<Removal> removals,
            Dictionary<string, DocumentId> targetsByPath,
            CancellationToken cancellationToken)
        {
            Solution candidate = current;
            List<DocumentId> changed = new List<DocumentId>();
            List<Removal> applied = new List<Removal>();

            foreach (IGrouping<string, Removal> file in removals.GroupBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                if (!targetsByPath.TryGetValue(file.Key, out DocumentId? documentId))
                    continue;

                Document document = current.GetDocument(documentId)!;
                SyntaxNode root = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
                (SyntaxNode newRoot, List<Removal> fileApplied) = Rewrite(root, file.ToList());
                if (fileApplied.Count == 0)
                    continue;

                SourceText text = await document.WithSyntaxRoot(newRoot).GetTextAsync(cancellationToken).ConfigureAwait(false);
                List<DocumentId> ids = document.GetLinkedDocumentIds().Insert(0, documentId).ToList();
                candidate = candidate.WithDocumentText(ids, text, PreservationMode.PreserveIdentity);
                changed.AddRange(ids);
                applied.AddRange(fileApplied);
            }

            return (candidate, changed, applied);
        }

        /// <summary>
        /// Removes the nodes of one file (a node inside another removed node is dropped) and unwraps the labels.
        /// A variable of a multi-variable declaration is taken out of its list keeping the spacing of the others.
        /// Unbalanced #region / #if directives of removed nodes are kept; the rest of the file is untouched.
        /// </summary>
        private static (SyntaxNode Root, List<Removal> Applied) Rewrite(SyntaxNode root, List<Removal> removals)
        {
            Dictionary<SyntaxNode, Removal> nodes = new Dictionary<SyntaxNode, Removal>();
            foreach (Removal removal in removals)
            {
                SyntaxNode? node = root.DescendantNodesAndSelf(removal.Span).FirstOrDefault(n => n.Span == removal.Span && n.RawKind == removal.RawKind);
                if (node != null && node != root && !nodes.ContainsKey(node))
                {
                    nodes.Add(node, removal);
                }
            }

            List<SyntaxNode> kept = nodes.Keys
                .Where(node => !node.Ancestors().Any(a => nodes.TryGetValue(a, out Removal? outer) && outer.Action == RemovalAction.Remove))
                .ToList();
            if (kept.Count == 0)
                return (root, new List<Removal>());

            Dictionary<SyntaxNode, HashSet<int>> listDrops = new Dictionary<SyntaxNode, HashSet<int>>();
            List<SyntaxNode> replaced = new List<SyntaxNode>();
            foreach (SyntaxNode node in kept)
            {
                if (nodes[node].Action == RemovalAction.Remove && SeparatedLists.TryGetIndex(node, out SyntaxNode? owner, out int index))
                {
                    if (!listDrops.TryGetValue(owner!, out HashSet<int>? drops))
                    {
                        listDrops[owner!] = drops = new HashSet<int>();
                        replaced.Add(owner!);
                    }

                    drops.Add(index);
                }
                else
                {
                    replaced.Add(node);
                }
            }

            (Dictionary<SyntaxNode, SyntaxTriviaList> ownLeading, Dictionary<SyntaxToken, SyntaxTriviaList> movedTrivia, HashSet<SyntaxNode> skipped) =
                PlanDirectiveMoves(replaced.Where(n => !listDrops.ContainsKey(n) && nodes[n].Action == RemovalAction.Remove).ToList());
            replaced.RemoveAll(skipped.Contains);
            kept.RemoveAll(skipped.Contains);
            if (replaced.Count == 0)
                return (root, new List<Removal>());

            SyntaxNode marked = root.ReplaceSyntax(
                replaced,
                (original, rewritten) =>
                {
                    if (listDrops.TryGetValue(original, out HashSet<int>? drops))
                        return SeparatedLists.Drop(rewritten, drops);

                    if (nodes[original].Action == RemovalAction.UnwrapLabel && rewritten is CSSyntax.LabeledStatementSyntax labeled)
                        return UnwrapLabel(labeled);

                    SyntaxNode removable = ownLeading.TryGetValue(original, out SyntaxTriviaList leading) ? rewritten.WithLeadingTrivia(leading) : rewritten;
                    bool keepsLeading = nodes[original].Kind is RemovalKind.Namespace or RemovalKind.Import && !removable.GetLeadingTrivia().All(EmptyNamespaces.IsBlank);
                    return removable.WithAdditionalAnnotations(keepsLeading ? RemoveKeepingLeadingMark : RemoveMark);
                },
                movedTrivia.Keys,
                (original, rewritten) => rewritten.WithTrailingTrivia(rewritten.TrailingTrivia.AddRange(movedTrivia[original])),
                Enumerable.Empty<SyntaxTrivia>(),
                (original, rewritten) => rewritten);

            SyntaxNode result = RemoveMarked(marked, RemoveMark, SyntaxRemoveOptions.KeepUnbalancedDirectives);
            result = RemoveMarked(result, RemoveKeepingLeadingMark, SyntaxRemoveOptions.KeepUnbalancedDirectives | SyntaxRemoveOptions.KeepLeadingTrivia);
            return (result, kept.Select(n => nodes[n]).ToList());
        }

        private static SyntaxNode RemoveMarked(SyntaxNode root, SyntaxAnnotation mark, SyntaxRemoveOptions options)
        {
            List<SyntaxNode> toRemove = root.GetAnnotatedNodes(mark).ToList();
            return toRemove.Count == 0 ? root : root.RemoveNodes(toRemove, options)!;
        }

        /// <summary>
        /// A node keeps in its leading trivia whatever precedes it up to the previous token: an inactive #if block or a
        /// #region that belongs to its neighbours. That part (up to the last directive or inactive code) moves to the
        /// previous token that stays, so removing the node never takes it along. A node with no such token is skipped.
        /// </summary>
        private static (Dictionary<SyntaxNode, SyntaxTriviaList> OwnLeading, Dictionary<SyntaxToken, SyntaxTriviaList> Moved, HashSet<SyntaxNode> Skipped) PlanDirectiveMoves(List<SyntaxNode> removed)
        {
            Dictionary<SyntaxNode, SyntaxTriviaList> ownLeading = new Dictionary<SyntaxNode, SyntaxTriviaList>();
            Dictionary<SyntaxToken, SyntaxTriviaList> moved = new Dictionary<SyntaxToken, SyntaxTriviaList>();
            HashSet<SyntaxNode> skipped = new HashSet<SyntaxNode>();

            foreach (SyntaxNode node in removed.OrderBy(n => n.SpanStart))
            {
                SyntaxTriviaList leading = node.GetLeadingTrivia();
                int last = -1;
                for (int i = 0; i < leading.Count; i++)
                {
                    if (leading[i].IsDirective || leading[i].IsKind(CS.SyntaxKind.DisabledTextTrivia) || leading[i].IsKind(VB.SyntaxKind.DisabledTextTrivia))
                    {
                        last = i;
                    }
                }

                if (last < 0)
                    continue;

                if (!leading[last].ToFullString().EndsWith("\n", StringComparison.Ordinal) && last + 1 < leading.Count && (leading[last + 1].IsKind(CS.SyntaxKind.EndOfLineTrivia) || leading[last + 1].IsKind(VB.SyntaxKind.EndOfLineTrivia)))
                {
                    last++;
                }

                SyntaxToken previous = node.GetFirstToken().GetPreviousToken();
                while (previous.RawKind != 0 && removed.Any(r => r.FullSpan.Contains(previous.Span)))
                {
                    previous = previous.GetPreviousToken();
                }

                if (previous.RawKind == 0)
                {
                    skipped.Add(node);
                    continue;
                }

                SyntaxTriviaList prefix = new SyntaxTriviaList(leading.Take(last + 1));
                moved[previous] = moved.TryGetValue(previous, out SyntaxTriviaList existing) ? existing.AddRange(prefix) : prefix;
                ownLeading[node] = new SyntaxTriviaList(leading.Skip(last + 1));
            }

            return (ownLeading, moved, skipped);
        }

        /// <summary>"L: x++;" → "x++;", keeping the comments before the label and the statement's indentation.</summary>
        private static SyntaxNode UnwrapLabel(CSSyntax.LabeledStatementSyntax labeled)
        {
            SyntaxTriviaList leading = labeled.GetLeadingTrivia();
            if (labeled.ColonToken.TrailingTrivia.Any(t => t.IsKind(CS.SyntaxKind.EndOfLineTrivia)))
            {
                int end = leading.Count;
                while (end > 0 && leading[end - 1].IsKind(CS.SyntaxKind.WhitespaceTrivia))
                {
                    end--;
                }

                leading = CS.SyntaxFactory.TriviaList(leading.Take(end));
            }

            return labeled.Statement.WithLeadingTrivia(leading.AddRange(labeled.Statement.GetLeadingTrivia()));
        }

        private static async Task AddFilesWithoutTypesAsync(Solution original, Solution final, List<DocumentId> targets, UnusedCodeResult.Builder result, CancellationToken cancellationToken)
        {
            foreach (DocumentId id in targets)
            {
                SyntaxNode? before = await original.GetDocument(id)!.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                SyntaxNode? after = await final.GetDocument(id)!.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (before != null && after != null && HasTypes(before) && !HasTypes(after))
                {
                    result.FilesWithoutTypes.Add(final.GetDocument(id)!.FilePath!);
                }
            }
        }

        private static bool HasTypes(SyntaxNode root)
        {
            return root.DescendantNodes().Any(n => n is CSSyntax.BaseTypeDeclarationSyntax or CSSyntax.DelegateDeclarationSyntax
                or VBSyntax.TypeBlockSyntax or VBSyntax.EnumBlockSyntax or VBSyntax.DelegateStatementSyntax);
        }
    }

    /// <summary>The solution after the unused-code phase and what that phase did.</summary>
    public sealed class UnusedCodeResult
    {
        private UnusedCodeResult(Solution solution, Builder builder, IReadOnlyList<SweepFailure> failures)
        {
            Solution = solution;
            Cycles = builder.Cycles;
            RemovedMethods = builder.RemovedMethods;
            RemovedMembers = builder.RemovedMembers;
            RemovedTypes = builder.RemovedTypes;
            RemovedDeadCode = builder.RemovedDeadCode;
            RemovedNamespaces = builder.RemovedNamespaces;
            UndoneRemovals = builder.UndoneRemovals;
            DiscardedCycles = builder.DiscardedCycles;
            FilesWithoutTypes = builder.FilesWithoutTypes;
            EmptyFiles = builder.EmptyFiles;
            Failures = failures;
        }

        public Solution Solution { get; }

        /// <summary>Cycles run, the last one included (the one that found nothing, or the discarded one).</summary>
        public int Cycles { get; }

        public int RemovedMethods { get; }

        /// <summary>Fields, constants, properties, indexers and events (each variable of a multi-variable declaration counts).</summary>
        public int RemovedMembers { get; }

        public int RemovedTypes { get; }

        /// <summary>Unreachable statements, unused local functions and unused labels.</summary>
        public int RemovedDeadCode { get; }

        /// <summary>Empty namespace declarations removed (nested ones included).</summary>
        public int RemovedNamespaces { get; }

        /// <summary>Removals undone because they broke the build; they stay blocked for the rest of the run.</summary>
        public int UndoneRemovals { get; }

        /// <summary>Cycles thrown away because a new compile error could not be traced to a removal (the phase ends there).</summary>
        public int DiscardedCycles { get; }

        /// <summary>Selected files that had types and have none left. They are not deleted.</summary>
        public IReadOnlyList<string> FilesWithoutTypes { get; }

        /// <summary>Selected files with nothing useful left that the solution builds without: they may be deleted after a confirmation.</summary>
        public IReadOnlyList<string> EmptyFiles { get; }

        /// <summary>Files whose search failed: they keep what earlier cycles removed and are not searched again.</summary>
        public IReadOnlyList<SweepFailure> Failures { get; }

        internal static UnusedCodeResult Unchanged(Solution solution) => new Builder().Build(solution, Array.Empty<SweepFailure>());

        internal sealed class Builder
        {
            private readonly HashSet<string> _counted = new HashSet<string>(StringComparer.Ordinal);

            public int Cycles { get; set; }

            public int RemovedMethods { get; private set; }

            public int RemovedMembers { get; private set; }

            public int RemovedTypes { get; private set; }

            public int RemovedDeadCode { get; private set; }

            public int RemovedNamespaces { get; private set; }

            public int UndoneRemovals { get; set; }

            public int DiscardedCycles { get; set; }

            public List<string> FilesWithoutTypes { get; } = new List<string>();

            public List<string> EmptyFiles { get; } = new List<string>();

            /// <summary>A partial type has one removal per part with the same element key: it counts once.</summary>
            public void Count(IEnumerable<Removal> applied)
            {
                foreach (Removal removal in applied.Where(r => _counted.Add(r.Kind == RemovalKind.Type ? r.ElementKey : r.ElementKey + "@" + r.Location)))
                {
                    switch (removal.Kind)
                    {
                        case RemovalKind.Method:
                            RemovedMethods++;
                            break;
                        case RemovalKind.Member:
                            RemovedMembers += removal.MemberCount ?? Math.Max(1, removal.Names.Count);
                            break;
                        case RemovalKind.Type:
                            RemovedTypes++;
                            break;
                        case RemovalKind.Import:
                            break;
                        case RemovalKind.Namespace:
                            RemovedNamespaces += removal.NamespaceCount;
                            break;
                        default:
                            RemovedDeadCode++;
                            break;
                    }
                }
            }

            public UnusedCodeResult Build(Solution solution, IReadOnlyList<SweepFailure> failures) => new UnusedCodeResult(solution, this, failures);
        }
    }
}
