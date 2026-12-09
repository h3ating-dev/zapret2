using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Lazeyka.UI;

/// <summary>Светлая/тёмная тема — как в Windows, переключается на лету.</summary>
public static class Theme
{
    public static bool IsDark { get; private set; } = true;

    public static void Init()
    {
        Apply(SystemPrefersDark());
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
                Application.Current.Dispatcher.Invoke(() => Apply(SystemPrefersDark()));
        };
    }

    public static void Apply(bool dark)
    {
        IsDark = dark;
        var dicts = Application.Current.Resources.MergedDictionaries;
        dicts[0] = new ResourceDictionary
        {
            Source = new Uri(dark ? "UI/Colors.Dark.xaml" : "UI/Colors.Light.xaml", UriKind.Relative),
        };
        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v ? v == 0 : true;
        }
        catch
        {
            return true;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Тёмный заголовок окна в тёмной теме (Windows 10 20H1+ / 11).</summary>
    public static void ApplyTitleBar(Window w)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            var v = IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref v, sizeof(int));
        }
        catch
        {
            // старая Windows — не страшно
        }
    }

    /// <summary>Подключить к окну: тёмный заголовок после создания хэндла.</summary>
    public static void Attach(Window w) => w.SourceInitialized += (_, _) => ApplyTitleBar(w);
}
