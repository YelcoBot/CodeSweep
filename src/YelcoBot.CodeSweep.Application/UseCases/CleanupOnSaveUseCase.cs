using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Application.Services;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Selection;

namespace YelcoBot.CodeSweep.Application.UseCases
{
    /// <summary>
    /// Cleans a file when it is saved. Saves made by a running cleanup are ignored. Each run is written to
    /// Output → CodeSweep: if a file is formatted on save and it does not show up there, it was not CodeSweep.
    /// It never deletes files nor asks anything: the empty-file search is turned off for it.
    /// </summary>
    public class CleanupOnSaveUseCase
    {
        private readonly CleanupOrchestrator _orchestrator;
        private readonly ISettingsStore _settingsStore;
        private readonly SweepActivity _activity;
        private readonly ISweepLog _log;

        public CleanupOnSaveUseCase(
            CleanupOrchestrator orchestrator,
            ISettingsStore settingsStore,
            SweepActivity activity,
            ISweepLog log)
        {
            _orchestrator = orchestrator;
            _settingsStore = settingsStore;
            _activity = activity;
            _log = log;
        }

        public async Task ExecuteAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (_activity.IsRunning || string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            SweepOptions options = await _settingsStore.GetOptionsAsync();
            if (!options.CleanupOnSave)
            {
                return;
            }

            await _log.WriteLineAsync(Strings.Format(Strings.LogCleanupOnSave, filePath));

            DocumentSelection selection = DocumentSelection.File(filePath);
            await _orchestrator.ExecuteAsync(selection, options.WithoutFileDeletion(), null, cancellationToken);
        }
    }
}
