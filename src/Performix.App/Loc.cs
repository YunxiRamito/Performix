// XAML-side entry point for localized text.
//
// Every user-visible string lives in XAML as its English source text and goes through
// this function, e.g.  Text="{x:Bind local:Loc.T('Performance Mode')}".
// LocalizationService.Translate() resolves it against the linked UiText table (same data
// source as the WPF build, red line 7). Unknown keys fall back to the English source, so
// a missing translation can never render a raw token or an empty label.

using System;
using Microsoft.UI.Xaml.Controls;
using PreySense.Frontend.Services;

namespace Predex.WinUI
{
    internal static class Loc
    {
        public static string T(string englishSource) => LocalizationService.Translate(englishSource);

        // The shell caches pages within one visible session. OneTime x:Bind expressions
        // need a refresh when a cached page missed a language switch while off screen.
        // Subscribe only while mounted so a static event cannot retain discarded pages.
        public static void TrackPage(Page page, EventHandler refresh)
        {
            string lastLanguage = LocalizationService.CurrentLanguage;
            void RefreshIfChanged(object? sender, EventArgs args)
            {
                string current = LocalizationService.CurrentLanguage;
                if (current == lastLanguage) return;
                refresh(sender, args);
                lastLanguage = current;
            }

            page.Loaded += (_, _) =>
            {
                LocalizationService.LanguageChanged -= RefreshIfChanged;
                LocalizationService.LanguageChanged += RefreshIfChanged;
                RefreshIfChanged(page, EventArgs.Empty);
            };
            page.Unloaded += (_, _) => LocalizationService.LanguageChanged -= RefreshIfChanged;
        }
    }
}
