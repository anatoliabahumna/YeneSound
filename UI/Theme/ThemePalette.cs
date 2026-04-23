using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace YeneSound.UI.Theme;

public static class ThemePalette
{
    public static bool IsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    public static void Apply(ResourceDictionary resources)
    {
        if (IsLightTheme()) ApplyLight(resources);
    }

    private static void ApplyLight(ResourceDictionary r)
    {
        Set(r, "Bg0Brush", "#F6F7F9");
        Set(r, "Bg1Brush", "#FFFFFF");
        Set(r, "Bg2Brush", "#EEF1F5");
        Set(r, "Bg3Brush", "#E5E9EF");
        Set(r, "Stroke0Brush", "#D9DEE6");
        Set(r, "Stroke1Brush", "#C8D0DA");
        Set(r, "Text0Brush", "#171A20");
        Set(r, "Text1Brush", "#47515F");
        Set(r, "Text2Brush", "#778292");
        Set(r, "AccentBrush", "#256FB3");
        Set(r, "AccentSoftBrush", "#1F256FB3");
        Set(r, "AccentGlowBrush", "#256FB3");
        Set(r, "DangerBrush", "#C9445B");
        Set(r, "WindowSurfaceBrush", "#F2F6F7F9");
        Set(r, "PanelSurfaceBrush", "#CFFFFFFF");
        Set(r, "RowSurfaceBrush", "#00FFFFFF");
        Set(r, "RowHoverBrush", "#12000000");
        Set(r, "RowPressedBrush", "#1C000000");
        Set(r, "RowActiveBrush", "#E9F3FAFF");
        Set(r, "ScrimBrush", "#33000000");
    }

    private static void Set(ResourceDictionary resources, string key, string color)
    {
        if (resources[key] is SolidColorBrush brush)
        {
            brush.Color = (Color)ColorConverter.ConvertFromString(color);
        }
    }
}
