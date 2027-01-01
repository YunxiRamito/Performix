using Microsoft.UI.Dispatching;
using PreySense.Core.Configuration;
using PreySense.Core.Diagnostics;
using PreySense.Core.Hardware;
using PreySense.Core.Mcp;
using PreySense.Core.Services;
using PreySense.Frontend.Services;

namespace Predex.WinUI.Services;

internal sealed partial class CpuTuningService
{
    private readonly TurboRatioJournal _ratioJournal;
    private readonly PerformanceRatioSession _ratios;
    private readonly RatioSupplyWatch _supply = new();
    private DispatcherQueueTimer? _supplyTimer;
    private static readonly Lazy<bool> ValidatedLaptop = new(() =>
    {
        try { return PawnIntelSession.IsValidatedLaptop(); }
        catch { return false; }
    });

    public bool RatioArmed => _ratios.Armed;
    public int? ActiveRatio => _ratios.ActiveRatio;
    public bool HasXtuWork => _session.HasWork;
    public bool CanOfferRatio => _vm?.HardwareService is ProductionHardwareService && ValidatedLaptop.Value;

    private static string PriorRatioWarning() =>
        Text("上次倍频操作未确认完成。请读取硬件倍频表并核对配置目录中的 ratio-recovery.json。本次启动没有写入。",
             "A previous ratio change was not confirmed. Read the hardware table and check ratio-recovery.json. Startup made no changes.");

    private static string ExternalRatioWarning() =>
        Text("检测到外部倍频变更，已保留当前值并停用独立倍频。",
             "The ratios changed externally. Current values were preserved and ratio tuning was stopped.");

    private void SyncRatioWatch()
    {
        if (_closing || !_ratios.HasWork)
        {
            _supplyTimer?.Stop();
            if (!_ratios.HasWork) _supply.Confirm(true);
            return;
        }
        if (_ui == null) return;
        if (_supplyTimer == null)
        {
            _supplyTimer = _ui.CreateTimer();
            _supplyTimer.Interval = TimeSpan.FromSeconds(2);
            _supplyTimer.IsRepeating = true;
            _supplyTimer.Tick += CheckRatioSupply;
        }
        if (!_supplyTimer.IsRunning) _supplyTimer.Start();
    }

    private async void CheckRatioSupply(DispatcherQueueTimer sender, object args)
    {
        // Sample only Windows power status. No steady-state MSR or Acer polling.
        if (_closing || _gate.CurrentCount == 0 || !_ratios.HasWork) return;
        if (_supply.ShouldCheck(McpPowerSource.Read().IsAcConnected))
            await SerializedAsync(FollowPerformanceAsync);
    }

    public Task EnableRatioAsync() => SerializedAsync(async () =>
    {
        if (!CanOfferRatio || _ratios.HasWork || HasXtuWork)
            throw new InvalidOperationException(Text("当前无法接管倍频，请先停用其他 CPU 调校。",
                "Stop other CPU tuning before enabling ratio control."));
        if (_ratioJournal.Exists) throw new InvalidOperationException(PriorRatioWarning());
        if (_journal.HasPrevious)
            throw new InvalidOperationException(Text("请先核对上次 XTU 恢复记录。", "Check the previous XTU recovery record first."));
        _verified = null;
        Report(Text("正在检查供电、性能档和倍频表…", "Checking power, Performance mode and ratios…"));
        if (await CurrentAcModeAsync() != 4)
            throw new InvalidOperationException(Text("请接通电源并选择性能档。", "Select Performance on AC power."));

        // This is a read-only idle check. Nothing is proposed to, or written by, XTU.
        await RunAsync("--read-idle", []);
        if (_closing) return;
        if (await CurrentAcModeAsync() != 4)
            throw new InvalidOperationException(Text("供电或档位已变更，本次未应用。", "Power or mode changed. No settings were applied."));
        try
        {
            await Task.Run(_ratios.Enable);
            if (_closing) return; // ShutdownAsync waits for the gate and handles the 42x cap.
            var preset = ForMode(4) with { Ratio = 44 };
            ConfigurationService.Instance.Update(c =>
                (c.Tuning.IntelCpuPresets ??= new())[CpuTuningPreset.Key(4)] = preset);
            _lastApplyIssue.Remove(4);
            await FollowPerformanceAsync();
        }
        catch
        {
            if (_ratios.Armed) await StopRatioCoreAsync();
            throw;
        }
    });

    private async Task FollowPerformanceAsync()
    {
        if (!_ratios.HasWork || _closing) return;
        // Use the power supply itself, not a stale AC preference. On battery the
        // Acer mode may still say Turbo or the service may already be asleep.
        bool? ac = McpPowerSource.Read().IsAcConnected;
        if (ac == null)
            throw new InvalidOperationException(Text("暂时无法确认供电状态。", "Power source unavailable."));
        if (!_ratios.Armed)
        {
            if (ac.Value) { _supply.Confirm(true); return; }
            if (!_supply.OnAc) return;
        }
        // A missed Acer plug event may leave the VM's AC flag stale. Still
        // require the live power source, live mode and selected mode to agree.
        byte? mode = ac.Value ? await CurrentAcModeAsync(requireVmPower: false) : null;
        if (_closing) return;
        if (ac.Value) ac = McpPowerSource.Read().IsAcConnected;
        if (ac == null)
            throw new InvalidOperationException(Text("暂时无法确认供电状态。", "Power source unavailable."));
        _supply.Confirm(ac.Value);
        if (!ac.Value) await Task.Run(_ratios.OnBattery);
        else
        {
            var profile = mode switch { 4 => RatioProfile.Performance, 5 => RatioProfile.Turbo, _ => RatioProfile.OtherAc };
            await Task.Run(() => _ratios.Reconcile(profile));
        }
        if (_ratios.ExternalChange) { Report(ExternalRatioWarning()); return; }
        if (!ac.Value && !_ratios.HasWork)
        {
            Report(Text("电池供电，已核对 42× 上限。自动调校已停用。", "On battery. 42× verified and automatic tuning stopped."));
            return;
        }
        if (ActiveRatio is int value)
        {
            string source = !ac.Value ? Text("电池供电", "Battery") : mode switch
            {
                4 => Text("接电 · 性能档", "AC · Performance"),
                5 => Text("接电 · 狂暴档", "AC · Beast"),
                _ => Text("接电 · 启用前的倍频表", "AC · Original table")
            };
            Report(source + Text($" · 1–8 核均已读回 {value}×。", $" · Verified {value}× for 1–8 active cores."));
        }
    }

    public Task StopRatioAsync() => SerializedAsync(() => StopRatioCoreAsync());

    private async Task StopRatioCoreAsync(bool exiting = false)
    {
        if (!_ratios.HasWork) return;
        bool low = exiting || McpPowerSource.Read().IsAcConnected != true;
        if (low) await Task.Run(_ratios.Exit);
        else await Task.Run(_ratios.Disable);
        if (_ratios.ExternalChange) { Report(ExternalRatioWarning()); return; }
        Report(low
            ? Text("独立倍频已停用，上限已核对为 42×。", "Ratio tuning stopped. The 42× limit was verified.")
            : Text("独立倍频已停用，已核对最终倍频表。", "Ratio tuning stopped. The final table was verified."));
    }

    private string CheckRatioRead(CpuMsrReading reading)
    {
        if (!_ratios.Armed || reading.RawTurboTable() is not ulong table) return "";
        _ratios.Verify(table);
        return _ratios.ExternalChange ? ExternalRatioWarning() + "\n" : "";
    }
}
