using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using PreySense.Core.Configuration;
using PreySense.Core.Diagnostics;
using PreySense.Core.Hardware;
using PreySense.Core.Services;
using PreySense.Frontend.Services;
using PreySense.Frontend.ViewModels;

namespace Predex.WinUI.Services;

// One session for all navigation pages. The shell owns mode and power notifications.
internal sealed partial class CpuTuningService
{
    public static CpuTuningService Instance { get; } = new();
    private readonly SemaphoreSlim _gate = new(1);
    private readonly CpuTuningSession _session;
    private readonly CpuRecoveryJournal _journal;
    private MainViewModel? _vm;
    private DispatcherQueue? _ui;
    private bool _closing;
    private volatile bool _updating;
    private byte? _verified;
    private byte? _statusMode;
    private bool _statusConfirmsPreset;
    private readonly Dictionary<byte, string> _lastApplyIssue = new();
    public string Status { get; private set; } = "";
    public event Action? StatusChanged;
    public bool NeedsRecovery => _session.NeedsRecovery || _ratios.NeedsRecovery;
    public bool IsVerified(byte mode, CpuTuningPreset preset) => _verified == mode && _session.IsApplied(mode, preset);
    public bool CanStop(byte mode) => _session.CanStop(mode);
    public string StatusFor(byte? mode, bool editing) =>
        (_statusMode.HasValue && _statusMode != mode) || (editing && _statusConfirmsPreset) ? "" : Status;
    private static string Text(string zh, string en) => LocalizationService.IsChinese ? zh : en;

    private CpuTuningService()
    {
        var directory = Path.GetDirectoryName(ConfigurationService.Instance.ConfigPath)!;
        _journal = new(directory);
        _ratioJournal = new(directory);
        _ratios = new(work => TurboHardware.Exclusive(device => work(device)),
            TurboHardware.RequireProfile, _ratioJournal.Save, () => Thread.Sleep(350));
        _session = new(CommitAsync, RestoreRecordAsync, _journal.Save);
    }

    private Task<string> CommitAsync(byte mode, CpuTuningPreset preset, Action<string, string> prepare)
    {
        var args = preset.ToArguments().Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray();
        return RunAsync("--apply", args, async (before, target) =>
        {
            if (await CurrentAcModeAsync() != mode)
                throw new InvalidOperationException(Text("供电或档位已改变，已取消提交。", "Power or mode changed. Commit cancelled."));
            prepare(before, target);
        });
    }

    private static async Task<string> RestoreRecordAsync(CpuRecovery record)
    {
        string result = await RunAsync("--restore", record.Arguments);
        return result.Split('|', 2)[1];
    }

    public void Attach(MainViewModel vm)
    {
        _ui = DispatcherQueue.GetForCurrentThread();
        _vm = vm;
        vm.PropertyChanged += Changed;
        try
        {
            if (_ratioJournal.Exists)
                Report(PriorRatioWarning());
            else if (_journal.HasPrevious)
                Report(Text("发现上次运行留下的 CPU 恢复记录。请先读取当前值并核对配置目录中的 cpu-recovery 文件。本次启动未写入参数。",
                    "An earlier CPU recovery record exists. Read current values and check cpu-recovery files in the settings folder. No settings were applied on startup."));
        }
        catch (Exception ex) { ShellLog.Write("cpu-tuning", ex.Message); }
    }

    public CpuTuningPreset ForMode(byte mode) => SavedPreset(mode) ?? new();

    private static CpuTuningPreset? SavedPreset(byte mode)
    {
        var presets = ConfigurationService.Instance.GetSnapshot().Tuning.IntelCpuPresets;
        return presets != null && presets.TryGetValue(CpuTuningPreset.Key(mode), out var p) &&
            p?.IsValid() == true ? p : null;
    }

    public bool IsEnabled(byte mode) => _session.Armed(mode);

    private void Report(string message, byte? mode = null, bool confirmsPreset = false)
    {
        _statusMode = mode;
        _statusConfirmsPreset = confirmsPreset;
        Status = message;
        StatusChanged?.Invoke();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainViewModel.ActivePowerMode) or nameof(MainViewModel.IsAcConnected))) return;
        _ui?.TryEnqueue(async () =>
        {
            if (_closing || _session.NeedsRecovery) return;
            await SerializedAsync(async () =>
            {
                if (_ratios.HasWork)
                {
                    await FollowPerformanceAsync();
                    return;
                }
                if (!_session.HasWork || _session.NeedsRecovery) return;
                _verified = null;
                byte? actual = await CurrentAcModeAsync();
                if (_session.Active == actual)
                {
                    if (actual == null) return;
                    // Wake can raise the same mode after firmware restored its own values.
                    await ReadAndCheckAsync();
                }
                else
                {
                    if (_session.Active == null && (!actual.HasValue || !_session.Armed(actual.Value))) return;
                    try { await _session.ReconcileAsync(actual); }
                    catch (Exception ex)
                    {
                        if (actual.HasValue) _lastApplyIssue[actual.Value] = Explain(ex);
                        throw;
                    }
                }
                await CheckAfterApplyAsync();
            });
        });
    }

    // A transient WMI failure isn't evidence of a switch to battery or another mode.
    private async Task<byte?> CurrentAcModeAsync(bool requireVmPower = true)
    {
        if (_closing || _vm?.HardwareService is not ProductionHardwareService hw) return null;
        var live = await Task.Run(() =>
        {
            var source = hw.GetPowerSource();
            return (source, mode: source == PowerSourceKind.Ac && hw.TryGetPowerMode(out byte m) ? m : byte.MaxValue);
        }).WaitAsync(TimeSpan.FromSeconds(5));
        if (_closing || live.source == PowerSourceKind.Battery) return null;
        if (live.source != PowerSourceKind.Ac || live.mode == byte.MaxValue ||
            (requireVmPower && !_vm.IsAcConnected) || _vm.ActivePowerMode != live.mode)
            throw new InvalidOperationException(Text("供电或档位尚未确认，稍后请重新读取。", "Power or mode unconfirmed. Read again shortly."));
        return live.mode is 4 or 5 ? live.mode : null;
    }

    private async Task CheckAfterApplyAsync()
    {
        if (_session.Active is byte mode)
        {
            if (await CurrentAcModeAsync() == mode)
            {
                if (SavedPreset(mode) is { } saved && _session.IsApplied(mode, saved))
                {
                    _verified = mode;
                    _lastApplyIssue.Remove(mode);
                    Report(Text($"已应用，Intel XTU 回读一致。1–8 核倍频均为 {saved.Ratio}×。",
                        $"Applied and verified through Intel XTU. All 1–8 core ratios are {saved.Ratio}×."), mode, confirmsPreset: true);
                }
                else
                    Report(Text("新预设尚未应用，仍可恢复之前的改动。",
                        "The new preset has not been applied. Previous changes can still be restored."), mode);
                return;
            }
            await _session.RestoreAsync();
        }
        Report(Restored());
    }

    private string Restored() => _session.Skipped == ""
        ? Text("已恢复本次更改的参数。", "This session’s changes have been restored.")
        : Text("已恢复其余参数，以下外部变更已保留，自动调校已暂停。", "Other changes restored. External values preserved. Automatic tuning paused. ")
            + " " + _session.Skipped;

    private void Save(byte mode, CpuTuningPreset preset)
    {
        if (_ratios.HasWork) throw new InvalidOperationException("Stop ratio-only tuning first.");
        if (!preset.IsValid()) throw new ArgumentOutOfRangeException(nameof(preset));
        var key = CpuTuningPreset.Key(mode);
        ConfigurationService.Instance.Update(c => (c.Tuning.IntelCpuPresets ??= new())[key] = preset);
        _session.PresetSaved(mode, preset);
        if (_verified == mode) _verified = null;
    }

    public Task SaveOnlyAsync(byte mode, CpuTuningPreset preset) => SerializedAsync(() =>
    {
        Save(mode, preset);
        Report(Text($"已保存 {preset.Ratio}×，本次未更改 CPU 参数。", $"Saved {preset.Ratio}×. Current CPU settings are unchanged."), mode);
        return Task.CompletedTask;
    });

    public Task ApplyAsync(byte mode, CpuTuningPreset preset) => SerializedAsync(async () =>
    {
        if (_ratioJournal.Exists) throw new InvalidOperationException(PriorRatioWarning());
        Save(mode, preset);
        _verified = null;
        Report(Text("已保存，正在核对供电和档位…", "Saved. Checking power and mode…"), mode);
        try
        {
            if (await CurrentAcModeAsync() != mode)
            {
                _lastApplyIssue[mode] = Text("请接通电源并确认当前档位。", "Check AC power and the selected mode.");
                Report(Text("已保存，未应用。", "Saved only. ") + _lastApplyIssue[mode], mode);
                return;
            }
            await _session.EnableAsync(mode, preset);
            await CheckAfterApplyAsync();
        }
        catch (Exception ex)
        {
            _lastApplyIssue[mode] = Explain(ex);
            Report(Text("参数已保存，应用未通过验证。", "Saved. Application could not be verified. ") + _lastApplyIssue[mode], mode);
            ShellLog.Write("cpu-tuning", Status);
        }
    });

    private async Task<string[]> ReadAndCheckAsync()
    {
        var result = (await RunAsync("--read", [])).Split('|', 2);
        _session.VerifyCurrent(result[0]);
        return result;
    }

    private static async Task<CpuMsrReading> ReadTurboTableAsync()
    {
        try
        {
            return await Task.Run(() =>
            {
                using var reader = new CpuMsrReader();
                return reader.Read();
            }).WaitAsync(TimeSpan.FromSeconds(4));
        }
        catch (Exception ex)
        {
            ShellLog.Write("cpu-tuning", "MSR read unavailable: " + ex.GetType().Name);
            return new();
        }
    }

    private static string TurboTableText(CpuMsrReading reading)
    {
        var table = reading.TurboRatios;
        if (table.Length != 8)
            return reading.Status == "access_denied"
                ? Text("无权读取硬件倍频表。", "Access denied reading hardware ratios.")
                : Text("未读到硬件倍频表。", "Hardware ratios unavailable.");
        var ratios = table.All(v => v == table[0]) ? table[0] + "×" : string.Join(" / ", table);
        return Text("硬件 1–8 核上限 · MSR 0x1AD  ", "Hardware limits for 1–8 active cores · MSR 0x1AD  ") + ratios;
    }

    public Task ReadAsync() => SerializedAsync(async () =>
    {
        _verified = null;
        byte? mode = _vm?.ActivePowerMode;
        Report(Text("正在读取 Intel XTU 和硬件倍频表…", "Reading Intel XTU and hardware ratios…"));
        string[] result;
        try { result = (await RunAsync("--read", [])).Split('|', 2); }
        catch (Exception ex)
        {
            var fallback = await ReadTurboTableAsync();
            string ratioNote = CheckRatioRead(fallback);
            ShellLog.Write("cpu-tuning", ex.Message);
            if (_vm?.ActivePowerMode != mode)
                Report(Text("档位已改变，请重新读取当前值。", "Mode changed. Read the current settings again."));
            else
                Report(ratioNote + TurboTableText(fallback) + "\n" + Explain(ex), mode);
            return;
        }
        var hardware = await ReadTurboTableAsync();
        var values = result[0].Split(',');
        var ratios = values[6..];
        bool? tablesMatch = hardware.MatchesXtuRatios(ratios);
        string warning = CheckRatioRead(hardware);
        try { _session.VerifyCurrent(result[0]); }
        catch (InvalidOperationException ex) when (_session.NeedsRecovery)
        {
            // Show the measured values even on the first read that detects drift.
            warning += Explain(ex) + "\n";
        }
        if (tablesMatch != false && _session.Active is byte current && _session.Armed(current) && await CurrentAcModeAsync() == current)
            _verified = current;
        if (_vm?.ActivePowerMode != mode)
        {
            Report(Text("档位已改变，请重新读取当前值。", "Mode changed. Read the current settings again."));
            return;
        }
        string actual = ratios.All(r => r == ratios[0]) && ratios[0] != "--"
            ? ratios[0] + "×" : string.Join(" / ", ratios);
        string comparison = Text("XTU 当前 1–8 核倍频  ", "Current XTU ratios for 1–8 cores  ") + actual;
        string issue = "";
        // While following the independent table the saved XTU preset may
        // intentionally differ, especially on battery. Show both live readings.
        if (!_ratios.HasWork && mode is 4 or 5)
        {
            if (SavedPreset(mode.Value) is { } saved)
            {
                comparison = Text($"本档已保存 {saved.Ratio}×", $"Saved for this mode {saved.Ratio}×") + " · " + comparison;
                bool? matches = hardware.RawTurboTable().HasValue
                    ? hardware.TurboRatios.All(value => value == saved.Ratio)
                    : saved.MatchesRatios(ratios);
                comparison += matches switch
                {
                    false => Text("\n当前倍频与已保存目标不同。", "\nCurrent ratios differ from the saved target."),
                    null => Text("\n倍频信息不完整，无法核对。", "\nSome ratios are unavailable. Comparison incomplete."),
                    _ => ""
                };
            }
            if (_lastApplyIssue.TryGetValue(mode.Value, out var reason))
                issue = Text("\n本档上次应用未完成 · ", "\nLast unsuccessful attempt for this mode · ") + reason;
        }
        var locked = result[1].Length > 0 ?
            Text("\n不可实时调节  ", "\nUnavailable for live tuning  ") + result[1] : "";
        comparison = TurboTableText(hardware) + "\n" + comparison;
        if (tablesMatch == false)
            comparison += Text("\n硬件与 XTU 读数不同，请重新读取核对。", "\nHardware and XTU disagree. Read again to confirm.");
        Report(warning + comparison + issue + $"\nIntel XTU · PL1 / PL2  {values[1]} / {values[2]} W\n" +
            $"Core / Cache / Intel GPU  {string.Join(" / ", values[3..6])} mV" + locked, mode);
    });

    public Task RetryRestoreAsync() => SerializedAsync(async () =>
    {
        if (!NeedsRecovery) return;
        if (_ratios.NeedsRecovery)
        {
            await StopRatioCoreAsync();
            return;
        }
        await _session.RestoreAsync();
        Report(Restored());
    });

    public Task DisableAsync(byte mode) => SerializedAsync(async () =>
    {
        if (_ratios.HasWork) { await StopRatioCoreAsync(); return; }
        bool active = _session.Active == mode || NeedsRecovery;
        await _session.DisableAsync(mode);
        Report(active ? Restored() : Text("此档已停用。", "Disabled for this mode."));
    });

    private static string Explain(Exception ex)
    {
        if (!LocalizationService.IsChinese) return ex.Message;
        return ex.Message switch
        {
            "Stop ratio-only tuning first." => "请先停用性能档独立倍频。",
            "CPU reports read-only turbo ratios." => "处理器报告倍频表只读，未提交改动。",
            "Expected eight 46x limits." => "当前上限并非八项 46×，已保留原表。",
            "Turbo Boost is off or unavailable." => "未确认睿频已开启，未提交改动。",
            "PawnIO: access_denied" => "无权访问 PawnIO，请确认 Performix 以管理员身份启动。",
            "PawnIO: no_driver" => "无法连接本机的 PawnIO 服务。",
            "PawnIO: untrusted" => "PawnIO 签名或模块校验失败，已停止操作。",
            "AC power required." => "请接通电源后再应用。",
            "Another tuning operation is active." => "其他调校操作正在进行。请稍后重试。",
            _ when ex.Message.StartsWith("Wait for CPU below", StringComparison.Ordinal) =>
                "暂未读到低于 90°C 的 CPU 温度。等负载降低后再试。",
            _ when ex.Message.StartsWith("Close ", StringComparison.Ordinal) =>
                "请先退出 " + ex.Message.Split(' ')[1] + " 再应用。",
            _ when ex.Message.StartsWith("Tuner check: ", StringComparison.Ordinal) =>
                "无法确认其他调校工具已退出。请检查 TS、XTU 界面和 XTU 后台服务。",
            "Expected eight 42x or eight 46x limits." => "硬件倍频表必须全为 42× 或全为 46×，已保留原表。",
            _ when ex.Message.StartsWith("Acer mode changed.", StringComparison.Ordinal) =>
                "未能确认当前设备档位，已暂停应用。",
            "Intel XTU service unavailable or access denied. Check XTU3SERVICE and administrator access." =>
                "Intel XTU 未返回参数。请确认应用拥有管理员权限，且 XTU3SERVICE 正在运行。",
            "CPU settings changed outside Performix. Automatic tuning paused." =>
                "检测到外部参数变化，自动调校已暂停。请核对后恢复。",
            "XTU busy." => "Intel XTU 正忙，请稍后重试。",
            "XTU would disable Turbo Boost and require reboot." =>
                "XTU 方案包含关闭睿频，并要求重启。Performix 已拒绝提交，无需为此重启。",
            "XTU would disable Turbo Boost." =>
                "XTU 方案包含关闭睿频。Performix 已拒绝提交。",
            "XTU proposal requires reboot." =>
                "XTU 方案要求重启。Performix 只接受可实时应用的方案，本次未提交。",
            "XTU proposal failed: ReadOnlyControl" => "XTU 拒绝了涉及只读控制项的方案。",
            "XTU control inventory changed." => "XTU 在预览时改变了控制项列表，已停止提交。",
            "XTU proposal incomplete." => "XTU 未确认全部请求值，已停止提交。",
            _ when ex.Message.StartsWith("Unexpected XTU staged control: ", StringComparison.Ordinal) =>
                "XTU 待提交值与预期不一致，已停止提交。控制项 " + ex.Message.Split(' ')[^1],
            "Could not check other tuning apps." => "无法核对其他调校工具或 Intel 服务，未提交更改。",
            _ => ex.Message
        };
    }

    private async Task SerializedAsync(Func<Task> action)
    {
        await _gate.WaitAsync();
        try { if (!_closing && !_updating) await action(); }
        catch (Exception ex)
        {
            _verified = null;
            Report(Text("操作未通过验证。", "Operation unverified. ") + Explain(ex));
            ShellLog.Write("cpu-tuning", Status);
        }
        finally
        {
            _gate.Release();
            SyncRatioWatch();
        }
    }

    // Prevent the update script and its forced-exit timer from racing a restore.
    public bool TryBeginUpdate()
    {
        if (!_gate.Wait(0)) return false;
        try
        {
            if (_closing || _updating || _session.HasWork || _ratios.HasWork) return false;
            return _updating = true;
        }
        finally { _gate.Release(); }
    }

    public void CancelUpdate() => _updating = false;

    public async Task<string?> ShutdownAsync()
    {
        _closing = true;
        SyncRatioWatch();
        if (_vm != null) _vm.PropertyChanged -= Changed;
        await _gate.WaitAsync();
        try
        {
            if (_ratios.HasWork) await StopRatioCoreAsync(exiting: true);
            await _session.RestoreAsync();
            return null;
        }
        catch (Exception ex)
        {
            _verified = null;
            ShellLog.Write("cpu-tuning", "Restore failed: " + ex.Message);
            Report(Text("CPU 恢复未完成。", "CPU restore incomplete. ") + Explain(ex));
            return Status;
        }
        finally { _gate.Release(); }
    }

    public void CancelShutdown()
    {
        if (!_closing) return;
        _closing = false;
        if (_vm != null) _vm.PropertyChanged += Changed;
        SyncRatioWatch();
    }

    private static async Task<string> RunAsync(string command, string[] args,
        Func<string, string, Task>? prepare = null)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Performix.XtuBridge.exe"))
        {
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        start.ArgumentList.Add(command);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("XTU bridge unavailable.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var result = await CpuBridgeProtocol.ExchangeAsync(process.StandardOutput, process.StandardInput, prepare, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0) throw new InvalidOperationException("Intel XTU did not complete.");
            return result;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException(Text("XTU 超时，请重新读取参数确认状态。", "XTU timed out. Check current settings."));
        }
        finally
        {
            if (!process.HasExited)
            {
                // Close the pipe first. A helper waiting for approval will discard its proposal.
                try { process.StandardInput.Close(); } catch (IOException) { }
                using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await process.WaitForExitAsync(grace.Token); }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited) process.Kill();
                    using var termination = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await process.WaitForExitAsync(termination.Token);
                }
            }
        }
    }
}
