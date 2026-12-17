using System;
using System.Windows;
using PersonalFinanceTracker.Core;

namespace PersonalFinanceTracker.Wpf;

internal static class LocalizationManager
{
    private const string TrSource = "pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/Strings.tr-TR.xaml";
    private const string EnSource = "pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/Strings.en-US.xaml";

    internal static string CurrentLanguageCode { get; private set; } = LocalizationService.TurkishLanguageCode;

    internal static event EventHandler<string>? LanguageChanged;

    internal static void ApplyLanguage(string? languageCode, LocalizationService? coreLocalization = null)
    {
        var normalized = LocalizationService.NormalizeLanguageCode(languageCode);
        var useEnglish = string.Equals(normalized, LocalizationService.EnglishLanguageCode, StringComparison.Ordinal);
        coreLocalization?.SetLanguage(normalized);

        var app = Application.Current;
        if (app is not null)
        {
            var targetSource = new Uri(useEnglish ? EnSource : TrSource, UriKind.Absolute);
            var dictionaries = app.Resources.MergedDictionaries;
            var existingIndex = -1;

            for (var i = 0; i < dictionaries.Count; i++)
            {
                var src = dictionaries[i].Source?.OriginalString;
                if (src is not null &&
                    (src.EndsWith("Strings.tr-TR.xaml", StringComparison.OrdinalIgnoreCase) ||
                     src.EndsWith("Strings.en-US.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    existingIndex = i;
                    break;
                }
            }

            var loaded = new ResourceDictionary { Source = targetSource };
            if (existingIndex >= 0)
                dictionaries[existingIndex] = loaded;
            else
                dictionaries.Add(loaded);
        }

        CurrentLanguageCode = normalized;
        LanguageChanged?.Invoke(null, normalized);
    }

    internal static string GetString(string resourceKey, string fallback)
    {
        if (Application.Current?.TryFindResource(resourceKey) is string localized && !string.IsNullOrWhiteSpace(localized))
            return localized;

        return fallback;
    }
}
