using System.Threading;

namespace CodeProject.AI.SDK.Utils
{
    /// <summary>
    /// Lets one restart routine run at a time without losing a request that arrives while it
    /// is finishing. A caller asks with <see cref="TryBegin"/>; if a routine is already running,
    /// the request is remembered and <see cref="End"/> reports it, so the routine runs again.
    /// </summary>
    /// <remarks>
    /// <see cref="TryBegin"/> records the request before it tries to claim the gate, and
    /// <see cref="End"/> releases the gate before it checks for requests. With both steps
    /// interlocked, a request is always seen by one side or the other.
    /// </remarks>
    public sealed class RestartGate
    {
        private int _running;
        private int _requested;

        /// <summary>True while a routine holds the gate.</summary>
        public bool IsRunning => Volatile.Read(ref _running) == 1;

        /// <summary>
        /// Asks for a run. Returns true if the caller now holds the gate and should run the
        /// routine; false if one is already running, in which case it will be told to run again.
        /// </summary>
        public bool TryBegin()
        {
            Interlocked.Exchange(ref _requested, 1);
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
                return false;

            Interlocked.Exchange(ref _requested, 0);
            return true;
        }

        /// <summary>
        /// Releases the gate. Returns true if another run was asked for meanwhile; the caller
        /// should then call <see cref="TryBegin"/> again.
        /// </summary>
        public bool End()
        {
            Interlocked.Exchange(ref _running, 0);
            return Interlocked.CompareExchange(ref _requested, 0, 0) == 1;
        }
    }
}
