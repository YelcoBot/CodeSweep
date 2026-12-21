using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Abstractions;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Rules
{
    /// <summary>
    /// 5.2 (C#): the accessors of a property, indexer or event are all on one line or all multi-line.
    /// If all of them have at most one statement they go on one line ("get { return _age; }"); otherwise all multi-line.
    /// Accessors with comments or directives inside, expression-bodied (get => …) or bodiless (get;) are not touched.
    /// In VB Get / Set are always multi-line: it does not apply. Only the multi-line form needs the formatter
    /// (indentation); on one line the formatter would open the braces again.
    /// </summary>
    public class UniformAccessorsRule : ISweepRule
    {
        public string Id => "UNIFORM_ACCESSORS";

        public int Order => 34;

        public bool IsEnabled(SweepOptions options) => options.EnableUniformAccessors;

        public async Task<Document> ApplyAsync(Document document, SweepOptions options, CancellationToken cancellationToken = default)
        {
            if (document.Project.Language != LanguageNames.CSharp)
                return document;

            SyntaxNode? syntaxRoot = await document.GetSyntaxRootAsync(cancellationToken);
            if (syntaxRoot == null)
                return document;

            Dictionary<AccessorListSyntax, AccessorListSyntax> replacements = new Dictionary<AccessorListSyntax, AccessorListSyntax>();

            foreach (AccessorListSyntax accessorList in syntaxRoot.DescendantNodes().OfType<AccessorListSyntax>())
            {
                List<AccessorDeclarationSyntax> accessors = accessorList.Accessors.ToList();
                if (accessors.Count < 2 || accessors.Any(a => a.Body == null || HasCommentsOrDirectives(a.Body)))
                    continue;

                List<bool> singleLine = accessors.Select(IsSingleLine).ToList();
                if (singleLine.All(s => s) || singleLine.All(s => !s))
                    continue;

                bool toSingleLine = accessors.All(a => a.Body!.Statements.Count <= 1);
                AccessorListSyntax updated = accessorList.ReplaceNodes(
                    accessors.Where((_, i) => singleLine[i] != toSingleLine),
                    (original, _) => toSingleLine ? ToSingleLine(original) : ToMultiLine(original));

                replacements[accessorList] = toSingleLine ? updated : updated.WithAdditionalAnnotations(Formatter.Annotation);
            }

            if (replacements.Count == 0)
                return document;

            Document updatedDocument = document.WithSyntaxRoot(syntaxRoot.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]));
            return await Formatter.FormatAsync(updatedDocument, Formatter.Annotation, cancellationToken: cancellationToken);
        }

        private static bool IsSingleLine(AccessorDeclarationSyntax accessor)
        {
            return !accessor.ToString().Contains('\n');
        }

        private static bool HasCommentsOrDirectives(BlockSyntax body)
        {
            return body.DescendantTrivia().Any(t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia));
        }

        /// <summary>get { return _age; }</summary>
        private static AccessorDeclarationSyntax ToSingleLine(AccessorDeclarationSyntax accessor)
        {
            BlockSyntax body = accessor.Body!;
            SyntaxTrivia space = SyntaxFactory.Space;

            BlockSyntax singleLine = SyntaxFactory.Block(
                    SyntaxFactory.Token(SyntaxKind.OpenBraceToken).WithTrailingTrivia(space),
                    SyntaxFactory.List(body.Statements.Select(s => s.WithoutLeadingTrivia().WithTrailingTrivia(space))),
                    SyntaxFactory.Token(SyntaxKind.CloseBraceToken))
                .WithTrailingTrivia(body.CloseBraceToken.TrailingTrivia);

            SyntaxToken keyword = accessor.Keyword.WithTrailingTrivia(space);
            return accessor.WithKeyword(keyword).WithBody(singleLine);
        }

        /// <summary>
        /// set
        /// {
        ///     _age = value;
        /// }
        /// </summary>
        private static AccessorDeclarationSyntax ToMultiLine(AccessorDeclarationSyntax accessor)
        {
            BlockSyntax body = accessor.Body!;
            SyntaxTrivia newLine = SyntaxFactory.ElasticCarriageReturnLineFeed;

            BlockSyntax multiLine = body
                .WithOpenBraceToken(body.OpenBraceToken.WithLeadingTrivia(newLine).WithTrailingTrivia(newLine))
                .WithStatements(SyntaxFactory.List(body.Statements.Select(s => s.WithoutLeadingTrivia().WithTrailingTrivia(newLine))))
                .WithCloseBraceToken(body.CloseBraceToken.WithLeadingTrivia(SyntaxFactory.ElasticMarker));

            return accessor.WithKeyword(accessor.Keyword.WithTrailingTrivia()).WithBody(multiLine);
        }
    }
}
