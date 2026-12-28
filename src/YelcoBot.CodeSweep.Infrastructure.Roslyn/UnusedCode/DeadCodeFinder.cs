using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Dead code inside methods:
    /// - Statements that follow return, throw, break, continue, goto, yield break (VB: Return, Throw, Exit, Continue,
    ///   GoTo, End) in the same block and that the compiler's flow analysis confirms can never run. It stops at a label
    ///   and keeps local functions, declarations used elsewhere in the member, statements with a label, a yield or a
    ///   preprocessor directive inside.
    /// - C# local functions that nothing in the member references (attributed and extern ones are kept).
    /// - Labels that no goto targets: C# keeps the statement ("L: x++;" → "x++;"); VB removes a label alone on its line,
    ///   and none in a method that uses On Error, Resume or Erl.
    /// Names in inactive #if code are kept.
    /// </summary>
    internal sealed class DeadCodeFinder : IUnusedCodeFinder
    {
        public bool IsEnabled(SweepOptions options) => options.EnableUnusedCode && options.IsDeadCodeEnabled;

        public Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
        {
            List<Removal> removals = new List<Removal>();
            SweepOptions options = context.Options;

            foreach (SyntaxNode node in root.DescendantNodes())
            {
                cancellationToken.ThrowIfCancellationRequested();

                IReadOnlyList<SyntaxNode>? statements = GetStatementList(node);
                if (statements != null && options.EnableRemoveUnreachableCode)
                {
                    AddUnreachable(statements, model, root, context, removals, cancellationToken);
                }

                Removal? removal = node switch
                {
                    CSSyntax.LocalFunctionStatementSyntax localFunction when options.EnableRemoveUnusedLocalFunctions => FindUnusedLocalFunction(localFunction, model, root, context, cancellationToken),
                    CSSyntax.LabeledStatementSyntax labeled when options.EnableRemoveUnusedLabels => FindUnusedLabel(labeled, model, root, context, cancellationToken),
                    VBSyntax.LabelStatementSyntax label when options.EnableRemoveUnusedLabels => FindUnusedLabel(label, model, context),
                    _ => null
                };

                if (removal != null)
                {
                    removals.Add(removal);
                }
            }

            return Task.FromResult<IReadOnlyList<Removal>>(removals);
        }

        private static IReadOnlyList<SyntaxNode>? GetStatementList(SyntaxNode node)
        {
            return node switch
            {
                CSSyntax.BlockSyntax block => block.Statements,
                CSSyntax.SwitchSectionSyntax section => section.Statements,
                VBSyntax.MethodBlockBaseSyntax block => block.Statements,
                VBSyntax.MultiLineIfBlockSyntax block => block.Statements,
                VBSyntax.ElseIfBlockSyntax block => block.Statements,
                VBSyntax.ElseBlockSyntax block => block.Statements,
                VBSyntax.ForOrForEachBlockSyntax block => block.Statements,
                VBSyntax.WhileBlockSyntax block => block.Statements,
                VBSyntax.DoLoopBlockSyntax block => block.Statements,
                VBSyntax.CaseBlockSyntax block => block.Statements,
                VBSyntax.TryBlockSyntax block => block.Statements,
                VBSyntax.CatchBlockSyntax block => block.Statements,
                VBSyntax.FinallyBlockSyntax block => block.Statements,
                VBSyntax.UsingBlockSyntax block => block.Statements,
                VBSyntax.SyncLockBlockSyntax block => block.Statements,
                VBSyntax.WithBlockSyntax block => block.Statements,
                VBSyntax.MultiLineLambdaExpressionSyntax lambda => lambda.Statements,
                _ => null
            };
        }

        private static void AddUnreachable(IReadOnlyList<SyntaxNode> statements, SemanticModel model, SyntaxNode root, CycleContext context, List<Removal> removals, CancellationToken cancellationToken)
        {
            for (int i = 0; i < statements.Count - 1; i++)
            {
                if (!IsJump(statements[i]))
                    continue;

                int k = i + 1;
                for (; k < statements.Count; k++)
                {
                    SyntaxNode statement = statements[k];
                    if (IsLabel(statement) || statement.ContainsDirectives || statement.DescendantNodesAndSelf().Any(n => IsLabel(n) || IsYield(n)))
                        break;

                    if (statement is CSSyntax.LocalFunctionStatementSyntax || DeclaresLocalUsedElsewhere(statement, model, root, cancellationToken))
                        continue;

                    if (!IsUnreachable(statement, model))
                        break;

                    string key = KeyOf(statement, model, "stmt|" + new string(statement.ToString().Where(c => !char.IsWhiteSpace(c)).ToArray()));
                    if (!context.BlockedKeys.Contains(key))
                    {
                        removals.Add(new Removal(key, RemovalKind.DeadCode, statement, Array.Empty<string>()));
                    }
                }

                i = k - 1;
            }
        }

        private static bool IsUnreachable(SyntaxNode statement, SemanticModel model)
        {
            try
            {
                ControlFlowAnalysis? flow = model.AnalyzeControlFlow(statement);
                return flow != null && flow.Succeeded && !flow.StartPointIsReachable;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static bool IsJump(SyntaxNode statement)
        {
            return statement is CSSyntax.ReturnStatementSyntax
                or CSSyntax.ThrowStatementSyntax
                or CSSyntax.BreakStatementSyntax
                or CSSyntax.ContinueStatementSyntax
                or CSSyntax.GotoStatementSyntax
                or VBSyntax.ReturnStatementSyntax
                or VBSyntax.ThrowStatementSyntax
                or VBSyntax.ExitStatementSyntax
                or VBSyntax.ContinueStatementSyntax
                or VBSyntax.GoToStatementSyntax
                || statement.IsKind(CS.SyntaxKind.YieldBreakStatement)
                || statement.IsKind(VB.SyntaxKind.EndStatement);
        }

        private static bool IsLabel(SyntaxNode node) => node is CSSyntax.LabeledStatementSyntax or VBSyntax.LabelStatementSyntax;

        private static bool IsYield(SyntaxNode node) => node is CSSyntax.YieldStatementSyntax or VBSyntax.YieldStatementSyntax;

        /// <summary>A local declared by the statement is referenced somewhere else in the member: keep the declaration.</summary>
        private static bool DeclaresLocalUsedElsewhere(SyntaxNode statement, SemanticModel model, SyntaxNode root, CancellationToken cancellationToken)
        {
            IEnumerable<SyntaxNode> declarators = statement switch
            {
                CSSyntax.LocalDeclarationStatementSyntax local => local.Declaration.Variables,
                VBSyntax.LocalDeclarationStatementSyntax local => local.Declarators.SelectMany(d => d.Names),
                _ => Enumerable.Empty<SyntaxNode>()
            };

            foreach (SyntaxNode declarator in declarators)
            {
                ISymbol? local = model.GetDeclaredSymbol(declarator, cancellationToken);
                if (local != null && IsReferencedIn(GetScope(statement, root), local, statement, model, cancellationToken))
                    return true;
            }

            return false;
        }

        private static Removal? FindUnusedLocalFunction(CSSyntax.LocalFunctionStatementSyntax localFunction, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
        {
            if (localFunction.AttributeLists.Count > 0 || localFunction.Modifiers.Any(m => m.IsKind(CS.SyntaxKind.ExternKeyword)))
                return null;

            if (model.GetDeclaredSymbol(localFunction, cancellationToken) is not IMethodSymbol symbol || context.Names.InDisabledCode(localFunction.SyntaxTree, symbol.Name))
                return null;

            if (IsReferencedIn(GetScope(localFunction, root), symbol, localFunction, model, cancellationToken))
                return null;

            string key = KeyOf(localFunction, model, "localfn|" + symbol.Name);
            return context.BlockedKeys.Contains(key) ? null : new Removal(key, RemovalKind.DeadCode, localFunction, new[] { symbol.Name });
        }

        private static Removal? FindUnusedLabel(CSSyntax.LabeledStatementSyntax labeled, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
        {
            if (model.GetDeclaredSymbol(labeled, cancellationToken) is not ILabelSymbol label || context.Names.InDisabledCode(labeled.SyntaxTree, label.Name))
                return null;

            bool used = GetScope(labeled, root)
                .DescendantNodes()
                .OfType<CSSyntax.GotoStatementSyntax>()
                .Where(g => g.IsKind(CS.SyntaxKind.GotoStatement) && g.Expression != null)
                .Any(g => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(g.Expression!, cancellationToken).Symbol, label));
            if (used)
                return null;

            string key = KeyOf(labeled, model, "label|" + label.Name);
            if (context.BlockedKeys.Contains(key))
                return null;

            bool removeWhole = labeled.Statement is CSSyntax.EmptyStatementSyntax && labeled.Parent is CSSyntax.BlockSyntax;
            return new Removal(key, RemovalKind.DeadCode, labeled, new[] { label.Name }, removeWhole ? RemovalAction.Remove : RemovalAction.UnwrapLabel);
        }

        private static Removal? FindUnusedLabel(VBSyntax.LabelStatementSyntax label, SemanticModel model, CycleContext context)
        {
            SyntaxNode? scope = label.Ancestors().FirstOrDefault(a => a is VBSyntax.MethodBlockBaseSyntax or VBSyntax.MultiLineLambdaExpressionSyntax);
            string name = label.LabelToken.ValueText;
            if (scope == null || context.Names.InDisabledCode(label.SyntaxTree, name) || !IsAloneOnItsLine(label))
                return null;

            bool usesErrorHandling = scope.DescendantNodes().Any(n =>
                n is VBSyntax.OnErrorGoToStatementSyntax or VBSyntax.OnErrorResumeNextStatementSyntax or VBSyntax.ResumeStatementSyntax
                || n is VBSyntax.IdentifierNameSyntax identifier && identifier.Identifier.ValueText.Equals("Erl", StringComparison.OrdinalIgnoreCase));
            if (usesErrorHandling)
                return null;

            bool used = scope.DescendantNodes()
                .OfType<VBSyntax.GoToStatementSyntax>()
                .Any(g => g.Label.LabelToken.ValueText.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (used)
                return null;

            string key = KeyOf(label, model, "label|" + name);
            return context.BlockedKeys.Contains(key) ? null : new Removal(key, RemovalKind.DeadCode, label, new[] { name });
        }

        /// <summary>Nothing else on the label's line, so removing it does not pull the next statement's indentation.</summary>
        private static bool IsAloneOnItsLine(SyntaxNode node)
        {
            SyntaxToken next = node.GetLastToken().GetNextToken();
            if (next.RawKind == 0)
                return true;

            Microsoft.CodeAnalysis.Text.SourceText text = node.SyntaxTree.GetText();
            return text.Lines.GetLineFromPosition(node.Span.End).LineNumber != text.Lines.GetLineFromPosition(next.SpanStart).LineNumber;
        }

        /// <summary>The member that contains the node (the whole file for C# top-level statements).</summary>
        private static SyntaxNode GetScope(SyntaxNode node, SyntaxNode root)
        {
            SyntaxNode? member = node.Ancestors().FirstOrDefault(a => a is CSSyntax.MemberDeclarationSyntax or VBSyntax.MethodBlockBaseSyntax or VBSyntax.PropertyBlockSyntax or VBSyntax.EventBlockSyntax);
            return member is null or CSSyntax.GlobalStatementSyntax ? root : member;
        }

        private static bool IsReferencedIn(SyntaxNode scope, ISymbol symbol, SyntaxNode own, SemanticModel model, CancellationToken cancellationToken)
        {
            StringComparison comparison = symbol.Language == LanguageNames.VisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            foreach (SyntaxNode node in scope.DescendantNodes())
            {
                string? name = node switch
                {
                    CSSyntax.SimpleNameSyntax simple => simple.Identifier.ValueText,
                    VBSyntax.SimpleNameSyntax simple => simple.Identifier.ValueText,
                    _ => null
                };

                if (name == null || !name.Equals(symbol.Name, comparison) || own.Span.Contains(node.Span))
                    continue;

                SymbolInfo info = model.GetSymbolInfo(node, cancellationToken);
                if (Matches(info.Symbol, symbol) || info.CandidateSymbols.Any(c => Matches(c, symbol)))
                    return true;
            }

            return false;
        }

        private static bool Matches(ISymbol? candidate, ISymbol symbol)
        {
            return candidate != null && SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, symbol.OriginalDefinition);
        }

        private static string KeyOf(SyntaxNode node, SemanticModel model, string what)
        {
            string member = model.GetEnclosingSymbol(node.SpanStart)?.ToDisplayString() ?? string.Empty;
            return RemovalKind.DeadCode + "|" + node.SyntaxTree.FilePath.ToUpperInvariant() + "|" + member + "|" + what;
        }
    }
}
