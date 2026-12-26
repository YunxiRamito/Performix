using System.Reflection;
using System.Runtime.CompilerServices;
using PreySense.Frontend.ViewModels;

namespace PreySense.Tests;

[TestClass]
public class ObservableBindingTests
{
    // Exercise the same generated properties linked by the WinUI and WPF projects.
    // Do not run the constructor's hardware discovery during notification tests.
    private static MainViewModel Create() =>
        (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));

    [TestMethod]
    public void ServiceToggle_NotifiesSwitchAndInverseOncePerTransition()
    {
        var vm = Create();
        var changes = new List<string?>();
        vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        vm.IsAcerServicesDebloated = true;
        vm.IsAcerServicesDebloated = true;

        Assert.IsFalse(vm.IsAcerServicesEnabled);
        CollectionAssert.AreEquivalent(new[]
        {
            nameof(vm.IsAcerServicesDebloated), nameof(vm.IsAcerServicesEnabled)
        }, changes);
    }

    [TestMethod]
    public void KeyboardTimeout_PreservesChangeCallbackAndDependentLabel()
    {
        var vm = Create();
        typeof(MainViewModel).GetField("_isLoadingLighting", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, true); // suppress writes while hydrating editor values
        var changes = new List<string?>();
        vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        vm.KbdTimeoutSeconds = 60;
        vm.KbdTimeoutSeconds = 60;

        Assert.IsTrue(vm.IsKbdBacklightTimeoutEnabled);
        Assert.AreEqual("60s", vm.KbdTimeoutDisplay);
        CollectionAssert.AreEquivalent(new[]
        {
            nameof(vm.KbdTimeoutSeconds), nameof(vm.KbdTimeoutDisplay), nameof(vm.IsKbdBacklightTimeoutEnabled)
        }, changes);
    }

    [TestMethod]
    public void TelemetryLabel_RepeatedReadingDoesNotInvalidateBinding()
    {
        var vm = Create();
        var changes = new List<string?>();
        vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        vm.CpuTemperatureText = "65°C";
        vm.CpuTemperatureText = "65°C";
        vm.CpuTemperatureText = "N/A";

        CollectionAssert.AreEqual(new[]
        {
            nameof(vm.CpuTemperatureText), nameof(vm.CpuTemperatureText)
        }, changes);
    }
}
