using System;
using System.Windows;
using Microsoft.Win32;
using PersonalFinanceTracker.Core;

namespace PersonalFinanceTracker.Wpf;

internal static class ThemeManager
{
    private const string DarkThemeSource = "pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/DarkTheme.xaml";
    private const string LightThemeSource = "pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/LightTheme.xaml";

    internal static AppThemeMode CurrentMode { get; private set; } = AppThemeMode.Dark;
    internal static bool IsLightActive { get; private set; }

    internal static event EventHandler? ThemeChanged;

    internal static void ApplyTheme(AppThemeMode mode)
    {
        CurrentMode = mode;
        var useLight = mode switch
        {
            AppThemeMode.Light => true,
            AppThemeMode.System => IsWindowsLightThemeEnabled(),
            _ => false
        };

        var app = Application.Current;
        if (app is null)
            return;

        var targetSource = new Uri(useLight ? LightThemeSource : DarkThemeSource, UriKind.Absolute);
        var dictionaries = app.Resources.MergedDictionaries;
        ResourceDictionary? existingPalette = null;
        var existingIndex = -1;

        for (var i = 0; i < dictionaries.Count; i++)
        {
            var src = dictionaries[i].Source?.OriginalString;
            if (src is not null &&
                (src.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                existingPalette = dictionaries[i];
                existingIndex = i;
                break;
            }
        }

        var loaded = new ResourceDictionary { Source = targetSource };
        if (existingPalette is not null && existingIndex >= 0)
            dictionaries[existingIndex] = loaded;
        else
            dictionaries.Insert(0, loaded);

        IsLightActive = useLight;
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    internal static bool IsWindowsLightThemeEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int intVal && intVal != 0;
        }
        catch
        {
            return false;
        }
    }
}
