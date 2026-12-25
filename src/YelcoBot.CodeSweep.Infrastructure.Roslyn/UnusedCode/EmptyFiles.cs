using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Selected files with nothing useful left after the cleanup, offered for deletion. A file qualifies when it only
    /// holds spaces, normal using / Imports, VB Option statements, the license header (comments before its first
    /// token) and, when empty namespaces are not removed, empty namespaces. Never a file with types, top-level
    /// statements, global using, extern alias, assembly or module attributes, directives or other comments; never a
    /// designer, generated or code-behind file (Name.Designer.cs, Default.aspx.vb, App.xaml.cs…); never a file that a
    /// project links from outside its folder. The solution must build without the files, with no new errors: those
    /// that break it are left out.
    /// </summary>
    internal static class EmptyFiles
    {
        /// <summary>Inner extensions of designer, generated and code-behind files, besides the markup extensions.</summary>
        private const string DependentExtensions = ".designer;.g;.g.i;.generated;.i;.master;.asax;.ashx;.asmx;.svc;.xaml;.axaml;.cshtml;.vbhtml;.razor;.aspx;.ascx;.resx;.settings;.config;.tt";

        public static async Task<List<string>> FindDeletableAsync(
            Solution solution,
            IReadOnlyList<DocumentId> targets,
            CompilationVerifier verifier,
            SweepOptions options,
            CancellationToken cancellationToken)
        {
            HashSet<string> dependentExtensions = new HashSet<string>(
                (DependentExtensions + ";" + SweepOptions.DefaultUnusedMethodsMarkupExtensions + ";" + options.UnusedMethodsMarkupExtensions)
                    .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(e => e.Trim())
                    .Select(e => e.StartsWith(".", StringComparison.Ordinal) ? e : "." + e),
                StringComparer.OrdinalIgnoreCase);

            List<Document> candidates = new List<Document>();
            foreach (DocumentId id in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Document? document = solution.GetDocument(id);
                if (document?.FilePath == null || IsDependentName(document.FilePath, dependentExtensions) || !AreAllCopiesInsideTheirProject(document))
                    continue;

                SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (root != null && IsEmpty(root, allowEmptyNamespaces: !options.EnableRemoveEmptyNamespaces))
                {
                    candidates.Add(document);
                }
            }

            if (candidates.Count == 0)
                return new List<string>();

            if (await BuildsWithoutAsync(solution, candidates, verifier, cancellationToken).ConfigureAwait(false))
                return candidates.Select(d => d.FilePath!).ToList();

            List<Document> safe = new List<Document>();
            foreach (Document candidate in candidates)
            {
                if (await BuildsWithoutAsync(solution, new[] { candidate }, verifier, cancellationToken).ConfigureAwait(false))
                {
                    safe.Add(candidate);
                }
            }

            return safe.Count > 0 && await BuildsWithoutAsync(solution, safe, verifier, cancellationToken).ConfigureAwait(false)
                ? safe.Select(d => d.FilePath!).ToList()
                : new List<string>();
        }

        /// <summary>Nothing useful in the file (see the class summary).</summary>
        public static bool IsEmpty(SyntaxNode root, bool allowEmptyNamespaces)
        {
            switch (root)
            {
                case CSSyntax.CompilationUnitSyntax cs:
                    if (cs.Externs.Count > 0 || cs.AttributeLists.Count > 0 || cs.Usings.Any(u => u.GlobalKeyword.IsKind(CS.SyntaxKind.GlobalKeyword)))
                        return false;
                    if (!cs.Members.All(m => allowEmptyNamespaces && EmptyNamespaces.IsDeclaration(m) && EmptyNamespaces.IsEmpty(m)))
                        return false;
                    break;

                case VBSyntax.CompilationUnitSyntax vb:
                    if (vb.Attributes.Count > 0)
                        return false;
                    if (!vb.Members.All(m => allowEmptyNamespaces && EmptyNamespaces.IsDeclaration(m) && EmptyNamespaces.IsEmpty(m)))
                        return false;
                    break;

                default:
                    return false;
            }

            SyntaxToken first = root.GetFirstToken(includeZeroWidth: true);
            foreach (SyntaxTrivia trivia in root.DescendantTrivia())
            {
                if (EmptyNamespaces.IsBlank(trivia))
                    continue;

                if (!EmptyNamespaces.IsComment(trivia) || !first.LeadingTrivia.Contains(trivia))
                    return false;
            }

            return true;
        }

        /// <summary>Name.Designer.cs, Default.aspx.vb, App.xaml.cs, Model.g.cs…: the file belongs to another one.</summary>
        private static bool IsDependentName(string path, ISet<string> dependentExtensions)
        {
            string inner = Path.GetExtension(Path.GetFileNameWithoutExtension(path));
            return !string.IsNullOrEmpty(inner) && dependentExtensions.Contains(inner);
        }

        /// <summary>Every project that has the file holds it in its own folder: a file linked from outside one is kept.</summary>
        private static bool AreAllCopiesInsideTheirProject(Document document)
        {
            foreach (Document? copy in document.GetLinkedDocumentIds().Select(document.Project.Solution.GetDocument).Prepend(document))
            {
                string? projectPath = copy?.Project.FilePath;
                string? folder = projectPath == null ? null : Path.GetDirectoryName(projectPath);
                if (copy?.FilePath == null || folder == null || folder.Length == 0
                    || !copy.FilePath.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }

        private static async Task<bool> BuildsWithoutAsync(Solution solution, IReadOnlyCollection<Document> documents, CompilationVerifier verifier, CancellationToken cancellationToken)
        {
            List<DocumentId> ids = documents.SelectMany(d => d.GetLinkedDocumentIds().Prepend(d.Id)).Distinct().ToList();
            Solution candidate = solution.RemoveDocuments(ids.ToImmutableArray());
            IReadOnlyList<Diagnostic> newErrors = await verifier.FindNewErrorsAsync(candidate, ids, cancellationToken).ConfigureAwait(false);
            return newErrors.Count == 0;
        }
    }
}
