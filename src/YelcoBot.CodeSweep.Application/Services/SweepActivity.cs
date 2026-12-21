namespace YelcoBot.CodeSweep.Application.Services
{
    /// <summary>
    /// Tells whether a cleanup is running. Prevents the saves made by the cleanup itself
    /// (closed files, invisible strategy) from triggering a nested "cleanup on save".
    /// </summary>
    public sealed class SweepActivity
    {
        private int _running;

        public bool IsRunning => Volatile.Read(ref _running) > 0;

        public IDisposable Begin()
        {
            Interlocked.Increment(ref _running);
            return new Scope(this);
        }

        private sealed class Scope : IDisposable
        {
            private SweepActivity? _owner;

            public Scope(SweepActivity owner) => _owner = owner;

            public void Dispose()
            {
                SweepActivity? owner = Interlocked.Exchange(ref _owner, null);
                if (owner != null)
                {
                    Interlocked.Decrement(ref owner._running);
                }
            }
        }
    }
}
