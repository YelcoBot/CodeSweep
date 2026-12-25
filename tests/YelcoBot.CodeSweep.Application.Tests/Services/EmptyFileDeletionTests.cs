using FluentAssertions;
using NSubstitute;
using Xunit;
using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Services;
using YelcoBot.CodeSweep.Application.UseCases;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;
using YelcoBot.CodeSweep.Domain.Routing;
using YelcoBot.CodeSweep.Domain.Selection;
using YelcoBot.CodeSweep.Domain.Services;

namespace YelcoBot.CodeSweep.Application.Tests.Services
{
    /// <summary>
    /// The empty files of a cleanup: one dialog with No as the default, deletion only on Yes, failures reported, and
    /// the orchestrator leaving out files with unsaved changes. The cleanup on save never asks nor deletes.
    /// </summary>
    public class EmptyFileDeletionTests
    {
        private const string Empty = @"C:\Repo\Empty.cs";
        private const string Other = @"C:\Repo\Other.vb";

        private readonly IProjectFileDeleter _fileDeleter = Substitute.For<IProjectFileDeleter>();
        private readonly IUserInteraction _userInteraction = Substitute.For<IUserInteraction>();

        private EmptyFileDeletion CreateSut() => new EmptyFileDeletion(_fileDeleter, _userInteraction);

        private static SweepSummary SummaryWith(params string[] emptyFiles)
        {
            SweepSummary summary = new SweepSummary { ChangedFilesCount = 1 };
            summary.EmptyFiles.AddRange(emptyFiles);
            return summary;
        }

        private void GivenAnswer(UserChoice choice)
        {
            _userInteraction.AskYesNoCancelAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<UserChoice>()).Returns(Task.FromResult(choice));
        }

        [Fact]
        public async Task NoEmptyFiles_DoesNotAsk()
        {
            await CreateSut().OfferAsync(SummaryWith());

            await _userInteraction.DidNotReceiveWithAnyArgs().AskYesNoCancelAsync(default!, default!, default);
        }

        [Fact]
        public async Task AsksOnce_ListingEveryFile_WithNoAsTheDefault()
        {
            GivenAnswer(UserChoice.No);

            await CreateSut().OfferAsync(SummaryWith(Empty, Other));

            await _userInteraction.Received(1).AskYesNoCancelAsync(
                Arg.Any<string>(),
                Arg.Is<string>(m => m.Contains(Empty) && m.Contains(Other)),
                UserChoice.No);
        }

        [Theory]
        [InlineData(UserChoice.No)]
        [InlineData(UserChoice.Cancel)]
        public async Task NoOrCancel_KeepsEveryFile(UserChoice answer)
        {
            GivenAnswer(answer);
            SweepSummary summary = SummaryWith(Empty);

            await CreateSut().OfferAsync(summary);

            await _fileDeleter.DidNotReceiveWithAnyArgs().DeleteAsync(default!);
            summary.DeletedFiles.Should().BeEmpty();
            summary.ChangedFilesCount.Should().Be(1, "the rest of the cleanup stays");
        }

        [Fact]
        public async Task Yes_DeletesThemAll_AndReportsTheOnesThatFail()
        {
            GivenAnswer(UserChoice.Yes);
            _fileDeleter.DeleteAsync(Arg.Any<IReadOnlyList<string>>())
                .Returns(Task.FromResult<IReadOnlyList<SweepFailure>>(new[] { new SweepFailure(Other, "locked") }));
            SweepSummary summary = SummaryWith(Empty, Other);

            await CreateSut().OfferAsync(summary);

            await _fileDeleter.Received(1).DeleteAsync(Arg.Is<IReadOnlyList<string>>(l => l.Count == 2));
            summary.DeletedFiles.Should().Equal(Empty);
            summary.Failures.Should().ContainSingle(f => f.FilePath == Other);
        }

        [Fact]
        public async Task Orchestrator_LeavesOutUnsavedFiles_AndWhatTheProjectCannotDelete()
        {
            IDocumentProvider documentProvider = Substitute.For<IDocumentProvider>();
            documentProvider.GetFilePathsAsync(Arg.Any<DocumentSelection>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { Empty, Other, @"C:\Repo\Dirty.cs" }));

            ICodeCleaner codeCleaner = Substitute.For<ICodeCleaner>();
            SweepSummary roslyn = SummaryWith(Empty, Other, @"C:\Repo\Dirty.cs");
            codeCleaner.CleanAsync(Arg.Any<DocumentSelection>(), Arg.Any<SweepOptions>(), Arg.Any<IProgress<SweepProgress>>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(roslyn));

            _fileDeleter.GetUnsavedFilesAsync().Returns(Task.FromResult<IReadOnlyCollection<string>>(new[] { @"c:\repo\dirty.cs" }));
            _fileDeleter.FilterDeletableAsync(Arg.Any<IReadOnlyList<string>>())
                .Returns(call => Task.FromResult<IReadOnlyList<string>>(call.Arg<IReadOnlyList<string>>().Where(p => p != Other).ToList()));

            CleanupOrchestrator orchestrator = CreateOrchestrator(documentProvider, codeCleaner);
            SweepSummary summary = await orchestrator.ExecuteAsync(DocumentSelection.Solution(), new SweepOptions { EnableUnusedCode = true });

            summary.EmptyFiles.Should().Equal(Empty);
            await _fileDeleter.Received(1).FilterDeletableAsync(Arg.Is<IReadOnlyList<string>>(l => l.Count == 2 && !l.Contains(@"C:\Repo\Dirty.cs")));
        }

        [Fact]
        public async Task CleanupOnSave_NeverLooksForEmptyFiles_NorAsks()
        {
            IDocumentProvider documentProvider = Substitute.For<IDocumentProvider>();
            documentProvider.GetFilePathsAsync(Arg.Any<DocumentSelection>(), Arg.Any<CancellationToken>())
                .Returns(call => Task.FromResult(call.Arg<DocumentSelection>().FilePaths));

            ICodeCleaner codeCleaner = Substitute.For<ICodeCleaner>();
            SweepOptions? received = null;
            codeCleaner.CleanAsync(Arg.Any<DocumentSelection>(), Arg.Do<SweepOptions>(o => received = o), Arg.Any<IProgress<SweepProgress>>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(new SweepSummary()));

            ISettingsStore settings = Substitute.For<ISettingsStore>();
            settings.GetOptionsAsync().Returns(Task.FromResult(new SweepOptions { CleanupOnSave = true, EnableUnusedCode = true }));

            CleanupOnSaveUseCase onSave = new CleanupOnSaveUseCase(CreateOrchestrator(documentProvider, codeCleaner), settings, new SweepActivity(), Substitute.For<ISweepLog>());
            await onSave.ExecuteAsync(Empty);

            received.Should().NotBeNull();
            received!.EnableDeleteEmptyFiles.Should().BeFalse();
            received.IsEmptyFileDeletionEnabled.Should().BeFalse();
            await _fileDeleter.DidNotReceive().GetUnsavedFilesAsync();
            await _fileDeleter.DidNotReceiveWithAnyArgs().DeleteAsync(default!);
            await _userInteraction.DidNotReceiveWithAnyArgs().AskYesNoCancelAsync(default!, default!, default);
        }

        private CleanupOrchestrator CreateOrchestrator(IDocumentProvider documentProvider, ICodeCleaner codeCleaner)
        {
            return new CleanupOrchestrator(
                documentProvider,
                new DocumentRouter(new GeneratedCodeDetector()),
                codeCleaner,
                Substitute.For<ISqlCleaner>(),
                Substitute.For<IEditorFormatter>(),
                Substitute.For<IWebFormsDesignerGenerator>(),
                _fileDeleter,
                Substitute.For<ISweepLog>(),
                new SweepActivity());
        }
    }
}
