using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using ShieldDM.Models;

namespace ShieldDM.Converters;

public sealed class AvStateToBgConverter : IValueConverter
{
    public static readonly AvStateToBgConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is AvSecurityState state)
        {
            return state switch
            {
                AvSecurityState.Clean => SolidColorBrush.Parse("#DCFCE7"),
                AvSecurityState.Scanning => SolidColorBrush.Parse("#DBEAFE"),
                AvSecurityState.Blocked => SolidColorBrush.Parse("#FEE2E2"),
                AvSecurityState.MotWOnly => SolidColorBrush.Parse("#E2E8F0"),
                AvSecurityState.PasswordProtected => SolidColorBrush.Parse("#F3E8FF"),
                _ => SolidColorBrush.Parse("#F1F5F9")
            };
        }
        return SolidColorBrush.Parse("#F1F5F9");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class AvStateToFgConverter : IValueConverter
{
    public static readonly AvStateToFgConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is AvSecurityState state)
        {
            return state switch
            {
                AvSecurityState.Clean => SolidColorBrush.Parse("#166534"),
                AvSecurityState.Scanning => SolidColorBrush.Parse("#1D4ED8"),
                AvSecurityState.Blocked => SolidColorBrush.Parse("#B91C1C"),
                AvSecurityState.MotWOnly => SolidColorBrush.Parse("#334155"),
                AvSecurityState.PasswordProtected => SolidColorBrush.Parse("#6B21A8"),
                _ => SolidColorBrush.Parse("#64748B")
            };
        }
        return SolidColorBrush.Parse("#64748B");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class FileTypeToColorConverter : IValueConverter
{
    public static readonly FileTypeToColorConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var code = value as string ?? "";
        return code switch
        {
            "EXE" or "MSI" => SolidColorBrush.Parse("#2563EB"),
            "ISO" => SolidColorBrush.Parse("#0F766E"),
            "7Z" or "ZIP" or "RAR" => SolidColorBrush.Parse("#D97706"),
            "MP4" or "MKV" => SolidColorBrush.Parse("#7C3AED"),
            "PDF" => SolidColorBrush.Parse("#DC2626"),
            "FLAC" or "MP3" => SolidColorBrush.Parse("#DB2777"),
            "TOR" => SolidColorBrush.Parse("#059669"),
            _ => SolidColorBrush.Parse("#475569")
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
