using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Application.Services;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;
using YelcoBot.CodeSweep.Domain.Selection;

namespace YelcoBot.CodeSweep.Application.UseCases
{
    public class CleanupOpenDocumentsUseCase
    {
        private readonly CleanupOrchestrator _orchestrator;
        private readonly ISettingsStore _settingsStore;
        private readonly IUserInteraction _userInteraction;
        private readonly EmptyFileDeletion _emptyFileDeletion;

        public CleanupOpenDocumentsUseCase(
            CleanupOrchestrator orchestrator,
            ISettingsStore settingsStore,
            IUserInteraction userInteraction,
            EmptyFileDeletion emptyFileDeletion)
        {
            _orchestrator = orchestrator;
            _settingsStore = settingsStore;
            _userInteraction = userInteraction;
            _emptyFileDeletion = emptyFileDeletion;
        }

        public async Task ExecuteAsync(CancellationToken cancellationToken = default)
        {
            SweepOptions options = await _settingsStore.GetOptionsAsync();
            DocumentSelection selection = DocumentSelection.OpenDocuments();

            SweepSummary summary = new SweepSummary();
            await _userInteraction.RunWithProgressAsync(Strings.ProgressOpenDocuments, async (progress, ct) =>
            {
                summary = await _orchestrator.ExecuteAsync(selection, options, progress, ct);
            });

            await _emptyFileDeletion.OfferAsync(summary);
            await _userInteraction.ShowSummaryAsync(summary);
        }
    }
}
