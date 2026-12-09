// Appearance controller for the WinUI shell (theme page, UPDATE-DESIGN.md §3).
//
// One shared state for the whole process — the reference implementation's lesson
// (§3.1.2: "设置窗改一次，托盘菜单、更新浮窗、通知窗全部跟着改，不要各存一份"). It owns:
//
//   1. theme        Dark / Light / Follow system   → root.RequestedTheme + design-token brushes
//   2. window style Windows 11 / Windows 10        → CornerRadiusHelper (DWM + radius tokens)
//   3. material     Mica / Acrylic / Solid         → Window.SystemBackdrop (+ solid fallback)
//   4. accent       Follow Windows / #3B82F6 /自定义 → AccentFillColorDefaultBrush family
//
// Every setter applies immediately, writes one shell.log line, and persists to
// %LOCALAPPDATA%\Predex\appearance.json (preysense.json is a red line: its General.Theme /
// LightTheme fields are reused for Dark/Light, but "follow system", window style, material
// and accent have no Core field and must not grow one from this stage).
//
// Theme reaches the XAML through two paths on purpose:
//   • RequestedTheme drives every Fluent control and every {ThemeResource} (cards, dialogs,
//     combos, title bar text of controls).
//   • The app's own design tokens are StaticResource SolidColorBrush instances
//     (TextPrimaryBrush, SectionBgBrush, …). A StaticResource never re-resolves,
//     so the brush *instances* are recoloured: every page that resolved the resource keeps
//     the same object and repaints with it. That is why the light theme also flips the
//     hand-written dark palette instead of only Fluent's.

using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PreySense.Core.Configuration;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Predex.WinUI.Services
{
    internal enum AppearanceTheme
    {
        System,
        Dark,
        Light,
    }

    internal enum AppearanceMaterial
    {
        Mica,
        Acrylic,
        Solid,
    }

    internal enum AccentMode
    {
        System,
        Fixed,
        Custom,
    }

    internal static class AppearanceService
    {
        private sealed class Registration
        {
            public required Window Window { get; init; }
            public required FrameworkElement Root { get; init; }
        }

        private sealed class PersistedAppearance
        {
            public string? Theme { get; set; }
            public string? Material { get; set; }
            public string? WindowStyle { get; set; }
            public string? AccentMode { get; set; }
            public string? AccentColor { get; set; }
            // The Personalisation → Interface switches (four panel rows + the four status-bar
            // fields) are NOT a member of this class on purpose: UiPanelState.cs owns the
            // "UiPanels" member and reads/writes it inside the same file, so the flags have
            // exactly one serialization path (the one the tests link). System.Text.Json ignores
            // the member here when it deserializes the file.
        }

        private static readonly Color DefaultAccent = Color.FromArgb(0xFF, 0x3B, 0x82, 0xF6);
        private static readonly object Gate = new();
        private static readonly List<Registration> Windows = new();

        private static bool _initialized;
        private static AccessibilitySettings? _accessibility;

        public static AppearanceTheme Theme { get; private set; } = AppearanceTheme.Dark;
        public static AppearanceMaterial Material { get; private set; } = AppearanceMaterial.Mica;
        public static WindowStyleKind WindowStyle { get; private set; } = WindowStyleKind.Windows11;
        public static AccentMode AccentMode { get; private set; } = AccentMode.Fixed;
        public static Color AccentColor { get; private set; } = DefaultAccent;

        /// <summary>
        /// Visibility of the hideable rows of the expanded home panel and of the status bar's
        /// fields (Personalisation → Interface). Held here rather than in a new store:
        /// appearance.json is already the file that owns "how the shell looks", and preysense.json
        /// is the Core config this stage must not grow a schema for.
        /// </summary>
        public static UiPanelVisibility UiPanels { get; private set; } = new();

        /// <summary>
        /// True when %LOCALAPPDATA%\Predex\appearance.json existed at startup. It outranks the
        /// legacy preysense.json fields, so a user who picked "follow system" is not reset to
        /// dark on the next launch.
        /// </summary>
        public static bool HasPersistedState { get; private set; }

        /// <summary>Raised after a theme change so tray menu colours etc. can follow.</summary>
        public static event EventHandler? ThemeChanged;

        /// <summary>
        /// Raised after the accent colour changed — including the live drag of the custom-colour
        /// picker, which calls SetAccent with persist:false on every pointer move. Subscribers that
        /// paint with the accent (the title-bar brand mark in Shell\AccentGlyphBrush.cs) must not
        /// poll for it: the point of this event is that the change is visible without a restart.
        /// </summary>
        public static event EventHandler? AccentChanged;

        /// <summary>
        /// Raised after one of the Interface switches (a panel row or a status-bar field)
        /// changed. HomePage is the only listener: it is the page that owns the rows and the
        /// status-bar fields, and it is rebuilt after every hide-to-tray cycle, so it re-reads
        /// <see cref="UiPanels"/> on load anyway.
        /// </summary>
        public static event EventHandler? UiPanelsChanged;

        // ── Derived values ───────────────────────────────────────────────────────
        public static bool IsLightTheme =>
            Theme switch
            {
                AppearanceTheme.Light => true,
                AppearanceTheme.Dark => false,
                _ => SystemPrefersLight(),
            };

        public static bool IsMicaSupported() => IsMaterialSupported(AppearanceMaterial.Mica);

        public static bool IsMaterialSupported(AppearanceMaterial material)
        {
            try
            {
                return material switch
                {
                    AppearanceMaterial.Mica => MicaController.IsSupported(),
                    AppearanceMaterial.Acrylic => DesktopAcrylicController.IsSupported(),
                    _ => true,
                };
            }
            catch
            {
                return false;
            }
        }

        private static bool SystemPrefersLight()
        {
            try
            {
                // Same test as the reference: the OS background colour's red channel.
                return new UISettings().GetColorValue(UIColorType.Background).R >= 128;
            }
            catch { return false; }
        }

        // ── Startup ──────────────────────────────────────────────────────────────
        /// <summary>
        /// Loads the persisted appearance and writes the design tokens once. Called from
        /// ThemeManager.LoadAndApply (MainViewModel constructor) and/or the first Register.
        /// </summary>
        public static void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;

            WindowStyle = CornerRadiusHelper.DetectDefaultStyle();
            Theme = AppearanceTheme.Dark;
            Material = AppearanceMaterial.Mica;
            AccentMode = AccentMode.Fixed;
            AccentColor = DefaultAccent;

            LoadPersisted();

            // A material the OS cannot draw must not be the active choice.
            if (Material != AppearanceMaterial.Solid && !IsMaterialSupported(Material))
                Material = AppearanceMaterial.Solid;

            ApplyThemeTokens();
            CornerRadiusHelper.ApplyApplicationResources(WindowStyle);
            ApplyAccentBrushes();

            if (ShellLog.Enabled)
            {
                ShellLog.Write("appearance",
                    $"init theme={Theme} material={Material} style={WindowStyle} accent={AccentMode} " +
                    $"color=#{ToHex(AccentColor)} mica={IsMaterialSupported(AppearanceMaterial.Mica)} " +
                    $"acrylic={IsMaterialSupported(AppearanceMaterial.Acrylic)} light={IsLightTheme}");
            }
        }

        /// <summary>
        /// Registers a window root with the shared appearance. The shell calls it once, right
        /// after InitializeComponent (the root has to exist before RequestedTheme can be set).
        /// </summary>
        public static void Register(Window window, FrameworkElement root)
        {
            EnsureInitialized();

            Registration added;
            lock (Gate)
            {
                foreach (Registration existing in Windows)
                {
                    if (ReferenceEquals(existing.Window, window)) return;
                }
                added = new Registration { Window = window, Root = root };
                Windows.Add(added);
            }

            // Follow-system mode has to react to an OS light/dark switch while the app runs.
            root.ActualThemeChanged += (_, _) =>
            {
                if (Theme == AppearanceTheme.System) ApplyThemeTokens();
            };

            // EnsureInitialized() / SetTheme() already updated the shared StaticResource token
            // brushes, so registration only applies RequestedTheme and SystemBackdrop to this
            // window (both idempotent — an already-matching MicaBackdrop from XAML is kept).
            ApplyRequestedTheme(added);
            ApplyMaterial(added);
        }

        // ── Setters (the theme page calls these; each one is immediate + logged) ──
        /// <summary>
        /// First-run only: derive the theme from the two fields preysense.json already has.
        /// Once appearance.json exists it owns the state, so this is a no-op.
        /// </summary>
        public static void LoadConfigThemeIfNeeded()
        {
            if (HasPersistedState) return;
            try
            {
                GeneralConfig general = PreySense.Core.Configuration.ConfigurationService.Instance
                    .GetSnapshot().General;
                AppearanceTheme theme = general.Theme switch
                {
                    PreySense.Core.Configuration.ApplicationTheme.Light => AppearanceTheme.Light,
                    PreySense.Core.Configuration.ApplicationTheme.Dark => AppearanceTheme.Dark,
                    _ => general.LightTheme ? AppearanceTheme.Light : AppearanceTheme.Dark,
                };
                if (theme == Theme) return;
                Theme = theme;
                ApplyThemeTokens();
                ShellLog.Write("appearance",
                    $"theme from preysense.json: {theme} (Theme={general.Theme?.ToString() ?? "null"}, LightTheme={general.LightTheme})");
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"config theme read failed: {ex.Message}");
            }
        }

        public static void SetTheme(AppearanceTheme theme, bool persist = true)
        {
            EnsureInitialized();
            Theme = theme;
            ApplyAll();
            ShellLog.Write("appearance",
                $"theme={theme} requested={RequestedThemeName()} effectiveLight={IsLightTheme} (immediate, no apply button)");
            PersistCoreTheme(theme);
            RaiseThemeChanged();
            if (persist) Persist();
        }

        public static void SetMaterial(AppearanceMaterial material, bool persist = true)
        {
            EnsureInitialized();
            if (material != AppearanceMaterial.Solid && !IsMaterialSupported(material))
            {
                ShellLog.Write("appearance",
                    $"material={material} requested but not supported on this system → solid");
                material = AppearanceMaterial.Solid;
            }
            Material = material;
            ApplyMaterial();
            ShellLog.Write("appearance",
                $"material={material} backdrop={BackdropName()} solidFallback={Material == AppearanceMaterial.Solid} (immediate)");
            if (persist) Persist();
        }

        public static void SetWindowStyle(WindowStyleKind style, bool persist = true)
        {
            EnsureInitialized();
            WindowStyle = style;
            CornerRadiusHelper.ApplyApplicationResources(style);
            foreach (Registration registration in Snapshot())
            {
                CornerRadiusHelper.ApplyWindowFrame(HwndOf(registration.Window), style);
                CornerRadiusHelper.RefreshControlCorners(registration.Root, style);
            }
            ShellLog.Write("appearance",
                $"window style={style} controlRadius={CornerRadiusHelper.ControlToken(style)} " +
                $"overlayRadius={CornerRadiusHelper.OverlayToken(style)} dwm={CornerRadiusHelper.CornerPreference(style)} (immediate)");
            if (persist) Persist();
        }

        public static void SetAccent(AccentMode mode, Color color, bool persist = true)
        {
            EnsureInitialized();
            AccentMode = mode;
            AccentColor = mode switch
            {
                AccentMode.System => ReadSystemAccent(),
                AccentMode.Fixed => DefaultAccent,
                _ => color,
            };
            ApplyAccentBrushes();
            ShellLog.Write("appearance",
                $"accent mode={mode} color=#{ToHex(AccentColor)} " +
                $"AccentFillColorDefaultBrush/ToggleSwitchFillOn/SliderTrackValueFill updated (immediate)");
            RaiseAccentChanged();
            if (persist) Persist();
        }

        // ── Interface switches (Personalisation → Interface) ─────────────────────
        /// <summary>
        /// Is this home-panel row (or status-bar field) currently visible / selected?
        /// </summary>
        public static bool IsUiPanelVisible(UiPanel panel)
        {
            EnsureInitialized();
            return UiPanels.Get(panel);
        }

        /// <summary>
        /// Hides / shows one home-panel row, or turns one status-bar field on / off. Applied
        /// immediately (HomePage listens), logged, and persisted into the same appearance.json —
        /// no new file, no Core schema change.
        /// </summary>
        public static void SetUiPanel(UiPanel panel, bool visible)
        {
            EnsureInitialized();
            if (UiPanels.Get(panel) == visible) return;

            UiPanels.Set(panel, visible);
            ShellLog.Write("appearance", $"ui panel {panel}={visible} (immediate, persisted)");
            Persist();
            UiPanelsChanged?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>Every row back on and every status-bar field back to its default.</summary>
        public static void ShowAllUiPanels()
        {
            EnsureInitialized();
            if (UiPanels.AllVisible && UiPanels.StatusBarTemperature && UiPanels.StatusBarUsage
                && UiPanels.StatusBarFrequency && UiPanels.StatusBarFan) return;

            UiPanels = new UiPanelVisibility();
            ShellLog.Write("appearance", "ui panels reset to all visible");
            Persist();
            UiPanelsChanged?.Invoke(null, EventArgs.Empty);
        }

        // ── Apply paths ──────────────────────────────────────────────────────────
        public static void ApplyAll()
        {
            foreach (Registration registration in Snapshot())
            {
                ApplyRequestedTheme(registration);
                ApplyMaterial(registration);
            }
            ApplyThemeTokens();
        }

        private static void ApplyRequestedTheme(Registration registration)
        {
            try
            {
                ElementTheme target = Theme switch
                {
                    AppearanceTheme.Light => ElementTheme.Light,
                    AppearanceTheme.Dark => ElementTheme.Dark,
                    _ => ElementTheme.Default,
                };
                if (registration.Root.RequestedTheme != target)
                    registration.Root.RequestedTheme = target;
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"RequestedTheme failed: {ex.Message}");
            }
        }

        private static void ApplyMaterial()
        {
            foreach (Registration registration in Snapshot()) ApplyMaterial(registration);
        }

        private static void ApplyMaterial(Registration registration)
        {
            AppearanceMaterial material = Material;
            if (material != AppearanceMaterial.Solid && !IsMaterialSupported(material))
                material = AppearanceMaterial.Solid;

            try
            {
                switch (material)
                {
                    case AppearanceMaterial.Mica:
                        if (registration.Window.SystemBackdrop is not MicaBackdrop { Kind: MicaKind.BaseAlt })
                        {
                            registration.Window.SystemBackdrop = new MicaBackdrop
                            {
                                Kind = MicaKind.BaseAlt,
                            };
                        }
                        SetSurface(registration.Root, transparent: true);
                        break;
                    case AppearanceMaterial.Acrylic:
                        if (registration.Window.SystemBackdrop is not DesktopAcrylicBackdrop)
                        {
                            registration.Window.SystemBackdrop = new DesktopAcrylicBackdrop();
                        }
                        SetSurface(registration.Root, transparent: true);
                        break;
                    default:
                        if (registration.Window.SystemBackdrop is not null)
                            registration.Window.SystemBackdrop = null;
                        SetSurface(registration.Root, transparent: false);
                        break;
                }
            }
            catch (Exception ex)
            {
                // §3.1.4: any failure must end in a readable solid window, never a black one.
                ShellLog.Write("appearance", $"material apply failed ({material}): {ex.Message} → solid");
                try { registration.Window.SystemBackdrop = null; } catch { }
                SetSurface(registration.Root, transparent: false);
            }
        }

        private static void SetSurface(FrameworkElement root, bool transparent)
        {
            try
            {
                Brush surface;
                if (transparent)
                {
                    if (root is Panel { Background: SolidColorBrush { Color.A: 0 } } ||
                        root is Control { Background: SolidColorBrush { Color.A: 0 } })
                    {
                        return;
                    }
                    surface = Application.Current?.Resources.TryGetValue("TransparentBrush", out object? value) == true &&
                              value is Brush transparentBrush
                        ? transparentBrush
                        : new SolidColorBrush(Colors.Transparent);
                }
                else
                {
                    // Reference values (§3.1.4): dark #202020 / light #F3F3F3.
                    Color solidColor = IsLightTheme
                        ? Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3)
                        : Color.FromArgb(0xFF, 0x20, 0x20, 0x20);
                    if (root is Panel { Background: SolidColorBrush panelBrush } && panelBrush.Color.Equals(solidColor))
                        return;
                    if (root is Control { Background: SolidColorBrush controlBrush } && controlBrush.Color.Equals(solidColor))
                        return;
                    surface = new SolidColorBrush(solidColor);
                }

                switch (root)
                {
                    case Panel panel: panel.Background = surface; break;
                    case Control control: control.Background = surface; break;
                }
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"surface brush failed: {ex.Message}");
            }
        }

        // ── Design tokens (the app's own StaticResource palette) ─────────────────
        private static readonly (string Key, Color Dark, Color Light)[] TokenBrushes =
        {
            ("WindowBgBrush",       Hex("#0A0A12"), Hex("#F3F3F3")),
            ("SectionBgBrush",      Hex("#14FFFFFF"), Hex("#0F000000")),
            ("SectionBgHoverBrush", Hex("#1FFFFFFF"), Hex("#1A000000")),
            ("BorderSubtleBrush",   Hex("#20FFFFFF"), Hex("#1A000000")),
            ("BorderStrongBrush",   Hex("#33FFFFFF"), Hex("#33000000")),
            ("TextPrimaryBrush",    Hex("#F2F2F2"), Hex("#1A1A1E")),
            ("TextSecondaryBrush",  Hex("#A8A8BC"), Hex("#3F3F46")),
            ("TextMutedBrush",      Hex("#7C7C90"), Hex("#6B6B76")),
        };

        private static void ApplyThemeTokens()
        {
            bool light = IsLightTheme;
            foreach ((string key, Color dark, Color lightColor) in TokenBrushes)
                SetBrushColor(key, light ? lightColor : dark);
            // The selected tile fill is a tint OF THE CARD, so a theme switch has to re-composite it.
            ApplyTileSelectedFill();
        }

        /// <summary>
        /// The selected tile surface: the accent at 15 % pre-composited over the card colour.
        ///
        /// It used to be <c>WithAlpha(accent, 0x26)</c> — a TRANSPARENT brush, so the blended
        /// result depended on whatever sat behind the tile (the card, but also the acrylic / mica
        /// composition surface). On a dark backdrop the tile went dark while its label stayed
        /// near-black, and the selected mode's label vanished: exactly the "选中态文字看不清"
        /// finding in UX review item 11. Compositing the tint here keeps the same appearance and
        /// makes the fill opaque, so the label contrast is deterministic for every accent:
        ///   Light theme: label #1A1A1E on the tinted card  → ≥ 12:1
        ///   Dark theme:  label #F2F2F2 on the tinted card  → ≥  9:1
        /// (WCAG AA body text target: 4.5:1.)
        /// </summary>
        private static void ApplyTileSelectedFill()
        {
            Color card = IsLightTheme
                ? Color.FromArgb(0xFF, 0xFB, 0xFB, 0xFB)   // CardBackgroundFillColorDefaultBrush, Light
                : Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B);   // … Dark
            SetBrushColor("TileSelectedFillBrush", Blend(card, AccentColor, 0.15));
        }

        // ── Accent family ────────────────────────────────────────────────────────
        private static void ApplyAccentBrushes()
        {
            Color accent = AccentColor;
            SetColorResource("Accent", accent);
            SetBrushColor("AccentBrush", accent);
            // The selected tile fill is the same 15 % accent tint the home tiles use, composited
            // over the card so it stays opaque (see ApplyTileSelectedFill).
            ApplyTileSelectedFill();

            ResourceDictionary? design = DesignDictionary();
            if (design is null) return;

            if (design.ThemeDictionaries.Count == 0)
            {
                ApplyAccentToDictionary(design, accent, IsLightTheme);
                return;
            }

            foreach (KeyValuePair<object, object> entry in design.ThemeDictionaries)
            {
                if (entry.Value is not ResourceDictionary themeDictionary) continue;
                string? themeKey = entry.Key as string;
                // HighContrast uses OS system highlight colours — never overwrite them with the user accent.
                if (string.Equals(themeKey, "HighContrast", StringComparison.OrdinalIgnoreCase)) continue;
                bool light = string.Equals(themeKey, "Light", StringComparison.OrdinalIgnoreCase);
                ApplyAccentToDictionary(themeDictionary, accent, light);
            }
        }

        /// <summary>
        /// Re-colours the WinUI accent brush family (the same keys Resources.xaml pins to
        /// #3B82F6) from one base colour. WinUI has no public "set accent" API, so the
        /// reference implementation's approach is followed: overwrite the accent-derived
        /// resource keys instead of drawing a private accent system.
        /// </summary>
        private static void ApplyAccentToDictionary(ResourceDictionary dictionary, Color accent, bool lightTheme)
        {
            Color light1 = Blend(accent, Colors.White, 0.22);
            Color light2 = Blend(accent, Colors.White, 0.45);
            Color light3 = Blend(accent, Colors.White, 0.70);
            Color dark1 = Blend(accent, Colors.Black, 0.22);
            Color dark2 = Blend(accent, Colors.Black, 0.40);
            Color dark3 = Blend(accent, Colors.Black, 0.55);

            SetColorIn(dictionary, "SystemAccentColor", accent);
            SetColorIn(dictionary, "SystemAccentColorLight1", light1);
            SetColorIn(dictionary, "SystemAccentColorLight2", light2);
            SetColorIn(dictionary, "SystemAccentColorLight3", light3);
            SetColorIn(dictionary, "SystemAccentColorDark1", dark1);
            SetColorIn(dictionary, "SystemAccentColorDark2", dark2);
            SetColorIn(dictionary, "SystemAccentColorDark3", dark3);

            SetBrushIn(dictionary, "AccentFillColorDefaultBrush", accent);
            SetBrushIn(dictionary, "AccentFillColorSecondaryBrush", WithAlpha(accent, 0xE6));
            SetBrushIn(dictionary, "AccentFillColorTertiaryBrush", WithAlpha(accent, 0x4D));

            Color accentText = lightTheme ? dark1 : accent;
            SetBrushIn(dictionary, "AccentTextFillColorPrimaryBrush", accentText);
            SetBrushIn(dictionary, "AccentTextFillColorSecondaryBrush", accentText);
            SetBrushIn(dictionary, "AccentTextFillColorTertiaryBrush", accentText);

            SetBrushIn(dictionary, "AccentButtonBackground", accent);
            SetBrushIn(dictionary, "AccentButtonBackgroundPointerOver", light1);
            SetBrushIn(dictionary, "AccentButtonBackgroundPressed", dark1);

            SetBrushIn(dictionary, "ToggleSwitchFillOn", accent);
            SetBrushIn(dictionary, "ToggleSwitchFillOnPointerOver", light1);
            SetBrushIn(dictionary, "ToggleSwitchFillOnPressed", dark1);
            SetBrushIn(dictionary, "ToggleSwitchStrokeOn", accent);
            SetBrushIn(dictionary, "ToggleSwitchStrokeOnPointerOver", light1);
            SetBrushIn(dictionary, "ToggleSwitchStrokeOnPressed", dark1);

            SetBrushIn(dictionary, "SliderTrackValueFill", accent);
            SetBrushIn(dictionary, "SliderTrackValueFillPointerOver", light1);
            SetBrushIn(dictionary, "SliderTrackValueFillPressed", dark1);
            SetBrushIn(dictionary, "SliderThumbBackground", accent);
            SetBrushIn(dictionary, "SliderThumbBackgroundPointerOver", light1);
            SetBrushIn(dictionary, "SliderThumbBackgroundPressed", dark1);
            SetBrushIn(dictionary, "ProgressBarForeground", accent);
        }

        private static Color ReadSystemAccent()
        {
            try { return new UISettings().GetColorValue(UIColorType.Accent); }
            catch { return DefaultAccent; }
        }

        // ── Resource helpers ─────────────────────────────────────────────────────
        /// <summary>
        /// Resolves a theme-aware <see cref="Brush"/> for <paramref name="context"/>'s active theme
        /// (HighContrast / Light / Dark), searching <paramref name="context"/>'s resources,
        /// <see cref="Application.Current"/>'s resources, and all merged dictionaries'
        /// <c>ThemeDictionaries</c> (matching theme first, then <c>"Default"</c>, then root resources).
        /// Returns a <see cref="SolidColorBrush"/> of <paramref name="fallback"/> only when the key
        /// is genuinely missing.
        /// </summary>
        internal static Brush ResolveThemeBrush(FrameworkElement? context, string key, Color fallback)
        {
            if (string.IsNullOrEmpty(key)) return new SolidColorBrush(fallback);

            try
            {
                string themeKey = ResolveThemeKey(context);
                ResourceDictionary? local = context?.Resources;
                ResourceDictionary? app = Application.Current?.Resources;

                // 1. Exact theme dictionary across local -> app merged dictionary tree.
                if (TryFindBrushInTheme(local, themeKey, key, out Brush? found) && found is not null)
                    return found;
                if (TryFindBrushInTheme(app, themeKey, key, out found) && found is not null)
                    return found;

                // 2. "Default" theme dictionary fallback.
                if (!string.Equals(themeKey, "Default", StringComparison.Ordinal))
                {
                    if (TryFindBrushInTheme(local, "Default", key, out found) && found is not null)
                        return found;
                    if (TryFindBrushInTheme(app, "Default", key, out found) && found is not null)
                        return found;
                }

                // 3. Direct / root resources (StaticResource brushes or WinUI built-in lookup).
                if (TryFindBrushDirect(local, key, out found) && found is not null)
                    return found;
                if (TryFindBrushDirect(app, key, out found) && found is not null)
                    return found;
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"ResolveThemeBrush('{key}') failed: {ex.Message}");
            }

            return new SolidColorBrush(fallback);
        }

        private static bool IsHighContrast()
        {
            try
            {
                _accessibility ??= new AccessibilitySettings();
                return _accessibility.HighContrast;
            }
            catch
            {
                return false;
            }
        }

        private static string ResolveThemeKey(FrameworkElement? context)
        {
            if (IsHighContrast()) return "HighContrast";

            // Walk explicit RequestedTheme on context and logical ancestors first: before a
            // window or ContentDialog is attached to the live visual tree, ActualTheme on a
            // child element can still report the process default instead of its ancestor's theme.
            FrameworkElement? cursor = context;
            for (int hops = 0; cursor is not null && hops < 8; hops++)
            {
                try
                {
                    if (cursor.RequestedTheme == ElementTheme.Light) return "Light";
                    if (cursor.RequestedTheme == ElementTheme.Dark) return "Dark";
                    cursor = cursor.Parent as FrameworkElement;
                }
                catch { break; }
            }

            if (context is not null)
            {
                try
                {
                    if (context.ActualTheme == ElementTheme.Light) return "Light";
                    if (context.ActualTheme == ElementTheme.Dark) return "Dark";
                }
                catch { }
            }

            return IsLightTheme ? "Light" : "Dark";
        }

        private static bool TryFindBrushInTheme(
            ResourceDictionary? dictionary, string themeKey, string key, out Brush? brush, int depth = 0)
        {
            brush = null;
            if (dictionary is null || depth > 8) return false;

            if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out object? themeObj) &&
                themeObj is ResourceDictionary themeDict &&
                TryFindBrushDirect(themeDict, key, out brush))
            {
                return true;
            }

            IList<ResourceDictionary> merged = dictionary.MergedDictionaries;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                if (TryFindBrushInTheme(merged[i], themeKey, key, out brush, depth + 1))
                    return true;
            }

            return false;
        }

        private static bool TryFindBrushDirect(ResourceDictionary? dictionary, string key, out Brush? brush)
        {
            brush = null;
            if (dictionary is null) return false;
            if (dictionary.TryGetValue(key, out object? value) && value is Brush found)
            {
                brush = found;
                return true;
            }
            return false;
        }

        private static ResourceDictionary? DesignDictionary()
        {
            try
            {
                ResourceDictionary? resources = Application.Current?.Resources;
                if (resources is null) return null;
                foreach (ResourceDictionary dictionary in resources.MergedDictionaries)
                {
                    if (dictionary.ContainsKey("AccentBrush")) return dictionary;
                }
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"design dictionary lookup failed: {ex.Message}");
            }
            return null;
        }

        private static void SetBrushColor(string key, Color color)
        {
            try
            {
                if (Application.Current?.Resources.TryGetValue(key, out object? value) == true &&
                    value is SolidColorBrush brush && !brush.Color.Equals(color))
                {
                    brush.Color = color;
                }
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"token brush '{key}' failed: {ex.Message}");
            }
        }

        private static void SetColorResource(string key, Color color)
        {
            try
            {
                if (Application.Current?.Resources.TryGetValue(key, out object? value) == true &&
                    value is Color existing && !existing.Equals(color))
                {
                    Application.Current.Resources[key] = color;
                }
            }
            catch { }
        }

        private static void SetBrushIn(ResourceDictionary dictionary, string key, Color color)
        {
            if (dictionary.TryGetValue(key, out object? value) && value is SolidColorBrush brush)
                brush.Color = color;
        }

        private static void SetColorIn(ResourceDictionary dictionary, string key, Color color) =>
            dictionary[key] = color;

        // ── Persistence (%LOCALAPPDATA%\Predex\appearance.json, not preysense.json) ─
        private static string StatePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Predex", "appearance.json");

        private static void LoadPersisted()
        {
            try
            {
                if (!File.Exists(StatePath)) return;
                HasPersistedState = true;
                string json = File.ReadAllText(StatePath);

                // The Interface switches are read first: a file that only carries "UiPanels" is
                // still a valid state file for them, even if every other member is missing.
                UiPanels = UiPanelDocument.Read(json);

                PersistedAppearance? state = JsonSerializer.Deserialize<PersistedAppearance>(json);
                if (state is null) return;

                if (Enum.TryParse(state.Theme, ignoreCase: true, out AppearanceTheme theme)) Theme = theme;
                if (Enum.TryParse(state.Material, ignoreCase: true, out AppearanceMaterial material)) Material = material;
                if (Enum.TryParse(state.WindowStyle, ignoreCase: true, out WindowStyleKind style)) WindowStyle = style;
                if (Enum.TryParse(state.AccentMode, ignoreCase: true, out AccentMode mode)) AccentMode = mode;
                if (TryParseHex(state.AccentColor, out Color color)) AccentColor = color;
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"state load failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Dark / Light are written back through the existing preysense.json field
        /// (General.Theme) so the WPF build and a config edit stay in sync. "Follow system"
        /// has no Core field and is deliberately NOT invented here — it lives in
        /// appearance.json and leaves General.Theme untouched (UPDATE-DESIGN §3.2.2 rule:
        /// read compatibility, no schema growth from this stage).
        /// </summary>
        private static void PersistCoreTheme(AppearanceTheme theme)
        {
            if (theme == AppearanceTheme.System) return;
            try
            {
                PreySense.Core.Configuration.ApplicationTheme coreTheme = theme == AppearanceTheme.Light
                    ? PreySense.Core.Configuration.ApplicationTheme.Light
                    : PreySense.Core.Configuration.ApplicationTheme.Dark;
                PreySense.Core.Configuration.ConfigurationService.Instance.Update(cfg =>
                {
                    cfg.General.Theme = coreTheme;
                    cfg.General.LightTheme = coreTheme == PreySense.Core.Configuration.ApplicationTheme.Light;
                });
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"config theme write failed: {ex.Message}");
            }
        }

        private static void Persist()
        {            try
            {
                string directory = Path.GetDirectoryName(StatePath)!;
                Directory.CreateDirectory(directory);
                string json = JsonSerializer.Serialize(new PersistedAppearance
                {
                    Theme = Theme.ToString(),
                    Material = Material.ToString(),
                    WindowStyle = WindowStyle.ToString(),
                    AccentMode = AccentMode.ToString(),
                    AccentColor = "#" + ToHex(AccentColor),
                }, new JsonSerializerOptions { WriteIndented = true });
                // The Interface switches ride in the same document (UiPanelState.cs owns the
                // "UiPanels" member), so the look and the panel layout are one state file.
                json = UiPanelDocument.Write(json, UiPanels);
                File.WriteAllText(StatePath, json);
                ShellLog.Write("appearance", $"state saved → {StatePath}");
            }
            catch (Exception ex)
            {
                ShellLog.Write("appearance", $"state save failed: {ex.Message}");
            }
        }

        // ── Small utilities ──────────────────────────────────────────────────────
        private static List<Registration> Snapshot()
        {
            lock (Gate) return new List<Registration>(Windows);
        }

        private static string RequestedThemeName() =>
            Theme switch
            {
                AppearanceTheme.Light => "Light",
                AppearanceTheme.Dark => "Dark",
                _ => "Default(follow system)",
            };

        private static string BackdropName() =>
            Material switch
            {
                AppearanceMaterial.Mica => "MicaBackdrop(BaseAlt)",
                AppearanceMaterial.Acrylic => "DesktopAcrylicBackdrop",
                _ => "none(solid)",
            };

        private static IntPtr HwndOf(Window window)
        {
            try { return WinRT.Interop.WindowNative.GetWindowHandle(window); }
            catch { return IntPtr.Zero; }
        }

        private static void RaiseThemeChanged() => ThemeChanged?.Invoke(null, EventArgs.Empty);

        private static void RaiseAccentChanged() => AccentChanged?.Invoke(null, EventArgs.Empty);

        private static Color Blend(Color from, Color to, double amount)
        {
            amount = Math.Clamp(amount, 0, 1);
            byte Mix(byte a, byte b) => (byte)Math.Clamp(Math.Round(a + ((b - a) * amount)), 0, 255);
            return Color.FromArgb(from.A, Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
        }

        private static Color WithAlpha(Color color, byte alpha) =>
            Color.FromArgb(alpha, color.R, color.G, color.B);

        private static Color Hex(string hex) =>
            TryParseHex(hex, out Color color) ? color : DefaultAccent;

        private static bool TryParseHex(string? hex, out Color color)
        {
            color = DefaultAccent;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string value = hex.Trim().TrimStart('#');
            if (value.Length == 6) value = "FF" + value;
            if (value.Length != 8) return false;
            try
            {
                color = Color.FromArgb(
                    Convert.ToByte(value[0..2], 16),
                    Convert.ToByte(value[2..4], 16),
                    Convert.ToByte(value[4..6], 16),
                    Convert.ToByte(value[6..8], 16));
                return true;
            }
            catch { return false; }
        }

        private static string ToHex(Color color) =>
            $"{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
