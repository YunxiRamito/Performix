using PreySense.Frontend.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Helpers;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public sealed class LightingFixAndHotkeyTests
{
    [TestMethod]
    public void BuildLedTimeoutPayload_PreservesBrightnessAndTimeoutBytes()
    {
        // PH317-55 APGeAction.SetFunction layout:
        //   bits 0..23  = 0x088402 (BK_Hotkey_Number=0x84, set=0x02, group=0x08)
        //   bits 32..39 = brightness percent (0..100)
        //   bits 40..47 = timeout seconds (0 = always on)
        ulong alwaysOnFullBright = WmiController.BuildLedTimeoutPayload(seconds: 0, brightnessPercent: 100);
        Assert.AreEqual(0x0000006400088402UL, alwaysOnFullBright);

        ulong timeout30At75 = WmiController.BuildLedTimeoutPayload(seconds: 30, brightnessPercent: 75);
        Assert.AreEqual(0x00001E4B00088402UL, timeout30At75);

        // Clamping out-of-range inputs must not corrupt neighboring bit fields.
        ulong clamped = WmiController.BuildLedTimeoutPayload(seconds: 500, brightnessPercent: 250);
        Assert.AreEqual(0x0000FF6400088402UL, clamped);

        ulong clampedLow = WmiController.BuildLedTimeoutPayload(seconds: -5, brightnessPercent: -20);
        Assert.AreEqual(0x0000000000088402UL, clampedLow);
    }

    [TestMethod]
    public void TryDecodeApgeBacklightBrightness_DecodesLivePh31755Response()
    {
        // Real PH317-55 APGeAction.GetFunction(0x088401) reply at 100% brightness, timeout=0.
        Assert.IsTrue(WmiController.TryDecodeApgeBacklightBrightness(0x0000006400080000UL, out int pct));
        Assert.AreEqual(100, pct);

        Assert.IsTrue(WmiController.TryDecodeApgeBacklightBrightness(0x00001E3200080000UL, out int pct50));
        Assert.AreEqual(50, pct50);

        // Non-zero low status byte indicates WMI error.
        Assert.IsFalse(WmiController.TryDecodeApgeBacklightBrightness(0x0000006400080001UL, out _));
        // Brightness > 100 is invalid.
        Assert.IsFalse(WmiController.TryDecodeApgeBacklightBrightness(0x000000C800080000UL, out _));
    }

    [TestMethod]
    public void DecodeLedTimeoutEnabled_ReadsTimeoutByteInsteadOfWholeWord()
    {
        // Brightness=100% with timeout=0 MUST decode as timeout disabled (false).
        Assert.IsFalse(WmiController.DecodeLedTimeoutEnabled(0x0000006400080000UL));
        // Brightness=100% with timeout=30s decodes as enabled (true).
        Assert.IsTrue(WmiController.DecodeLedTimeoutEnabled(0x00001E6400080000UL));
        // Error status byte -> false even if timeout bits are non-zero.
        Assert.IsFalse(WmiController.DecodeLedTimeoutEnabled(0x00001E6400080001UL));
    }

    [TestMethod]
    public void KeyboardHook_MatchesAcerPredatorFnF9AndFnF10_WithoutMatchingPlainFunctionKeys()
    {
        // Acer Predator PH317-55: Fn+F9 (scancode 0x43) = decrease (-1), Fn+F10 (scancode 0x44) = increase (+1)
        Assert.IsTrue(KeyboardHook.TryGetBrightnessDelta(vkCode: 0xFF, scanCode: 0x43, out int fnF9));
        Assert.AreEqual(-1, fnF9);

        Assert.IsTrue(KeyboardHook.TryGetBrightnessDelta(vkCode: 0xFF, scanCode: 0x44, out int fnF10));
        Assert.AreEqual(1, fnF10);

        Assert.IsTrue(KeyboardHook.TryGetBrightnessDelta(vkCode: 0x00, scanCode: 0x43, out int fnF9ZeroVk));
        Assert.AreEqual(-1, fnF9ZeroVk);

        Assert.IsTrue(KeyboardHook.TryGetBrightnessDelta(vkCode: 0x00, scanCode: 0x44, out int fnF10ZeroVk));
        Assert.AreEqual(1, fnF10ZeroVk);

        // Plain F9 (VK_F9=0x78) and F10 (VK_F10=0x79) MUST NOT be captured as brightness keys.
        Assert.IsFalse(KeyboardHook.TryGetBrightnessDelta(vkCode: 0x78, scanCode: 0x43, out _));
        Assert.IsFalse(KeyboardHook.TryGetBrightnessDelta(vkCode: 0x79, scanCode: 0x44, out _));

        // NumLock scancode (0x45) must NOT match brightness increase.
        Assert.IsFalse(KeyboardHook.TryGetBrightnessDelta(vkCode: 0xFF, scanCode: 0x45, out _));
    }

    [TestMethod]
    public void StepBrightnessLevel_StepsBy25PercentAcrossFiveDiscreteLevels()
    {
        Assert.AreEqual(75, MainViewModel.StepBrightnessLevel(100, -1));
        Assert.AreEqual(50, MainViewModel.StepBrightnessLevel(75, -1));
        Assert.AreEqual(25, MainViewModel.StepBrightnessLevel(50, -1));
        Assert.AreEqual(0, MainViewModel.StepBrightnessLevel(25, -1));
        Assert.AreEqual(0, MainViewModel.StepBrightnessLevel(0, -1));

        Assert.AreEqual(25, MainViewModel.StepBrightnessLevel(0, 1));
        Assert.AreEqual(50, MainViewModel.StepBrightnessLevel(25, 1));
        Assert.AreEqual(75, MainViewModel.StepBrightnessLevel(50, 1));
        Assert.AreEqual(100, MainViewModel.StepBrightnessLevel(75, 1));
        Assert.AreEqual(100, MainViewModel.StepBrightnessLevel(100, 1));

        // Multi-step coalescing clamps cleanly.
        Assert.AreEqual(0, MainViewModel.StepBrightnessLevel(50, -5));
        Assert.AreEqual(100, MainViewModel.StepBrightnessLevel(50, 5));
    }

    [TestMethod]
    public void TryValidateLightingEffectTag_ValidatesHardwareAndDynamicTags()
    {
        Assert.IsTrue(MainViewModel.TryValidateLightingEffectTag("hw:0", out string hw0));
        Assert.AreEqual("HW:0", hw0);

        Assert.IsTrue(MainViewModel.TryValidateLightingEffectTag("HW:7", out string hw7));
        Assert.AreEqual("HW:7", hw7);

        Assert.IsTrue(MainViewModel.TryValidateLightingEffectTag("dyn:auroradrift", out string dyn));
        Assert.AreEqual("DYN:AuroraDrift", dyn);

        Assert.IsFalse(MainViewModel.TryValidateLightingEffectTag("HW:8", out _));
        Assert.IsFalse(MainViewModel.TryValidateLightingEffectTag("HW:-1", out _));
        Assert.IsFalse(MainViewModel.TryValidateLightingEffectTag("DYN:None", out _));
        Assert.IsFalse(MainViewModel.TryValidateLightingEffectTag("DYN:CpuHeatmap", out _));
        Assert.IsFalse(MainViewModel.TryValidateLightingEffectTag("DYN:NonExistent", out _));
        Assert.IsFalse(MainViewModel.TryValidateLightingEffectTag("", out _));
    }

    [TestMethod]
    public void CpuSchedulingBuildApplyArguments_ClearsProcFreqMaxWhenZero()
    {
        var uncapped = CpuScheduling.CpuScheduleValues.Default(100, 1, 0, 100, 100, maxFrequencyMhz: 0);
        var args = CpuScheduling.BuildApplyArguments(uncapped, ac: true).ToArray();

        Assert.HasCount(7, args);
        CollectionAssert.AreEqual(new[] { "/setacvalueindex", "SCHEME_CURRENT", "SUB_PROCESSOR",
            CpuScheduling.MaxProcessorFrequency.Guid.ToString(), "0" }, args[^2]);
        CollectionAssert.AreEqual(new[] { "/setactive", "SCHEME_CURRENT" }, args[^1]);
    }
}
