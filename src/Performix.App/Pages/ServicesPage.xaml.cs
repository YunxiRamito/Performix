using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Predex.WinUI.Services;
using PreySense.Frontend.Services;
using PreySense.Frontend.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace Predex.WinUI.Pages
{
    public sealed record DeviceServiceRow(string Purpose, string Name, string DisplayName, string State, Visibility Divider);

    public sealed partial class ServicesPage : Page, IPredexPage
    {
        private readonly DispatcherQueue _dispatcher;
        private readonly PropertyChangedSubscription _vmSubscription = new();
        private readonly OemIdentity _identity = OemBrandProbe.Detect();
        private MainViewModel? _vm;
        private OemServiceScan _scan = new([], false);
        private bool _reading = true;
        private bool _switching;
        private int _scanRevision;

        public ServicesPage()
        {
            InitializeComponent();
            _dispatcher = DispatcherQueue;
            PanelTransitions.Attach(ChkAcerServices, StatusCard, MissingServices);
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            Loc.TrackPage(this, OnLanguageChanged);
        }

        public MainViewModel? Vm
        {
            get => _vm;
            set
            {
                if (ReferenceEquals(_vm, value)) return;
                _vmSubscription.Detach();
                _vm = value;
                if (value is null)
                {
                    Bindings.StopTracking();
                    return;
                }
                if (IsLoaded) _vmSubscription.Attach(value, OnVmPropertyChanged);
                Bindings.Update();
            }
        }

        public OemBrand Brand => _identity.Brand;
        public string RowLabel => ServicesTitle.For(_identity);
        private bool PendingRestore => Vm?.IsAcerServicesDebloated == true;
        private bool HasAction => _identity.CanManageServices &&
            (PendingRestore || _scan.PausePlan.Count > 0);
        public bool CanManage => HasAction && CanRefresh && Vm?.ToggleAcerServicesDebloaterCommand.CanExecute(null) == true;
        public bool CanRefresh => _identity.IsIdentified && !_reading && !_switching;
        public Visibility SwitchVisibility => Show(HasAction);
        public Visibility ProtectionVisibility => Show(_identity.CanManageServices);
        public Visibility ListVisibility => Show(_identity.IsIdentified);
        public string ActionLabel => HasAction ? Loc.T("Use original service settings") : RowLabel;
        public string ConsequenceText => Loc.T("Turning this off pauses managed services. PredatorSense, hotkeys and some fan controls may stop working.");
        public string RestoreText => Loc.T("Turn this on to restore saved startup settings and restart previously running services.");
        public string ProtectionText => Loc.T("Performix leaves the protected PSSvc service unchanged.");
        public string ActionHint => PendingRestore ? RestoreText : ConsequenceText;
        public Visibility ConsequenceVisibility => Show(HasAction && !PendingRestore);
        public Visibility StoppedVisibility => Show(HasAction && PendingRestore);

        public string BlockedReason
        {
            get
            {
                if (!_identity.IsIdentified) return Loc.T("The computer manufacturer could not be identified. Service controls are unavailable.");
                if (!_identity.CanManageServices) return LocalizationService.Format("You can view {0} services here. Changes are unavailable.", _identity.BrandName!);
                if (HasAction && Vm?.IsAcerServicePreview == true)
                    return Loc.T("Preview mode can only read the service status on this computer.");
                if (Vm?.HasLegacyAcerServiceState == true)
                    return Loc.T("No original settings were saved by the earlier version. Those changes cannot be restored automatically.");
                if (HasAction) return string.Empty;
                if (_reading) return Loc.T("Checking services…");
                if (!_scan.Complete || _scan.UnknownCount > 0)
                    return Loc.T("Some services could not be checked. Refresh to try again.");
                return Loc.T("No services are available to pause.");
            }
        }

        public Visibility BlockedVisibility => Show(BlockedReason.Length > 0);
        public Visibility DangerVisibility => Show(_identity.CanManageServices && Vm?.AcerServiceError != null);
        public string ErrorText => (Loc.T("Some service settings could not be applied.") + " " + Vm?.AcerServiceError).TrimEnd();
        public string ServiceCountText
        {
            get
            {
                if (_reading) return Loc.T("Checking services…");
                if (!_scan.Complete) return Loc.T("Incomplete list");
                return _scan.UnknownCount > 0
                    ? LocalizationService.Format("{0} verified · {1} unknown", _scan.InstalledCount, _scan.UnknownCount)
                    : LocalizationService.Format("{0} installed · {1} running", _scan.InstalledCount, _scan.RunningCount);
            }
        }

        public string EmptyText
        {
            get
            {
                if (_reading) return Loc.T("Checking services…");
                if (!_scan.Complete) return Loc.T("Some services could not be checked. Refresh to try again.");
                return Loc.T("No installed services were found in this list.");
            }
        }

        public Visibility EntriesVisibility => Show(_scan.Visible.Count > 0);
        public Visibility EmptyVisibility => Show(_scan.ConfirmedEmpty || !_scan.Complete);
        public Visibility MissingVisibility => Show(_scan.Missing.Count > 0);
        public string MissingTitle => LocalizationService.Format("Not installed ({0})", _scan.Missing.Count);
        private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            _vmSubscription.Attach(_vm, OnVmPropertyChanged);
            await ReloadServicesAsync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _vmSubscription.Detach();
            _scanRevision++;
        }

        private void OnLanguageChanged(object? sender, EventArgs e) => RenderServices();

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(MainViewModel.IsAcerServicesDebloated) or
                nameof(MainViewModel.HasLegacyAcerServiceState) or nameof(MainViewModel.AcerServiceError) or
                nameof(MainViewModel.IsBusy))) return;
            _dispatcher.TryEnqueue(() =>
            {
                if (IsLoaded && !_switching && ReferenceEquals(sender, Vm)) Bindings.Update();
            });
        }

        private void Sections_SizeChanged(object sender, SizeChangedEventArgs args)
        {
            if (!IsLoaded || args.PreviousSize.Height == 0 || args.NewSize.Height == args.PreviousSize.Height) return;
            _dispatcher.TryEnqueue(() =>
            {
                if (IsLoaded) App.CurrentShell?.RefitCurrentPageHeight();
            });
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (CanRefresh) await ReloadServicesAsync();
        }

        private async Task ReloadServicesAsync()
        {
            int revision = ++_scanRevision;
            _reading = true;
            Bindings.Update();
            var brand = _identity.Brand;
            OemServiceScan scan;
            try
            {
                scan = await Task.Run(() => OemBrandProbe.ListServices(brand));
            }
            catch (Exception ex)
            {
                ShellLog.Write("services", $"service scan failed: {ex.GetType().Name}: {ex.Message}");
                scan = new([], false);
            }
            if (!IsLoaded || revision != _scanRevision) return;
            _scan = scan;
            _reading = false;
            RenderServices();
        }

        private void RenderServices()
        {
            Bindings.Update();
            PnlServices.ItemsSource = _scan.Visible.Select(MakeRow).ToArray();
            MissingRows.ItemsSource = _scan.Missing.Select(MakeRow).ToArray();
        }

        private DeviceServiceRow MakeRow(OemServiceEntry entry, int index)
        {
            string name = entry.Name;
            if (_identity.CanManageServices && !entry.Managed)
                name = LocalizationService.Format("{0} · Read-only", name);
            string state = entry.State switch
            {
                OemServiceState.Running => Loc.T("Running"),
                OemServiceState.Disabled => Loc.T("Disabled"),
                OemServiceState.NotRunning => Loc.T("Not running"),
                OemServiceState.NotInstalled => Loc.T("Not installed"),
                _ => Loc.T("Status unknown")
            };
            return new(Purpose(entry), name, entry.DisplayName, state, Show(index > 0));
        }

        private static string Purpose(OemServiceEntry entry) =>
            OemBrandCatalog.ServicePurpose(entry.Name) is { } known ? Loc.T(known) :
            !string.IsNullOrWhiteSpace(entry.DisplayName) && !entry.Name.Equals(entry.DisplayName, StringComparison.OrdinalIgnoreCase)
                ? entry.DisplayName
                : Loc.T("Unknown purpose");

        private async void AcerServices_Toggled(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleSwitch toggle || Vm is not { } vm) return;
            ServicesToggleAction action = ServicesToggleGuard.Classify(toggle.IsOn, vm.IsAcerServicesEnabled, CanManage);
            if (action == ServicesToggleAction.Ignore)
            {
                if (toggle.IsOn != vm.IsAcerServicesEnabled) toggle.IsOn = vm.IsAcerServicesEnabled;
                return;
            }

            // The dialog and the backend receive the same allowlist snapshot. A service
            // discovered after confirmation must never be silently added to the operation.
            var plan = _scan.PausePlan;
            if (action == ServicesToggleAction.ConfirmThenApply &&
                (plan.Count == 0 || !ServicesToggleGuard.MayProceed(await ConfirmStopServicesAsync(plan))))
            {
                toggle.IsOn = vm.IsAcerServicesEnabled;
                return;
            }
            if (!IsLoaded || !ReferenceEquals(Vm, vm)) return;
            if (ServicesToggleGuard.Classify(toggle.IsOn, vm.IsAcerServicesEnabled, CanManage) != action)
            {
                toggle.IsOn = vm.IsAcerServicesEnabled;
                return;
            }

            _switching = true;
            ChkAcerServices.IsEnabled = false;
            try
            {
                await vm.ToggleAcerServicesDebloaterCommand.ExecuteAsync(plan.Select(entry => entry.Name).ToArray());
            }
            finally
            {
                _switching = false;
                if (IsLoaded && ReferenceEquals(Vm, vm))
                {
                    toggle.IsOn = vm.IsAcerServicesEnabled;
                    await ReloadServicesAsync();
                }
            }
        }

        private async Task<bool> ConfirmStopServicesAsync(IReadOnlyList<OemServiceEntry> plan)
        {
            var body = new StackPanel { Spacing = 10, MaxWidth = 320 };
            body.Children.Add(new TextBlock
            {
                Text = Loc.T("Performix will save the current settings, then stop and disable only the services listed below."),
                Style = (Style)Resources["ServiceLabel"]
            });
            body.Children.Add(new ScrollViewer
            {
                MaxHeight = 140,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new TextBlock
                {
                    Text = string.Join(Environment.NewLine, plan.Select(entry => $"{Purpose(entry)} · {entry.Name}")),
                    Style = (Style)Resources["ServiceNote"]
                }
            });
            body.Children.Add(new TextBlock { Text = ConsequenceText, Style = (Style)Resources["ServiceNote"] });
            body.Children.Add(new TextBlock { Text = ProtectionText, Style = (Style)Resources["ServiceNote"] });
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = Loc.T("Pause Acer services?"),
                Content = body,
                PrimaryButtonText = Loc.T("Stop and disable"),
                CloseButtonText = Loc.T("Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (Application.Current?.Resources.TryGetValue("DangerPrimaryButtonStyle", out object? style) == true &&
                style is Style danger) dialog.PrimaryButtonStyle = danger;
            try
            {
                return await dialog.ShowAsync() == ContentDialogResult.Primary;
            }
            catch (Exception ex)
            {
                ShellLog.Write("services", $"confirm stop OEM services failed: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

    }
}
