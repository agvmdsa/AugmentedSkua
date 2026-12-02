using CommunityToolkit.Mvvm.ComponentModel;
using MaterialDesignColors;
using MaterialDesignThemes.Wpf;
using Skua.Core.Interfaces;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Skua.WPF.Services;

public class ThemeUserSettingsService : ObservableObject
{
    public ThemeUserSettingsService(ISettingsService settings)
    {
        _settings = settings;
        _paletteHelper = new();
        DefaultThemes = GetThemes(_settings.Get<StringCollection>("DefaultThemes")).ToArray();
        UserThemes = GetThemes(_settings.Get<StringCollection>("UserThemes"));
        ThemeItem current = ThemeItem.FromString(_settings.Get<string>("CurrentTheme"));
        CurrentTheme = current.Name is "Null" or "Error" ? DefaultThemes[0] : current;
        SetTheme(CurrentTheme);
    }

    private readonly PaletteHelper _paletteHelper;
    private readonly ISettingsService _settings;

    public ThemeItem[] DefaultThemes { get; }
    public List<ThemeItem> UserThemes { get; set; }
    public ThemeItem CurrentTheme { get; set; }

    public List<ThemeItem> GetThemes(StringCollection? themeStrings)
    {
        if (themeStrings is null)
            return new();
        List<ThemeItem> themes = new();
        foreach (string? themeString in themeStrings)
        {
            ThemeItem themeItem = ThemeItem.FromString(themeString);
            // a corrupt stored string must not become a visible preset
            if (themeItem.Name is not ("Null" or "Error"))
                themes.Add(themeItem);
        }

        return themes;
    }

    public void SetTheme(object? theme)
    {
        if (theme is not ThemeItem themeItem)
            return;

        SetTheme(themeItem);
        SaveCurrentTheme();
    }

    public void SetTheme(ThemeItem themeItem)
    {
        ITheme theme = _paletteHelper.GetTheme();

        theme.SetPrimaryColor(themeItem.PrimaryColor);
        theme.SetSecondaryColor(themeItem.SecondaryColor);

        theme.PrimaryLight = new ColorPair(theme.PrimaryLight.Color, themeItem.PrimaryForegroundColor);
        theme.PrimaryMid = new ColorPair(theme.PrimaryMid.Color, themeItem.PrimaryForegroundColor);
        theme.PrimaryDark = new ColorPair(theme.PrimaryDark.Color, themeItem.PrimaryForegroundColor);

        theme.SecondaryLight = new ColorPair(theme.SecondaryLight.Color, themeItem.SecondaryForegroundColor);
        theme.SecondaryMid = new ColorPair(theme.SecondaryMid.Color, themeItem.SecondaryForegroundColor);
        theme.SecondaryDark = new ColorPair(theme.SecondaryDark.Color, themeItem.SecondaryForegroundColor);

        if (theme is Theme internalTheme)
            internalTheme.ColorAdjustment = themeItem.UseColorAdjustment ? themeItem.ColorAdjustment : null;

        theme.SetBaseTheme(themeItem.BaseTheme);
        // SetBaseTheme resets every surface color, so the optional ones are applied after it
        ApplySurfaceColors(theme, themeItem);
        _paletteHelper.SetTheme(theme);
        SetWindowBorder(themeItem);
        SetThemedTitleBar(themeItem);
        CurrentTheme = themeItem;
    }

    private static void ApplySurfaceColors(ITheme theme, ThemeItem themeItem)
    {
        if (themeItem.PaperColor is Color paper)
        {
            theme.Paper = paper;
            // the window itself reads Background, the paper extra is the window color
            theme.Background = paper;
        }
        if (themeItem.CardBackgroundColor is Color card)
            theme.CardBackground = card;
        if (themeItem.BodyColor is Color body)
            theme.Body = body;
        if (themeItem.BodyLightColor is Color bodyLight)
            theme.BodyLight = bodyLight;
        if (themeItem.RaisedColor is Color raised)
        {
            theme.ToolBarBackground = raised;
            theme.ColumnHeader = raised;
        }
        if (themeItem.BorderColor is Color border)
        {
            theme.Divider = border;
            theme.TextBoxBorder = border;
        }
    }

    private static void SetWindowBorder(ThemeItem themeItem)
    {
        if (Application.Current is null)
            return;

        // CustomWindowTheme.xaml declares the gray default, this overrides it at application level
        Application.Current.Resources["SkuaWindowBorderBrush"] = themeItem.BorderColor is Color border
            ? new SolidColorBrush(border)
            : Brushes.DimGray;
    }

    private static void SetThemedTitleBar(ThemeItem themeItem)
    {
        if (Application.Current is null)
            return;

        // CustomWindowTheme.xaml declares False; the title bar band reads the live primary brushes, so no theme changed hook is needed
        Application.Current.Resources["SkuaThemedTitleBar"] = themeItem.HasSurfaceColors;
    }

    // an extra of the current theme is only kept while the live theme still shows it (a base theme switch resets it)
    private static Color? KeepIfApplied(Color? wanted, Color live)
    {
        return wanted is Color color && color == live ? color : null;
    }

    public void SaveTheme(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        if (_paletteHelper.GetTheme() is not Theme theme)
            return;

        ThemeItem themeItem = new()
        {
            Name = name,
            BaseTheme = theme.GetBaseTheme().GetBaseTheme(),
            PrimaryColor = theme.PrimaryMid.Color,
            SecondaryColor = theme.SecondaryMid.Color,
            PrimaryForegroundColor = theme.PrimaryMid.GetForegroundColor(),
            SecondaryForegroundColor = theme.SecondaryMid.GetForegroundColor(),
            UseColorAdjustment = theme.ColorAdjustment is not null,
            ColorAdjustment = theme.ColorAdjustment,
            PaperColor = KeepIfApplied(CurrentTheme.PaperColor, theme.Paper),
            CardBackgroundColor = KeepIfApplied(CurrentTheme.CardBackgroundColor, theme.CardBackground),
            BodyColor = KeepIfApplied(CurrentTheme.BodyColor, theme.Body),
            BodyLightColor = KeepIfApplied(CurrentTheme.BodyLightColor, theme.BodyLight),
            RaisedColor = KeepIfApplied(CurrentTheme.RaisedColor, theme.ColumnHeader),
            BorderColor = KeepIfApplied(CurrentTheme.BorderColor, theme.Divider)
        };

        SaveTheme(themeItem);
    }

    public void SaveTheme(ThemeItem themeItem)
    {
        CurrentTheme = themeItem;
        SaveCurrentTheme();

        if (!UserThemes.Contains(themeItem))
            UserThemes.Add(themeItem);
        else
        {
            int index = UserThemes.IndexOf(themeItem);
            UserThemes[index] = themeItem;
        }

        SaveUserTheme();
        OnPropertyChanged(nameof(UserThemes));
        OnPropertyChanged(nameof(CurrentTheme));
    }

    public void RemoveTheme(object? theme)
    {
        if (theme is not ThemeItem themeItem)
            return;

        RemoveTheme(themeItem);
    }

    public void RemoveTheme(ThemeItem themeItem)
    {
        if (CurrentTheme == themeItem)
        {
            CurrentTheme = DefaultThemes[0];
            SetTheme(CurrentTheme);
            SaveCurrentTheme();
            OnPropertyChanged(nameof(CurrentTheme));
        }
        UserThemes.Remove(themeItem);
        SaveUserTheme();
        OnPropertyChanged(nameof(UserThemes));
    }

    private void SaveUserTheme()
    {
        StringCollection userThemes = new();
        userThemes.AddRange(UserThemes.Select(t => t.ConvertToString()).ToArray());
        _settings.Set("UserThemes", userThemes);
    }

    private void SaveCurrentTheme()
    {
        _settings.Set("CurrentTheme", CurrentTheme.ConvertToString());
    }
}