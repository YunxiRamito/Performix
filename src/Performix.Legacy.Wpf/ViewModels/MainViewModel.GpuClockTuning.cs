using PreySense.Gpu;
using PreySense.Mode;

namespace PreySense.Frontend.ViewModels;

public partial class MainViewModel
{
    internal IGpuClockTuning? GpuClockTuningController { get; set; }
    private IGpuClockTuning ClockTuning => GpuClockTuningController ?? NvidiaGpuControl.Shared;

    public GpuClockTuningState? GpuClockTuningState { get; private set; }
    public bool IsGpuClockTuningAvailable => GpuClockTuningState is not null;

    /// <summary>Why GPU clock tuning is unavailable (probe status), or the last read status when it is.</summary>
    public string? GpuClockTuningStatus { get; private set; }

    private int _clockRefreshGeneration;

    // No native calls in binding getters and no extra polling timer.
    internal async Task RefreshGpuClockTuningAsync()
    {
        int generation = Interlocked.Increment(ref _clockRefreshGeneration);
        string? status = null;
        var refreshed = await Task.Run(() =>
        {
            try
            {
                if (ClockTuning.TryReadClockTuning(out var state, out string readStatus))
                {
                    status = readStatus;
                    return state;
                }
                status = readStatus;
                return null;
            }
            catch (Exception ex)
            {
                status = ex.Message;
                AppLogger.Error($"GPU overclocking discovery failed: {ex.Message}");
                return null;
            }
        });
        // An earlier page-load read may finish after Apply/Restore has read the new values.
        if (generation != Volatile.Read(ref _clockRefreshGeneration) || _disposed) return;
        GpuClockTuningState = refreshed;
        GpuClockTuningStatus = status;
        OnPropertyChanged(nameof(GpuClockTuningState));
        OnPropertyChanged(nameof(IsGpuClockTuningAvailable));
        OnPropertyChanged(nameof(GpuClockTuningStatus));
        OnPropertyChanged(nameof(GpuClockTuningUnavailableReason));
    }

    /// <summary>
    /// User-facing reason shown when the GPU overclocking block is hidden.
    /// </summary>
    public string GpuClockTuningUnavailableReason =>
        string.IsNullOrWhiteSpace(GpuClockTuningStatus)
            ? "GPU clock offsets are not supported by this GPU/driver."
            : $"GPU clock offsets are unavailable: {GpuClockTuningStatus}";

    // Preview and execution share one immutable scope. Only an explicit global reset may
    // clear more than one profile. An unknown active mode must never fall back to Balanced.
    internal sealed class GpuClockResetPlan
    {
        internal GpuClockResetPlan(byte activeMode, byte? requestedMode = null,
            bool allModes = false, bool? applyNow = null)
        {
            if (allModes && requestedMode.HasValue)
                throw new ArgumentException("Specify either mode or all_modes.");
            byte target = requestedMode ?? activeMode;
            if (!allModes && !ProfileManager.IsSupportedMode(target))
                throw new ArgumentException("The active power mode is unavailable. Specify a mode.");
            Modes = Array.AsReadOnly<byte>(allModes ? [6, 0, 1, 4, 5] : [target]);
            ApplyNow = applyNow ?? (allModes || target == activeMode);
            // An implicit live reset must not follow a queued power change into another profile.
            RequireActiveMode = ApplyNow && !allModes && target == activeMode;
        }

        internal IReadOnlyList<byte> Modes { get; }
        internal bool ApplyNow { get; }
        internal bool RequireActiveMode { get; }
    }

    internal readonly record struct GpuClockResetResult(bool Applied, bool Saved, string Status)
    {
        public bool Success => Saved;
    }

    // Legacy WPF has only a current-mode restore button.
    internal Task<GpuClockResetResult> ResetGpuClockOffsetsAsync() =>
        ResetGpuClockOffsetsAsync(new GpuClockResetPlan(ActivePowerMode));

    internal async Task<GpuClockResetResult> ResetGpuClockOffsetsAsync(GpuClockResetPlan plan)
    {
        if (!await TryEnterModeSwitchGateAsync())
            return new(false, false, "Performix is shutting down.");
        bool applied = false;
        bool attempted = false;
        try
        {
            if (plan.RequireActiveMode && ActivePowerMode != plan.Modes[0])
                return new(false, false, "The active power mode changed. Try again.");
            if (plan.ApplyNow)
            {
                attempted = true;
                var result = await Task.Run(() =>
                {
                    try
                    {
                        if (!ClockTuning.TryReadClockTuning(out var state, out string readStatus) || state is null)
                            return new DriverTuningResult(false, readStatus);
                        bool ok = ClockTuning.TryApplyClockOffsets(new GpuClockOffsets(0, 0), out string status);
                        return new DriverTuningResult(ok, status);
                    }
                    catch (Exception ex) { return new DriverTuningResult(false, ex.Message); }
                });
                if (!result.Success) return new(false, false, result.Status);
                applied = true;
            }
            try
            {
                TuningStore.Update(cfg =>
                {
                    foreach (byte mode in plan.Modes)
                    {
                        var profile = mode switch
                        {
                            6 => cfg.Tuning.Eco, 0 => cfg.Tuning.Quiet, 1 => cfg.Tuning.Balanced,
                            4 => cfg.Tuning.Performance, 5 => cfg.Tuning.Turbo,
                            _ => throw new ArgumentOutOfRangeException(nameof(mode))
                        };
                        profile.ApplyGpuClockOffsets = false;
                        profile.GpuCoreClockOffsetMhz = null;
                        profile.GpuMemoryClockOffsetMhz = null;
                    }
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Could not clear saved GPU clock offsets: {ex.Message}");
                return new(applied, false, applied
                    ? "GPU reset, but the saved offsets could not be cleared."
                    : $"Could not clear saved GPU clock offsets: {ex.Message}");
            }
            return new(applied, true, applied ? "GPU clocks restored to 0/0 MHz." : "Saved GPU offsets cleared.");
        }
        finally
        {
            ExitModeSwitchGate();
            if (attempted && !_disposed) await RefreshGpuClockTuningAsync();
        }
    }

    private DriverTuningResult ExecuteRequestedTuning(DriverTuningRequest request,
        bool applyClocks, GpuClockOffsets? offsets)
    {
        // Validate and apply clocks first so a clock failure cannot leave watts/CPU already written.
        if (applyClocks)
        {
            if (offsets is null) return new(false, "Set GPU core and memory offsets before applying.");
            if (!ClockTuning.TryReadClockTuning(out var state, out string status) || state is null)
                return new(false, status);
            if (!state.Allows(offsets.Value)) return new(false, "GPU clock offsets are outside the supported range.");
            if (!ClockTuning.TryApplyClockOffsets(offsets.Value, out string clockStatus))
                return new(false, clockStatus);
        }
        bool hasDriverWrites = request.ApplyCpuLimits || request.ApplyGpuLimits || request.ProchotOffsetCelsius.HasValue;
        if (!hasDriverWrites)
            return applyClocks
                ? new(true, "GPU clock offsets applied.")
                : new(true, "Applied and read back successfully.");
        var result = ExecuteDriverTuning(request);
        if (!result.Success && applyClocks)
            return new(false, $"GPU clock offsets were applied, but driver tuning failed. {result.Status}");
        return result;
    }
}
