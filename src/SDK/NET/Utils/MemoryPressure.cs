using System;

namespace CodeProject.AI.SDK.Utils
{
    /// <summary>How close the container is to its memory limit.</summary>
    public enum MemoryPressureLevel
    {
        /// <summary>No limit or no reading, so pressure can't be judged.</summary>
        Unknown,
        /// <summary>Below the elevated threshold.</summary>
        Normal,
        /// <summary>Worth recording detailed diagnostics.</summary>
        Elevated,
        /// <summary>New work should be turned away if this lasts.</summary>
        High,
        /// <summary>The worker should be restarted if this lasts.</summary>
        Critical,
        /// <summary>The kernel's out-of-memory killer is close: act now.</summary>
        Emergency,
    }

    /// <summary>Percent-of-limit thresholds for each pressure level, and how long a level must last.</summary>
    public sealed record MemoryPressureThresholds(int ElevatedPercent = 70, int HighPercent = 80,
                                                  int CriticalPercent = 85, int EmergencyPercent = 92,
                                                  int SustainSeconds = 30)
    {
        /// <summary>Environment variable names, in the order of the record's parameters.</summary>
        public const string ElevatedVariable  = "CPAI_MEMORY_ELEVATED_PERCENT";
        /// <summary>See <see cref="ElevatedVariable"/>.</summary>
        public const string HighVariable      = "CPAI_MEMORY_SHED_PERCENT";
        /// <summary>See <see cref="ElevatedVariable"/>.</summary>
        public const string CriticalVariable  = "CPAI_MEMORY_RECOVER_PERCENT";
        /// <summary>See <see cref="ElevatedVariable"/>.</summary>
        public const string EmergencyVariable = "CPAI_MEMORY_EMERGENCY_PERCENT";
        /// <summary>See <see cref="ElevatedVariable"/>.</summary>
        public const string SustainVariable   = "CPAI_MEMORY_SUSTAIN_SECONDS";

        /// <summary>Set to "off" to log memory pressure without turning work away or restarting.</summary>
        public const string ProtectionVariable = "CPAI_MEMORY_PROTECTION";

        /// <summary>False only when <see cref="ProtectionVariable"/> is "off", "false" or "0".</summary>
        public static bool IsProtectionEnabled(Func<string, string?> getVariable)
        {
            string? value = getVariable(ProtectionVariable)?.Trim();
            return !(string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                     || value == "0");
        }

        /// <summary>
        /// Reads thresholds from the environment. Each value must be 1 to 99 and the four must
        /// rise in order; if they don't, all four defaults are used, so a typo can't switch a
        /// protection off.
        /// </summary>
        public static MemoryPressureThresholds FromEnvironment(Func<string, string?> getVariable)
        {
            var defaults = new MemoryPressureThresholds();
            int elevated  = WorkerGuard.ReadSetting(getVariable(ElevatedVariable),  defaults.ElevatedPercent,  1, 99);
            int high      = WorkerGuard.ReadSetting(getVariable(HighVariable),      defaults.HighPercent,      1, 99);
            int critical  = WorkerGuard.ReadSetting(getVariable(CriticalVariable),  defaults.CriticalPercent,  1, 99);
            int emergency = WorkerGuard.ReadSetting(getVariable(EmergencyVariable), defaults.EmergencyPercent, 1, 99);
            int sustain   = WorkerGuard.ReadSetting(getVariable(SustainVariable),   defaults.SustainSeconds,   5, 3600);

            if (!(elevated < high && high < critical && critical < emergency))
                return defaults with { SustainSeconds = sustain };

            return new MemoryPressureThresholds(elevated, high, critical, emergency, sustain);
        }

        /// <summary>The level for one reading.</summary>
        public MemoryPressureLevel LevelFor(double? percent) => percent switch
        {
            null                              => MemoryPressureLevel.Unknown,
            var p when p >= EmergencyPercent  => MemoryPressureLevel.Emergency,
            var p when p >= CriticalPercent   => MemoryPressureLevel.Critical,
            var p when p >= HighPercent       => MemoryPressureLevel.High,
            var p when p >= ElevatedPercent   => MemoryPressureLevel.Elevated,
            _                                 => MemoryPressureLevel.Normal,
        };
    }

    /// <summary>What to do after a reading.</summary>
    /// <param name="Level">The level of this reading alone.</param>
    /// <param name="ShedLoad">Turn away new requests: High (or worse) has lasted the sustain time.</param>
    /// <param name="Recover">Restart the worker: Critical has lasted, or Emergency was seen twice in a row.</param>
    /// <param name="Emergency">Recover is because of Emergency, so it shouldn't wait for anything else.</param>
    public readonly record struct MemoryPressureDecision(MemoryPressureLevel Level, bool ShedLoad,
                                                         bool Recover, bool Emergency);

    /// <summary>
    /// Turns a stream of memory readings into actions, so one brief spike doesn't turn work
    /// away or restart the worker. Not thread-safe: feed it from one timer.
    /// </summary>
    public sealed class MemoryPressureTracker
    {
        // Two consecutive emergency readings (about 10 seconds at the usual 5 second interval)
        // rule out a single reading taken mid-allocation.
        private const int EmergencyReadings = 2;

        private readonly MemoryPressureThresholds _thresholds;
        private TimeSpan? _highSince;
        private TimeSpan? _criticalSince;
        private int _emergencyCount;

        /// <summary>Creates a tracker.</summary>
        public MemoryPressureTracker(MemoryPressureThresholds thresholds) => _thresholds = thresholds;

        /// <summary>The thresholds in use.</summary>
        public MemoryPressureThresholds Thresholds => _thresholds;

        /// <summary>The most recent decision.</summary>
        public MemoryPressureDecision Last { get; private set; }

        /// <summary>
        /// Records a reading taken at <paramref name="now"/> (any monotonic clock) and returns
        /// what to do.
        /// </summary>
        public MemoryPressureDecision Update(double? percent, TimeSpan now)
        {
            MemoryPressureLevel level = _thresholds.LevelFor(percent);
            TimeSpan sustain = TimeSpan.FromSeconds(_thresholds.SustainSeconds);

            _highSince     = level >= MemoryPressureLevel.High     ? _highSince ?? now     : null;
            _criticalSince = level >= MemoryPressureLevel.Critical ? _criticalSince ?? now : null;
            _emergencyCount = level == MemoryPressureLevel.Emergency ? _emergencyCount + 1 : 0;

            bool emergency = _emergencyCount >= EmergencyReadings;
            bool shed      = emergency || (_highSince is TimeSpan h && now - h >= sustain);
            bool recover   = emergency || (_criticalSince is TimeSpan c && now - c >= sustain);

            Last = new MemoryPressureDecision(level, shed, recover, emergency);
            return Last;
        }

        /// <summary>Forgets the history, for example after the worker restarted.</summary>
        public void Reset()
        {
            _highSince = _criticalSince = null;
            _emergencyCount = 0;
            Last = default;
        }
    }
}
