using MaterialDesignThemes.Wpf;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Media;

namespace Skua.WPF;

public class ThemeItem
{
    public string Name { get; set; } = string.Empty;
    public IBaseTheme BaseTheme { get; set; } = Theme.Dark;
    public Color PrimaryColor { get; set; }
    public Color SecondaryColor { get; set; }
    public Color PrimaryForegroundColor { get; set; }
    public Color SecondaryForegroundColor { get; set; }
    public bool UseColorAdjustment { get; set; }
    public ColorAdjustment? ColorAdjustment { get; set; }
    public Color? PaperColor { get; set; }
    public Color? CardBackgroundColor { get; set; }
    public Color? BodyColor { get; set; }
    public Color? BodyLightColor { get; set; }
    public Color? RaisedColor { get; set; }
    public Color? BorderColor { get; set; }

    private const string _paperTag = "paper";
    private const string _cardTag = "card";
    private const string _bodyTag = "body";
    private const string _bodyLightTag = "bodylight";
    private const string _raisedTag = "raised";
    private const string _borderTag = "border";

    public static ThemeItem FromString(string? themeString)
    {
        if (string.IsNullOrWhiteSpace(themeString))
            return new() { Name = "Null" };

        ThemeItem themeItem = new();
        string[] tokens = themeString.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            themeItem.Name = "Error";
            return themeItem;
        }

        // tagged tokens (key=#AARRGGBB) can sit anywhere after the name, the positional values are the rest
        List<string> positional = new() { tokens[0] };
        foreach (string token in tokens.Skip(1))
        {
            int separator = token.IndexOf('=');
            if (separator < 0)
            {
                positional.Add(token);
                continue;
            }
            themeItem.ApplyTag(token[..separator].Trim(), token[(separator + 1)..].Trim());
        }
        string[] values = positional.ToArray();
        if (values.Length < 6)
        {
            themeItem.Name = "Error";
            return themeItem;
        }
        themeItem.Name = values[0];
        themeItem.BaseTheme = values[1].ToLower() == "dark" ? Theme.Dark : Theme.Light;
        if (!TryParseColor(values[2], out Color primary)
            || !TryParseColor(values[3], out Color secondary)
            || !TryParseColor(values[4], out Color primaryForeground)
            || !TryParseColor(values[5], out Color secondaryForeground))
        {
            themeItem.Name = "Error";
            return themeItem;
        }
        themeItem.PrimaryColor = primary;
        themeItem.SecondaryColor = secondary;
        themeItem.PrimaryForegroundColor = primaryForeground;
        themeItem.SecondaryForegroundColor = secondaryForeground;
        if (values.Length <= 6)
        {
            themeItem.UseColorAdjustment = false;
            return themeItem;
        }
        themeItem.UseColorAdjustment = bool.TryParse(values[6], out bool useColorAdjustment) && useColorAdjustment;
        if (values.Length < 10)
            return themeItem;
        if (!float.TryParse(values[7], NumberStyles.Any, CultureInfo.InvariantCulture, out float contrastRatio))
            contrastRatio = 1f;
        if (!Enum.TryParse(typeof(Contrast), values[8], true, out object? contrast))
            contrast = Contrast.Medium;
        if (!Enum.TryParse(typeof(ColorSelection), values[9], true, out object? colorSelection))
            colorSelection = ColorSelection.All;

        ColorAdjustment colorAdjustment = new()
        {
            DesiredContrastRatio = contrastRatio,
            Contrast = (Contrast?)contrast ?? Contrast.Medium,
            Colors = (ColorSelection?)colorSelection ?? ColorSelection.All
        };
        themeItem.ColorAdjustment = colorAdjustment;

        return themeItem;
    }

    public override string ToString()
    {
        return Name;
    }

    public string ConvertToString()
    {
        StringBuilder bob = new();
        bob.Append($"{Name},");
        bob.Append($"{(BaseTheme.GetType() == typeof(MaterialDesignDarkTheme) ? "Dark" : "Light")},");
        bob.Append($"{ToHex(PrimaryColor)},");
        bob.Append($"{ToHex(SecondaryColor)},");
        bob.Append($"{ToHex(PrimaryForegroundColor)},");
        bob.Append($"{ToHex(SecondaryForegroundColor)},");
        if (UseColorAdjustment && ColorAdjustment is not null)
        {
            bob.Append($"{UseColorAdjustment},");
            bob.Append($"{ColorAdjustment.DesiredContrastRatio},");
            bob.Append($"{ColorAdjustment.Contrast},");
            bob.Append($"{ColorAdjustment.Colors},");
        }
        AppendTag(bob, _paperTag, PaperColor);
        AppendTag(bob, _cardTag, CardBackgroundColor);
        AppendTag(bob, _bodyTag, BodyColor);
        AppendTag(bob, _bodyLightTag, BodyLightColor);
        AppendTag(bob, _raisedTag, RaisedColor);
        AppendTag(bob, _borderTag, BorderColor);
        return bob.ToString();
    }

    // the preset buttons show the surface of a theme that has one, the primary color otherwise
    public Color PreviewBackgroundColor => PaperColor ?? PrimaryColor;
    public Color PreviewForegroundColor => PaperColor is not null ? BodyColor ?? PrimaryForegroundColor : PrimaryForegroundColor;

    public bool HasSurfaceColors => PaperColor is not null
                                    || CardBackgroundColor is not null
                                    || BodyColor is not null
                                    || BodyLightColor is not null
                                    || RaisedColor is not null
                                    || BorderColor is not null;

    private void AppendTag(StringBuilder bob, string tag, Color? color)
    {
        if (color is Color value)
            bob.Append($"{tag}={ToHex(value)},");
    }

    private void ApplyTag(string tag, string value)
    {
        if (!TryParseColor(value, out Color color))
            return;

        switch (tag.ToLowerInvariant())
        {
            case _paperTag:
                PaperColor = color;
                break;
            case _cardTag:
                CardBackgroundColor = color;
                break;
            case _bodyTag:
                BodyColor = color;
                break;
            case _bodyLightTag:
                BodyLightColor = color;
                break;
            case _raisedTag:
                RaisedColor = color;
                break;
            case _borderTag:
                BorderColor = color;
                break;
        }
    }

    private static bool TryParseColor(string value, out Color color)
    {
        color = default;
        try
        {
            if (ColorConverter.ConvertFromString(value) is not Color parsed)
                return false;
            color = parsed;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string ToHex(Color color)
    {
        string lowerHexString(int i) => i.ToString("X2").ToLower();
        string hex = lowerHexString(color.A)
                     + lowerHexString(color.R)
                     + lowerHexString(color.G)
                     + lowerHexString(color.B);
        return $"#{hex}";
    }

    public override bool Equals(object? obj)
    {
        return obj is ThemeItem item && item.Name == Name;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Name);
    }
}