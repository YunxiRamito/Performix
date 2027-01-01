using Microsoft.UI.Dispatching;
using Predex.WinUI.Shell;
using PreySense;
using PreySense.Core.Configuration;
using PreySense.Core.Mcp;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Gpu;
using PreySense.Mode;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Predex.WinUI.Services.Mcp;

/// <summary>
/// Application-level MCP control bridge hosted inside the elevated <c>Performix.exe</c> process.
/// Wraps <see cref="PerformixPipeBridgeServer"/> and dispatches all 10 allowlisted MCP tools
/// onto <see cref="ShellWindow"/> / <see cref="MainViewModel"/>, <see cref="TelemetryCoordinator"/>,
/// and <see cref="ConfigurationService"/> with full safety clamping and audit logging.
/// </summary>
internal sealed class PerformixControlPipeServer : IDisposable
{
    private static readonly byte[] AllModes = [0x06, 0x00, 0x01, 0x04, 0x05];

    private readonly Func<ShellWindow?> _shellProvider;
    private readonly PerformixPipeBridgeServer _server;

    public PerformixControlPipeServer(
        Func<ShellWindow?> shellProvider,
        string pipeName = PerformixMcpProtocol.PipeName)
    {
        ArgumentNullException.ThrowIfNull(shellProvider);
        _shellProvider = shellProvider;
        _server = new PerformixPipeBridgeServer(
            HandleRequestAsync,
            pipeName,
            msg =>
            {
                ShellLog.Write("mcp", msg);
                AppLogger.Log($"[MCP] {msg}");
            });
    }

    public bool IsRunning => _server.IsRunning;

    public void Start() => _server.Start();

    public void Stop() => _server.Stop();

    public void Dispose() => _server.Dispose();

    private async Task<McpBridgeResponse> HandleRequestAsync(McpBridgeRequest request, CancellationToken ct)
    {
        ShellWindow? shell = _shellProvider();
        if (shell is null || shell.IsExiting)
        {
            return Fail(request.Id, "Performix shell is not ready or is shutting down.", "PERFORMIX_NOT_READY");
        }

        JsonElement? args = request.Params;
        return request.Method switch
        {
            PerformixMcpProtocol.Methods.GetTelemetry => await HandleGetTelemetryAsync(request.Id, shell, ct).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.GetProfiles => await HandleGetProfilesAsync(request.Id, shell, args).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.SetPowerMode => await HandleSetPowerModeAsync(request.Id, shell, args, ct).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.SetCpuSchedule => await HandleSetCpuScheduleAsync(request.Id, shell, args).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.ResetCpuSchedule => await HandleResetCpuScheduleAsync(request.Id, shell, args).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.SetFanCurve => await HandleSetFanCurveAsync(request.Id, shell, args).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.SetForegroundBindings => await HandleSetForegroundBindingsAsync(request.Id, shell, args).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.SetGpuClockOffset => await HandleSetGpuClockOffsetAsync(request.Id, shell, args).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.SetDisplay => await HandleSetDisplayAsync(request.Id, shell, args).ConfigureAwait(false),
            PerformixMcpProtocol.Methods.SetLighting => await HandleSetLightingAsync(request.Id, shell, args).ConfigureAwait(false),
            _ => Fail(request.Id, $"Unknown method '{request.Method}'.", "METHOD_NOT_ALLOWED")
        };
    }

    private async Task<McpBridgeResponse> HandleGetTelemetryAsync(string id, ShellWindow shell, CancellationToken ct)
    {
        TelemetrySnapshot snap = await Task.Run(
            () => TelemetryCoordinator.SampleOnDemand(TelemetryMetrics.Hardware), ct).ConfigureAwait(false);
        if (!snap.IsValid)
            snap = TelemetryCoordinator.CurrentSnapshot;

#if PREYSENSE_NO_DRIVER
        // A cold PDH rate counter needs a second sample. Wait outside the hardware
        // gate and retry only the Windows counter, never the fan or GPU sensors.
        if (snap.IsValid && !snap.IsFanOnly && snap.CpuClockMhz.HasValue && !snap.CpuActiveFrequencyMhz.HasValue)
        {
            await Task.Delay(100, ct).ConfigureAwait(false);
            if (CpuClockMonitor.ReadClockSnapshot().ActiveMhz is int activeMhz)
                snap = snap with { CpuClockMhz = activeMhz, CpuActiveFrequencyMhz = activeMhz };
        }
#endif

        // Hardware samples (including cached fan-only samples) don't populate power status.
        var powerSource = McpPowerSource.Read();
        object payload = await RunOnUiAsync(shell.DispatcherQueue, () =>
        {
            MainViewModel vm = shell.ViewModel;
            GpuClockTuningState? gpuState = vm.GpuClockTuningState;
            return (object)new
            {
                telemetry_valid = snap.IsValid,
                power_mode = new
                {
                    code = vm.ActivePowerMode,
                    name = McpSafetyGuard.PowerModeToName(vm.ActivePowerMode)
                },
                power_source = powerSource,
                cpu = new
                {
                    temp_c = snap.CpuTemp,
                    usage_percent = snap.CpuUsage,
                    clock_mhz = snap.CpuClockMhz,
                    active_clock_mhz = snap.CpuActiveFrequencyMhz,
                    effective_clock_mhz = snap.CpuEffectiveFrequencyMhz,
                    pkg_power_watts = snap.CpuPkgPowerWatts,
                    fan_rpm = snap.CpuRpm,
                    fan_max_rpm = snap.CpuFanMaxRpm > 0 ? (int?)snap.CpuFanMaxRpm : null,
                    applied_fan_duty_percent = vm.AppliedCpuFanPercent
                },
                gpu = new
                {
                    temp_c = snap.GpuTemp,
                    hotspot_temp_c = snap.GpuHotspotTemp,
                    usage_percent = snap.GpuUsage,
                    clock_mhz = snap.GpuClockMhz,
                    power_watts = snap.GpuPowerWatts,
                    power_limit_watts = snap.GpuPowerLimitWatts,
                    vram_used_mb = snap.VramUsedMb,
                    vram_total_mb = snap.VramTotalMb,
                    fan_rpm = snap.GpuRpm,
                    fan_max_rpm = snap.GpuFanMaxRpm > 0 ? (int?)snap.GpuFanMaxRpm : null,
                    applied_fan_duty_percent = vm.AppliedGpuFanPercent,
                    in_use = snap.GpuInUse,
                    display_adapter = snap.DisplayGpuName ?? vm.ActiveGpuDisplayMode,
                    clock_tuning_available = gpuState is not null,
                    core_offset_mhz = gpuState?.Current.CoreMhz,
                    memory_offset_mhz = gpuState?.Current.MemoryMhz
                },
                ram = new
                {
                    usage_percent = snap.RamUsage,
                    used_mb = snap.RamUsedMb,
                    speed_mhz = snap.RamSpeedMhz
                },
                display = new
                {
                    refresh_rate_hz = vm.CurrentRefreshRate,
                    auto_refresh_rate = vm.IsAutoRefreshRateEnabled,
                    available_refresh_rates_hz = ParseAvailableRefreshRates(vm)
                },
                lighting = CaptureLightingSummary(vm)
            };
        }).ConfigureAwait(false);

        return Success(id, payload);
    }

    private async Task<McpBridgeResponse> HandleGetProfilesAsync(string id, ShellWindow shell, JsonElement? args)
    {
        byte[] targetModes = AllModes;
        if (TryGetOptionalString(args, "mode", out string? modeStr) && !string.IsNullOrWhiteSpace(modeStr))
        {
            if (!McpSafetyGuard.TryParsePowerMode(modeStr, out byte singleMode, out _))
                return Fail(id, $"Unsupported power mode '{modeStr}'. Expected eco, quiet, balanced, performance, or turbo.", "INVALID_PARAMS");
            targetModes = [singleMode];
        }

        object payload = await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            if (vm.GpuClockTuningState is null)
            {
                try { await vm.RefreshGpuClockTuningAsync(); }
                catch { }
            }

            PreySenseConfig snapshot = ConfigurationService.Instance.GetSnapshot();
            var modeProfiles = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (byte m in targetModes)
            {
                string modeName = McpSafetyGuard.PowerModeToName(m);
                string key = modeName.ToLowerInvariant();
                var cpuSched = vm.CpuScheduleForEdit(m);
                FanCurveProfile fan = vm.LoadFanProfile(m);
                ModeTuningConfig tuning = GetModeTuning(snapshot.Tuning, m);

                modeProfiles[key] = new
                {
                    code = m,
                    name = modeName,
                    cpu_schedule = cpuSched is null
                        ? new { available = false, reason = MainViewModel.CpuScheduleReadError }
                        : FormatCpuSchedule(cpuSched),
                    fan = FormatFanProfile(fan),
                    gpu_clock_offset = new
                    {
                        enabled = tuning.ApplyGpuClockOffsets,
                        core_mhz = tuning.GpuCoreClockOffsetMhz,
                        memory_mhz = tuning.GpuMemoryClockOffsetMhz
                    }
                };
            }

            var foregroundBindings = vm.GetForegroundFanBindings()
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new
                {
                    process = kv.Key,
                    mode = McpSafetyGuard.PowerModeToName(kv.Value).ToLowerInvariant(),
                    mode_code = kv.Value
                })
                .ToArray();

            GpuClockTuningState? gpuState = vm.GpuClockTuningState;
            return (object)new
            {
                active_power_mode = new
                {
                    code = vm.ActivePowerMode,
                    name = McpSafetyGuard.PowerModeToName(vm.ActivePowerMode)
                },
                modes = modeProfiles,
                foreground_bindings = foregroundBindings,
                gpu_clock_limits = gpuState is null
                    ? (object)new { available = false, reason = vm.GpuClockTuningUnavailableReason }
                    : new
                    {
                        available = true,
                        core_min_mhz = Math.Max(0, gpuState.Core.MinimumMhz),
                        core_max_mhz = Math.Min(GpuClockTuningState.MaximumCoreOffsetMhz, gpuState.Core.MaximumMhz),
                        memory_min_mhz = Math.Max(0, gpuState.Memory.MinimumMhz),
                        memory_max_mhz = Math.Min(McpSafetyGuard.MaxGpuMemoryOffsetMhz, gpuState.Memory.MaximumMhz),
                        current_core_mhz = gpuState.Current.CoreMhz,
                        current_memory_mhz = gpuState.Current.MemoryMhz
                    },
                display = new
                {
                    refresh_rate_hz = vm.CurrentRefreshRate,
                    auto_refresh_rate = vm.IsAutoRefreshRateEnabled,
                    available_refresh_rates_hz = ParseAvailableRefreshRates(vm)
                },
                lighting = CaptureLightingSummary(vm)
            };
        }).ConfigureAwait(false);

        return Success(id, payload);
    }

    private async Task<McpBridgeResponse> HandleSetPowerModeAsync(string id, ShellWindow shell, JsonElement? args, CancellationToken ct)
    {
        if (!TryGetOptionalString(args, "mode", out string? modeStr) ||
            !McpSafetyGuard.TryParsePowerMode(modeStr, out byte targetMode, out string canonicalName))
        {
            return Fail(id, "Parameter 'mode' is required and must be one of: eco, quiet, balanced, performance, turbo.", "INVALID_PARAMS");
        }

        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        object payload = await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            byte beforeCode = vm.ActivePowerMode;
            string beforeName = McpSafetyGuard.PowerModeToName(beforeCode);

            if (dryRun)
            {
                return (object)new
                {
                    dry_run = true,
                    before = new { code = beforeCode, name = beforeName },
                    after = new { code = targetMode, name = canonicalName }
                };
            }

            Audit($"set_power_mode {beforeName}(0x{beforeCode:X2}) -> {canonicalName}(0x{targetMode:X2})");
            var (applied, afterCode, status) = await vm.ApplyExplicitModeSwitchAsync(targetMode, ct);
            string afterName = McpSafetyGuard.PowerModeToName(afterCode);

            return (object)new
            {
                dry_run = false,
                applied,
                before = new { code = beforeCode, name = beforeName },
                after = new { code = afterCode, name = afterName },
                status
            };
        }).ConfigureAwait(false);

        return Success(id, payload);
    }

    private async Task<McpBridgeResponse> HandleSetCpuScheduleAsync(string id, ShellWindow shell, JsonElement? args)
    {
        if (!TryGetOptionalString(args, "mode", out string? modeStr) ||
            !McpSafetyGuard.TryParsePowerMode(modeStr, out byte targetMode, out string canonicalName))
        {
            return Fail(id, "Parameter 'mode' is required and must be one of: eco, quiet, balanced, performance, turbo.", "INVALID_PARAMS");
        }

        bool hasAc = TryGetOptionalObject(args, "ac", out JsonElement acObj);
        bool hasDc = TryGetOptionalObject(args, "dc", out JsonElement dcObj);
        if (!hasAc && !hasDc)
        {
            return Fail(id, "At least one of 'ac' or 'dc' must be provided.", "INVALID_PARAMS");
        }

        bool? applyNowParam = GetOptionalBool(args, "apply_now");
        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        return await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            bool shouldApply = applyNowParam ?? (targetMode == vm.ActivePowerMode);
            if (shouldApply && targetMode != vm.ActivePowerMode)
                return Fail(id, "Switch to the target mode before applying CPU settings.", "INVALID_PARAMS");
            var before = vm.CpuScheduleForEdit(targetMode, applyNow: shouldApply);
            if (before is null)
                return Fail(id, MainViewModel.CpuScheduleReadError, "CPU_SETTINGS_UNAVAILABLE");
            var adjustments = new List<string>();

            CpuScheduling.CpuScheduleValues Edit(CpuScheduling.CpuScheduleValues current, JsonElement patch, string side)
            {
                var (values, changes) = McpSafetyGuard.SanitizeCpuSchedule(MergeCpuScheduleValues(current, patch), side);
                adjustments.AddRange(changes);
                return values;
            }
            var next = new CpuScheduling.CpuScheduleConfig
            {
                Ac = hasAc ? Edit(before.Ac, acObj, "ac") : before.Ac,
                Dc = hasDc ? Edit(before.Dc, dcObj, "dc") : before.Dc
            };
            if (MainViewModel.ValidateScheduleTarget(targetMode, vm.ActivePowerMode, shouldApply, hasAc, next)
                is { } issue)
                return Fail(id, issue, "INVALID_PARAMS");
            if ((hasAc && vm.PlanMinimum(targetMode, true) is int minAc && next.Ac.MaxProcessorState < minAc) ||
                (hasDc && vm.PlanMinimum(targetMode, false) is int minDc && next.Dc.MaxProcessorState < minDc))
                return Fail(id, "The maximum processor state cannot be lower than the power plan minimum.", "INVALID_PARAMS");
            if (dryRun)
            {
                return Success(id, new
                {
                    dry_run = true,
                    mode = canonicalName.ToLowerInvariant(),
                    would_apply_now = shouldApply,
                    before = FormatCpuSchedule(before),
                    after = FormatCpuSchedule(next),
                    safety_adjustments = adjustments
                });
            }

            Audit($"set_cpu_schedule mode={canonicalName} apply_now={shouldApply} adjustments={adjustments.Count}");
            var result = await vm.SaveCpuScheduleEditAsync(targetMode, next, shouldApply, hasAc, hasDc);
            if (!result.Success) return Fail(id, result.Status, "CPU_SETTINGS_FAILED");
            return Success(id, new
            {
                dry_run = false,
                mode = canonicalName.ToLowerInvariant(),
                saved = true,
                applied = shouldApply,
                apply_status = result.Status,
                before = FormatCpuSchedule(before),
                after = FormatCpuSchedule(next),
                safety_adjustments = adjustments
            });
        }).ConfigureAwait(false);
    }

    private async Task<McpBridgeResponse> HandleResetCpuScheduleAsync(string id, ShellWindow shell, JsonElement? args)
    {
        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        object payload = await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            string[] savedModes = ConfigurationService.Instance.GetSnapshot().Tuning.CpuSchedules.Keys
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToArray();

            if (dryRun)
            {
                return (object)new
                {
                    dry_run = true,
                    saved_modes_to_clear = savedModes
                };
            }

            Audit($"reset_cpu_schedule clearing={string.Join(",", savedModes)}");
            var result = await vm.ResetCpuScheduleToWindowsDefaultsAsync();
            return (object)new
            {
                dry_run = false,
                reset = result.Success,
                status = result.Status,
                cleared_modes = result.Success ? savedModes : Array.Empty<string>()
            };
        }).ConfigureAwait(false);

        return Success(id, payload);
    }

    private async Task<McpBridgeResponse> HandleSetFanCurveAsync(string id, ShellWindow shell, JsonElement? args)
    {
        if (!TryGetOptionalString(args, "mode", out string? modeStr) ||
            !McpSafetyGuard.TryParsePowerMode(modeStr, out byte targetMode, out string canonicalName))
        {
            return Fail(id, "Parameter 'mode' is required and must be one of: eco, quiet, balanced, performance, turbo.", "INVALID_PARAMS");
        }

        FanControlMode? requestedControlMode = null;
        if (TryGetOptionalString(args, "control_mode", out string? cmStr) && !string.IsNullOrWhiteSpace(cmStr))
        {
            if (!McpSafetyGuard.TryParseFanControlMode(cmStr, out FanControlMode parsedCm))
                return Fail(id, $"Unsupported control_mode '{cmStr}'. Expected auto, max, custom, or curve.", "INVALID_PARAMS");
            requestedControlMode = parsedCm;
        }

        int[]? cpuTempsArg = GetOptionalIntArray(args, "cpu_temps");
        int[]? cpuDutiesArg = GetOptionalIntArray(args, "cpu_duties");
        int[]? gpuTempsArg = GetOptionalIntArray(args, "gpu_temps");
        int[]? gpuDutiesArg = GetOptionalIntArray(args, "gpu_duties");

        int? rampUp = GetOptionalInt(args, "ramp_up_percent_per_second");
        int? rampDown = GetOptionalInt(args, "ramp_down_percent_per_second");
        int? hysteresis = GetOptionalInt(args, "hysteresis_celsius");
        bool? predictiveEnabled = GetOptionalBool(args, "predictive_enabled");
        int? predictiveLoad = GetOptionalInt(args, "predictive_load_percent");
        int? predictiveLead = GetOptionalInt(args, "predictive_lead_celsius");
        bool? closedLoopEnabled = GetOptionalBool(args, "closed_loop_enabled");
        int? closedLoopTrim = GetOptionalInt(args, "closed_loop_trim_percent");
        bool? applyNowParam = GetOptionalBool(args, "apply_now");
        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        object payload = await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            FanCurveProfile before = vm.LoadFanProfile(targetMode);
            FanCurveProfile next = before.Copy();
            var adjustments = new List<string>();

            if (requestedControlMode.HasValue)
                next.ControlMode = requestedControlMode.Value;

            if (cpuTempsArg is not null || cpuDutiesArg is not null)
            {
                int[] rawCpuTemps = cpuTempsArg ?? (int[])next.Curve.CpuCurve.Temps.Clone();
                int[] rawCpuDuties = cpuDutiesArg ?? (int[])next.Curve.CpuCurve.Duties.Clone();
                var (temps, duties, adj) = McpSafetyGuard.SanitizeFanCurve(rawCpuTemps, rawCpuDuties, "cpu");
                next.Curve.CpuCurve.Temps = temps;
                next.Curve.CpuCurve.Duties = duties;
                adjustments.AddRange(adj);
            }

            if (gpuTempsArg is not null || gpuDutiesArg is not null)
            {
                int[] rawGpuTemps = gpuTempsArg ?? (int[])next.Curve.GpuCurve.GpuTemps.Clone();
                int[] rawGpuDuties = gpuDutiesArg ?? (int[])next.Curve.GpuCurve.GpuDuties.Clone();
                var (temps, duties, adj) = McpSafetyGuard.SanitizeFanCurve(rawGpuTemps, rawGpuDuties, "gpu");
                next.Curve.GpuCurve.GpuTemps = temps;
                next.Curve.GpuCurve.GpuDuties = duties;
                adjustments.AddRange(adj);
            }

            if (rampUp.HasValue)
            {
                int clamped = Math.Clamp(rampUp.Value, 1, 50);
                if (clamped != rampUp.Value)
                    adjustments.Add($"ramp_up_percent_per_second clamped from {rampUp.Value} to {clamped}");
                next.Curve.RampUpPercentPerSecond = clamped;
            }

            if (rampDown.HasValue)
            {
                int clamped = Math.Clamp(rampDown.Value, 1, 50);
                if (clamped != rampDown.Value)
                    adjustments.Add($"ramp_down_percent_per_second clamped from {rampDown.Value} to {clamped}");
                next.Curve.RampDownPercentPerSecond = clamped;
            }

            if (hysteresis.HasValue)
            {
                int clamped = Math.Clamp(hysteresis.Value, 0, 5);
                if (clamped != hysteresis.Value)
                    adjustments.Add($"hysteresis_celsius clamped from {hysteresis.Value} to {clamped}");
                next.Curve.HysteresisCelsius = clamped;
            }

            var sched = next.Scheduler;
            if (predictiveEnabled.HasValue) sched = sched with { PredictiveEnabled = predictiveEnabled.Value };
            if (predictiveLoad.HasValue)
            {
                int clamped = Math.Clamp(predictiveLoad.Value, 0, 100);
                if (clamped != predictiveLoad.Value)
                    adjustments.Add($"predictive_load_percent clamped from {predictiveLoad.Value} to {clamped}");
                sched = sched with { PredictiveLoadPercent = clamped };
            }
            if (predictiveLead.HasValue)
            {
                int clamped = Math.Clamp(predictiveLead.Value, 0, 15);
                if (clamped != predictiveLead.Value)
                    adjustments.Add($"predictive_lead_celsius clamped from {predictiveLead.Value} to {clamped}");
                sched = sched with { PredictiveLeadCelsius = clamped };
            }
            if (closedLoopEnabled.HasValue) sched = sched with { ClosedLoopEnabled = closedLoopEnabled.Value };
            if (closedLoopTrim.HasValue)
            {
                int clamped = Math.Clamp(closedLoopTrim.Value, 0, 15);
                if (clamped != closedLoopTrim.Value)
                    adjustments.Add($"closed_loop_trim_percent clamped from {closedLoopTrim.Value} to {clamped}");
                sched = sched with { ClosedLoopTrimPercent = clamped };
            }
            next.Scheduler = sched;
            next.Normalize(targetMode);

            bool shouldApply = applyNowParam ?? (targetMode == vm.ActivePowerMode);
            if (dryRun)
            {
                return (object)new
                {
                    dry_run = true,
                    mode = canonicalName.ToLowerInvariant(),
                    would_apply_now = shouldApply,
                    before = FormatFanProfile(before),
                    after = FormatFanProfile(next),
                    safety_adjustments = adjustments
                };
            }

            Audit($"set_fan_curve mode={canonicalName} control_mode={next.ControlMode} apply_now={shouldApply} adjustments={adjustments.Count}");
            vm.SaveFanProfile(targetMode, next);

            bool applied = false;
            string applyStatus = "Saved without applying immediately.";
            if (shouldApply)
            {
                try
                {
                    await vm.ApplyFanProfileAsync();
                    applied = true;
                    applyStatus = vm.DiagnosticMessage;
                }
                catch (Exception ex)
                {
                    applied = false;
                    applyStatus = ex.Message;
                }
            }

            return (object)new
            {
                dry_run = false,
                mode = canonicalName.ToLowerInvariant(),
                saved = true,
                applied,
                apply_status = applyStatus,
                before = FormatFanProfile(before),
                after = FormatFanProfile(vm.LoadFanProfile(targetMode)),
                safety_adjustments = adjustments
            };
        }).ConfigureAwait(false);

        return Success(id, payload);
    }

    private async Task<McpBridgeResponse> HandleSetForegroundBindingsAsync(string id, ShellWindow shell, JsonElement? args)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty("bindings", out JsonElement bindingsEl) ||
            bindingsEl.ValueKind != JsonValueKind.Array)
        {
            return Fail(id, "Parameter 'bindings' array is required.", "INVALID_PARAMS");
        }

        var parsed = new List<KeyValuePair<string, byte>>();
        foreach (JsonElement item in bindingsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                return Fail(id, "Each binding entry must be an object with 'process' and 'mode'.", "INVALID_PARAMS");

            if (!TryGetOptionalString(item, "process", out string? rawProcess) || string.IsNullOrWhiteSpace(rawProcess))
                return Fail(id, "Each binding entry must specify a non-empty 'process' executable name.", "INVALID_PARAMS");

            string procName = Path.GetFileName(rawProcess.Trim());
            if (string.IsNullOrWhiteSpace(procName))
                return Fail(id, $"Invalid process name '{rawProcess}'.", "INVALID_PARAMS");

            if (!TryGetOptionalString(item, "mode", out string? modeStr) ||
                !McpSafetyGuard.TryParsePowerMode(modeStr, out byte boundMode, out _))
            {
                return Fail(id, $"Invalid mode '{modeStr}' for process '{procName}'.", "INVALID_PARAMS");
            }

            parsed.Add(new KeyValuePair<string, byte>(procName, boundMode));
        }

        bool merge = GetOptionalBool(args, "merge") ?? false;
        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        object payload = await RunOnUiAsync(shell.DispatcherQueue, () =>
        {
            MainViewModel vm = shell.ViewModel;
            IReadOnlyDictionary<string, byte> before = vm.GetForegroundFanBindings();
            var next = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

            if (merge)
            {
                foreach (var kv in before)
                    next[kv.Key] = kv.Value;
            }

            foreach (var kv in parsed)
                next[kv.Key] = kv.Value;

            static object[] FormatBindings(IEnumerable<KeyValuePair<string, byte>> map) =>
                map.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => (object)new
                    {
                        process = kv.Key,
                        mode = McpSafetyGuard.PowerModeToName(kv.Value).ToLowerInvariant(),
                        mode_code = kv.Value
                    })
                    .ToArray();

            if (dryRun)
            {
                return (object)new
                {
                    dry_run = true,
                    merge,
                    before = FormatBindings(before),
                    after = FormatBindings(next)
                };
            }

            Audit($"set_foreground_bindings count={next.Count} merge={merge}");
            vm.SaveForegroundFanBindings(next);
            IReadOnlyDictionary<string, byte> saved = vm.GetForegroundFanBindings();

            return (object)new
            {
                dry_run = false,
                merge,
                before = FormatBindings(before),
                after = FormatBindings(saved)
            };
        }).ConfigureAwait(false);

        return Success(id, payload);
    }

    private async Task<McpBridgeResponse> HandleSetGpuClockOffsetAsync(string id, ShellWindow shell, JsonElement? args)
    {
        bool reset = GetOptionalBool(args, "reset") ?? false;
        bool allModes = GetOptionalBool(args, "all_modes") ?? false;
        int? requestedCore = GetOptionalInt(args, "core_mhz");
        int? requestedMem = GetOptionalInt(args, "memory_mhz");
        bool? applyNowParam = GetOptionalBool(args, "apply_now");
        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        byte? explicitMode = null;
        if (TryGetOptionalString(args, "mode", out string? modeStr) && !string.IsNullOrWhiteSpace(modeStr))
        {
            if (!McpSafetyGuard.TryParsePowerMode(modeStr, out byte parsedMode, out _))
                return Fail(id, $"Unsupported power mode '{modeStr}'.", "INVALID_PARAMS");
            explicitMode = parsedMode;
        }

        if (allModes && (!reset || explicitMode.HasValue))
            return Fail(id, "all_modes requires reset=true and cannot be combined with mode.", "INVALID_PARAMS");
        if (reset && (requestedCore.HasValue || requestedMem.HasValue))
            return Fail(id, "Do not combine reset with clock offsets.", "INVALID_PARAMS");
        if (!reset && !requestedCore.HasValue && !requestedMem.HasValue)
        {
            return Fail(id, "Specify 'core_mhz' and/or 'memory_mhz', or set 'reset': true.", "INVALID_PARAMS");
        }

        McpBridgeResponse response = await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            byte targetMode = explicitMode ?? vm.ActivePowerMode;
            if (!allModes && !ProfileManager.IsSupportedMode(targetMode))
                return Fail(id, "The active power mode is unavailable. Specify a mode.", "INVALID_PARAMS");

            if (reset)
            {
                var plan = new MainViewModel.GpuClockResetPlan(vm.ActivePowerMode, explicitMode, allModes, applyNowParam);
                string[] affectedModes = plan.Modes.Select(m => McpSafetyGuard.PowerModeToName(m).ToLowerInvariant()).ToArray();
                if (dryRun)
                {
                    return Success(id, new
                    {
                        dry_run = true,
                        reset = true,
                        affected_modes = affectedModes,
                        would_apply_now = plan.ApplyNow,
                        would_clear_saved_offsets = true,
                        target_core_mhz = 0,
                        target_memory_mhz = 0
                    });
                }

                Audit($"set_gpu_clock_offset reset=true modes={string.Join(",", affectedModes)} apply_now={plan.ApplyNow}");
                var resetRes = await vm.ResetGpuClockOffsetsAsync(plan);
                if (!resetRes.Success)
                    return new McpBridgeResponse(id, Ok: false,
                        Result: JsonSerializer.SerializeToElement(new
                        {
                            affected_modes = affectedModes, applied = resetRes.Applied, saved = resetRes.Saved
                        }, PerformixMcpProtocol.JsonOptions),
                        Error: resetRes.Status,
                        ErrorCode: resetRes.Applied || !plan.ApplyNow ? "GPU_CLOCK_SAVE_FAILED" : "GPU_CLOCK_RESET_FAILED");

                return Success(id, new
                {
                    dry_run = false,
                    reset = true,
                    affected_modes = affectedModes,
                    applied = resetRes.Applied,
                    saved = resetRes.Saved,
                    status = resetRes.Status,
                    core_mhz = 0,
                    memory_mhz = 0
                });
            }

            if (vm.GpuClockTuningState is null)
                await vm.RefreshGpuClockTuningAsync();
            GpuClockTuningState? state = vm.GpuClockTuningState;
            if (state is null)
            {
                return Fail(id, vm.GpuClockTuningUnavailableReason, "GPU_CLOCK_UNAVAILABLE");
            }

            string modeName = McpSafetyGuard.PowerModeToName(targetMode);
            ModeTuningConfig savedMode = GetModeTuning(ConfigurationService.Instance.GetSnapshot().Tuning, targetMode);

            int rawCore = requestedCore ?? savedMode.GpuCoreClockOffsetMhz ?? state.Current.CoreMhz;
            int rawMem = requestedMem ?? savedMode.GpuMemoryClockOffsetMhz ?? state.Current.MemoryMhz;

            int hwMinCore = Math.Max(0, state.Core.MinimumMhz);
            int hwMaxCore = Math.Min(GpuClockTuningState.MaximumCoreOffsetMhz, state.Core.MaximumMhz);
            int hwMinMem = Math.Max(0, state.Memory.MinimumMhz);
            int hwMaxMem = Math.Min(McpSafetyGuard.MaxGpuMemoryOffsetMhz, state.Memory.MaximumMhz);

            var (clampedCore, clampedMem, adjustments) = McpSafetyGuard.ClampGpuClockOffsets(
                rawCore, rawMem, hwMinCore, hwMaxCore, hwMinMem, hwMaxMem);

            bool shouldApply = applyNowParam ?? (targetMode == vm.ActivePowerMode);
            if (dryRun)
            {
                return Success(id, new
                {
                    dry_run = true,
                    mode = modeName.ToLowerInvariant(),
                    would_apply_now = shouldApply,
                    before = new
                    {
                        saved_enabled = savedMode.ApplyGpuClockOffsets,
                        saved_core_mhz = savedMode.GpuCoreClockOffsetMhz,
                        saved_memory_mhz = savedMode.GpuMemoryClockOffsetMhz,
                        live_core_mhz = state.Current.CoreMhz,
                        live_memory_mhz = state.Current.MemoryMhz
                    },
                    after = new
                    {
                        core_mhz = clampedCore,
                        memory_mhz = clampedMem
                    },
                    hardware_limits = new
                    {
                        core_min_mhz = hwMinCore,
                        core_max_mhz = hwMaxCore,
                        memory_min_mhz = hwMinMem,
                        memory_max_mhz = hwMaxMem
                    },
                    safety_adjustments = adjustments
                });
            }

            Audit($"set_gpu_clock_offset mode={modeName} core={clampedCore}MHz mem={clampedMem}MHz apply_now={shouldApply}");
            if (shouldApply)
            {
                bool ok = await vm.ApplyTuningProfileAsync(
                    mode: targetMode,
                    pl1: 0,
                    pl2: 0,
                    tau: 0,
                    offsets: new PreySense.Core.Driver.GpuPowerOffsets(0, 0, 0),
                    persist: true,
                    prochotOffsetCelsius: null,
                    applyProchotOffset: false,
                    applyCpuLimits: false,
                    applyGpuLimits: false,
                    persistApplySwitches: true,
                    restoreMsrToStaticFloor: false,
                    clockOffsets: new GpuClockOffsets(clampedCore, clampedMem),
                    applyGpuClockOffsets: true);

                if (!ok)
                    return Fail(id, vm.DiagnosticMessage, "GPU_CLOCK_APPLY_FAILED");
            }
            else
            {
                ConfigurationService.Instance.Update(cfg =>
                {
                    ModeTuningConfig profile = GetModeTuning(cfg.Tuning, targetMode);
                    profile.ApplyGpuClockOffsets = true;
                    profile.GpuCoreClockOffsetMhz = clampedCore;
                    profile.GpuMemoryClockOffsetMhz = clampedMem;
                });
            }

            return Success(id, new
            {
                dry_run = false,
                mode = modeName.ToLowerInvariant(),
                applied = shouldApply,
                saved = true,
                core_mhz = clampedCore,
                memory_mhz = clampedMem,
                status = vm.DiagnosticMessage,
                safety_adjustments = adjustments
            });
        }).ConfigureAwait(false);

        return response;
    }

    private async Task<McpBridgeResponse> HandleSetDisplayAsync(string id, ShellWindow shell, JsonElement? args)
    {
        int? targetHz = GetOptionalInt(args, "refresh_rate_hz");
        bool? autoRefresh = GetOptionalBool(args, "auto_refresh_rate");
        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        if (!targetHz.HasValue && !autoRefresh.HasValue)
        {
            return Fail(id, "At least one of 'refresh_rate_hz' or 'auto_refresh_rate' must be provided.", "INVALID_PARAMS");
        }

        McpBridgeResponse response = await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            int[] supportedRates = ParseAvailableRefreshRates(vm);

            if (targetHz.HasValue && supportedRates.Length > 0 && !supportedRates.Contains(targetHz.Value))
            {
                return Fail(
                    id,
                    $"Refresh rate {targetHz.Value} Hz is not supported by this display. Supported rates: {string.Join(", ", supportedRates)} Hz.",
                    "INVALID_PARAMS");
            }

            var before = new
            {
                refresh_rate_hz = vm.CurrentRefreshRate,
                auto_refresh_rate = vm.IsAutoRefreshRateEnabled
            };

            if (dryRun)
            {
                return Success(id, new
                {
                    dry_run = true,
                    before,
                    after = new
                    {
                        refresh_rate_hz = targetHz ?? vm.CurrentRefreshRate,
                        auto_refresh_rate = autoRefresh ?? vm.IsAutoRefreshRateEnabled
                    },
                    available_refresh_rates_hz = supportedRates
                });
            }

            Audit($"set_display hz={targetHz?.ToString() ?? "unchanged"} auto={autoRefresh?.ToString() ?? "unchanged"}");
            if (autoRefresh.HasValue && vm.IsAutoRefreshRateEnabled != autoRefresh.Value)
            {
                vm.IsAutoRefreshRateEnabled = autoRefresh.Value;
                vm.PersistSessionSettings(includeLighting: false);
            }

            if (targetHz.HasValue)
            {
                await vm.SetRefreshRateAsync(targetHz.Value);
            }

            return Success(id, new
            {
                dry_run = false,
                before,
                after = new
                {
                    refresh_rate_hz = vm.CurrentRefreshRate,
                    auto_refresh_rate = vm.IsAutoRefreshRateEnabled
                },
                status = vm.DiagnosticMessage
            });
        }).ConfigureAwait(false);

        return response;
    }

    private async Task<McpBridgeResponse> HandleSetLightingAsync(string id, ShellWindow shell, JsonElement? args)
    {
        int? rawBrightness = GetOptionalInt(args, "brightness");
        int? rawSpeed = GetOptionalInt(args, "speed");
        int? rawTimeout = GetOptionalInt(args, "timeout_seconds");
        bool? syncZones = GetOptionalBool(args, "sync_zones");
        bool dryRun = GetOptionalBool(args, "dry_run") ?? false;

        TryGetOptionalString(args, "effect", out string? rawEffect);
        TryGetOptionalString(args, "preset", out string? rawPreset);
        TryGetOptionalString(args, "color_hex", out string? rawColorHex);

        string[]? rawZoneColors = null;
        if (args is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty("zone_colors", out JsonElement zoneColorsEl) &&
            zoneColorsEl.ValueKind != JsonValueKind.Null)
        {
            if (zoneColorsEl.ValueKind != JsonValueKind.Array || zoneColorsEl.GetArrayLength() != 4)
                return Fail(id, "Parameter 'zone_colors' must be an array of exactly 4 hex colors.", "INVALID_PARAMS");

            rawZoneColors = new string[4];
            int idx = 0;
            foreach (JsonElement colorEl in zoneColorsEl.EnumerateArray())
            {
                if (colorEl.ValueKind != JsonValueKind.String ||
                    !McpSafetyGuard.TryNormalizeHexColor(colorEl.GetString(), out string normZone))
                {
                    return Fail(id, $"Invalid hex color at zone_colors[{idx}]. Expected #RRGGBB.", "INVALID_PARAMS");
                }
                rawZoneColors[idx++] = normZone;
            }
        }

        if (!rawBrightness.HasValue &&
            !rawSpeed.HasValue &&
            !rawTimeout.HasValue &&
            !syncZones.HasValue &&
            string.IsNullOrWhiteSpace(rawEffect) &&
            string.IsNullOrWhiteSpace(rawPreset) &&
            string.IsNullOrWhiteSpace(rawColorHex) &&
            rawZoneColors is null)
        {
            return Fail(id, "At least one lighting parameter must be provided.", "INVALID_PARAMS");
        }

        string? normalizedColorHex = null;
        if (!string.IsNullOrWhiteSpace(rawColorHex))
        {
            if (!McpSafetyGuard.TryNormalizeHexColor(rawColorHex, out string normColor))
                return Fail(id, $"Invalid hex color '{rawColorHex}'. Expected #RRGGBB.", "INVALID_PARAMS");
            normalizedColorHex = normColor;
        }

        string? normalizedEffect = null;
        if (!string.IsNullOrWhiteSpace(rawEffect))
        {
            if (!MainViewModel.TryValidateLightingEffectTag(rawEffect, out string normEffect))
                return Fail(id, $"Unsupported lighting effect '{rawEffect}'. Expected HW:0..HW:7 or a valid DYN:* effect.", "INVALID_PARAMS");
            normalizedEffect = normEffect;
        }

        string? validatedPreset = null;
        if (!string.IsNullOrWhiteSpace(rawPreset))
        {
            if (!MainViewModel.TryGetZonePresetColors(rawPreset, out _, out _))
                return Fail(id, $"Unknown lighting preset '{rawPreset}'.", "INVALID_PARAMS");
            validatedPreset = rawPreset.Trim();
        }

        var adjustments = new List<string>();
        int? brightness = null;
        if (rawBrightness.HasValue)
        {
            brightness = Math.Clamp(rawBrightness.Value, 0, 100);
            if (brightness.Value != rawBrightness.Value)
                adjustments.Add($"brightness clamped from {rawBrightness.Value} to {brightness.Value}");
        }

        int? speed = null;
        if (rawSpeed.HasValue)
        {
            speed = Math.Clamp(rawSpeed.Value, 0, 100);
            if (speed.Value != rawSpeed.Value)
                adjustments.Add($"speed clamped from {rawSpeed.Value} to {speed.Value}");
        }

        int? timeoutSeconds = null;
        if (rawTimeout.HasValue)
        {
            timeoutSeconds = Math.Clamp(rawTimeout.Value, 0, 120);
            if (timeoutSeconds.Value != rawTimeout.Value)
                adjustments.Add($"timeout_seconds clamped from {rawTimeout.Value} to {timeoutSeconds.Value}");
        }

        object payload = await RunOnUiAsync(shell.DispatcherQueue, async () =>
        {
            MainViewModel vm = shell.ViewModel;
            object before = CaptureLightingSummary(vm);

            if (dryRun)
            {
                return (object)new
                {
                    dry_run = true,
                    before,
                    requested = new
                    {
                        brightness,
                        speed,
                        timeout_seconds = timeoutSeconds,
                        effect = normalizedEffect,
                        preset = validatedPreset,
                        color_hex = normalizedColorHex,
                        zone_colors = rawZoneColors,
                        sync_zones = syncZones
                    },
                    safety_adjustments = adjustments
                };
            }

            Audit($"set_lighting brightness={brightness?.ToString() ?? "-"} effect={normalizedEffect ?? "-"} preset={validatedPreset ?? "-"} color={normalizedColorHex ?? "-"}");
            await vm.ApplyLightingChangesFromMcpAsync(
                brightness: brightness,
                speed: speed,
                timeoutSeconds: timeoutSeconds,
                effectTag: normalizedEffect,
                presetName: validatedPreset,
                colorHex: normalizedColorHex,
                zoneColors: rawZoneColors,
                syncZones: syncZones);

            return (object)new
            {
                dry_run = false,
                before,
                after = CaptureLightingSummary(vm),
                safety_adjustments = adjustments
            };
        }).ConfigureAwait(false);

        return Success(id, payload);
    }

    private static object CaptureLightingSummary(MainViewModel vm) => new
    {
        brightness = vm.RgbBrightness,
        speed = vm.RgbSpeed,
        effect = vm.LightingEffectTag,
        preset = vm.SelectedZonePreset,
        sync_zones = vm.IsRgbSyncZonesEnabled,
        timeout_seconds = vm.KbdTimeoutSeconds,
        selected_color_hex = vm.SelectedHexColor,
        zone_colors = new[] { vm.Zone1HexColor, vm.Zone2HexColor, vm.Zone3HexColor, vm.Zone4HexColor }
    };

    private static object FormatCpuSchedule(CpuScheduling.CpuScheduleConfig schedule) => new
    {
        ac = FormatCpuScheduleSide(schedule.Ac),
        dc = FormatCpuScheduleSide(schedule.Dc)
    };

    private static object FormatCpuScheduleSide(CpuScheduling.CpuScheduleValues v) => new
    {
        max_processor_state = v.MaxProcessorState,
        boost_mode = v.BoostMode,
        epp = v.Epp,
        core_parking_min = v.CoreParkingMin,
        core_parking_max = v.CoreParkingMax,
        max_frequency_mhz = v.MaxFrequencyMhz
    };

    private static object FormatFanProfile(FanCurveProfile fan) => new
    {
        control_mode = fan.ControlMode.ToString().ToLowerInvariant(),
        ramp_up_seconds = fan.RampUpSeconds,
        cpu_temps = fan.Curve.CpuCurve.Temps,
        cpu_duties = fan.Curve.CpuCurve.Duties,
        gpu_temps = fan.Curve.GpuCurve.GpuTemps,
        gpu_duties = fan.Curve.GpuCurve.GpuDuties,
        ramp_up_percent_per_second = fan.Curve.RampUpPercentPerSecond,
        ramp_down_percent_per_second = fan.Curve.RampDownPercentPerSecond,
        hysteresis_celsius = fan.Curve.HysteresisCelsius,
        predictive_enabled = fan.Scheduler.PredictiveEnabled,
        predictive_load_percent = fan.Scheduler.PredictiveLoadPercent,
        predictive_lead_celsius = fan.Scheduler.PredictiveLeadCelsius,
        closed_loop_enabled = fan.Scheduler.ClosedLoopEnabled,
        closed_loop_trim_percent = fan.Scheduler.ClosedLoopTrimPercent
    };

    private static CpuScheduling.CpuScheduleValues MergeCpuScheduleValues(
        CpuScheduling.CpuScheduleValues current,
        JsonElement patch) => new(
        MaxProcessorState: GetOptionalInt(patch, "max_processor_state") ?? current.MaxProcessorState,
        BoostMode: GetOptionalInt(patch, "boost_mode") ?? current.BoostMode,
        Epp: GetOptionalInt(patch, "epp") ?? current.Epp,
        CoreParkingMin: GetOptionalInt(patch, "core_parking_min") ?? current.CoreParkingMin,
        CoreParkingMax: GetOptionalInt(patch, "core_parking_max") ?? current.CoreParkingMax,
        MaxFrequencyMhz: GetOptionalInt(patch, "max_frequency_mhz") ?? current.MaxFrequencyMhz);

    private static ModeTuningConfig GetModeTuning(TuningConfig tuning, byte mode) => mode switch
    {
        0 => tuning.Quiet,
        1 => tuning.Balanced,
        4 => tuning.Performance,
        5 => tuning.Turbo,
        6 => tuning.Eco,
        _ => tuning.Balanced
    };

    private static int[] ParseAvailableRefreshRates(MainViewModel vm) =>
        vm.AvailableRefreshRates
            .Select(s => int.TryParse(s.Replace("Hz", "", StringComparison.OrdinalIgnoreCase).Trim(), out int hz) ? hz : 0)
            .Where(hz => hz > 0)
            .Distinct()
            .OrderByDescending(hz => hz)
            .ToArray();

    private static McpBridgeResponse Success(string id, object payload) =>
        new(id, Ok: true, Result: JsonSerializer.SerializeToElement(payload, PerformixMcpProtocol.JsonOptions));

    private static McpBridgeResponse Fail(string id, string error, string errorCode) =>
        new(id, Ok: false, Error: error, ErrorCode: errorCode);

    private static void Audit(string message)
    {
        ShellLog.Write("mcp", message);
        AppLogger.Log($"[MCP] {message}");
    }

    private static Task<T> RunOnUiAsync<T>(DispatcherQueue queue, Func<T> action)
    {
        if (queue.HasThreadAccess)
            return Task.FromResult(action());

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(() =>
        {
            try { tcs.TrySetResult(action()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }))
        {
            tcs.TrySetException(new InvalidOperationException("Performix UI dispatcher is shutting down."));
        }

        return tcs.Task;
    }

    private static Task<T> RunOnUiAsync<T>(DispatcherQueue queue, Func<Task<T>> action)
    {
        if (queue.HasThreadAccess)
            return action();

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(async () =>
        {
            try { tcs.TrySetResult(await action()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }))
        {
            tcs.TrySetException(new InvalidOperationException("Performix UI dispatcher is shutting down."));
        }

        return tcs.Task;
    }

    private static bool TryGetOptionalString(JsonElement? parent, string propertyName, out string? value)
    {
        value = null;
        if (parent is not { ValueKind: JsonValueKind.Object } obj)
            return false;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
            return false;
        if (prop.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"Parameter '{propertyName}' must be a string.");
        value = prop.GetString();
        return true;
    }

    private static bool TryGetOptionalObject(JsonElement? parent, string propertyName, out JsonElement value)
    {
        value = default;
        if (parent is not { ValueKind: JsonValueKind.Object } obj)
            return false;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
            return false;
        if (prop.ValueKind != JsonValueKind.Object)
            throw new ArgumentException($"Parameter '{propertyName}' must be a JSON object.");
        value = prop;
        return true;
    }

    private static int? GetOptionalInt(JsonElement? parent, string propertyName)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } obj)
            return null;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
            return null;
        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int value))
            throw new ArgumentException($"Parameter '{propertyName}' must be an integer.");
        return value;
    }

    private static bool? GetOptionalBool(JsonElement? parent, string propertyName)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } obj)
            return null;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
            return null;
        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException($"Parameter '{propertyName}' must be a boolean.");
        return prop.GetBoolean();
    }

    private static int[]? GetOptionalIntArray(JsonElement? parent, string propertyName)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } obj)
            return null;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
            return null;
        if (prop.ValueKind != JsonValueKind.Array)
            throw new ArgumentException($"Parameter '{propertyName}' must be an integer array.");

        var result = new int[prop.GetArrayLength()];
        int i = 0;
        foreach (JsonElement el in prop.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int val))
                throw new ArgumentException($"Parameter '{propertyName}[{i}]' must be an integer.");
            result[i++] = val;
        }

        return result;
    }
}
