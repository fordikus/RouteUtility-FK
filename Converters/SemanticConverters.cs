using System;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using ZapretFK.ViewModels;

namespace ZapretFK.Converters;

public sealed class LogLevelToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var level = value is LogLevel l ? l : LogLevel.Info;
        string key = level switch
        {
            LogLevel.Success => "StatusBadgeSuccessFgBrush",
            LogLevel.Warning => "StatusBadgeCautionFgBrush",
            LogLevel.Error => "StatusBadgeCriticalFgBrush",
            LogLevel.System => "StatusBadgeNeutralFgBrush",
            _ => "TextFillColorPrimaryBrush"
        };

        return App.GetThemeBrush(key);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

public sealed class PingLevelToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        int ms = value is int m ? m : -1;
        string kind = parameter as string ?? "fg";

        if (ms <= 0)
        {
            return kind switch
            {
                "bg" => App.GetThemeBrush("StatusBadgeNeutralBgBrush"),
                "border" => App.GetThemeBrush("StatusBadgeNeutralBorderBrush"),
                _ => App.GetThemeBrush("StatusBadgeNeutralFgBrush")
            };
        }

        if (ms < 55)
        {
            return kind switch
            {
                "bg" => App.GetThemeBrush("StatusBadgeSuccessBgBrush"),
                "border" => App.GetThemeBrush("StatusBadgeSuccessBorderBrush"),
                _ => App.GetThemeBrush("StatusBadgeSuccessFgBrush")
            };
        }

        if (ms < 120)
        {
            return kind switch
            {
                "bg" => App.GetThemeBrush("StatusBadgeCautionBgBrush"),
                "border" => App.GetThemeBrush("StatusBadgeCautionBorderBrush"),
                _ => App.GetThemeBrush("StatusBadgeCautionFgBrush")
            };
        }

        return kind switch
        {
            "bg" => App.GetThemeBrush("StatusBadgeCriticalBgBrush"),
            "border" => App.GetThemeBrush("StatusBadgeCriticalBorderBrush"),
            _ => App.GetThemeBrush("StatusBadgeCriticalFgBrush")
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

public sealed class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        int severity = value is int s ? s : 0;
        string kind = parameter as string ?? "fg";

        string prefix = severity switch
        {
            1 => "StatusBadgeCaution",
            2 => "StatusBadgeCritical",
            _ => "StatusBadgeSuccess"
        };

        string suffix = kind switch
        {
            "bg" => "BgBrush",
            "border" => "BorderBrush",
            _ => "FgBrush"
        };

        return App.GetThemeBrush(prefix + suffix);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
