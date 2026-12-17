using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PersonalFinanceTracker.Wpf;

internal sealed class PrivacyAmountMultiConverter : IMultiValueConverter
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2)
            return string.Empty;

        var isPrivacy = values[1] is bool b && b;
        var currency = values.Length >= 3 && values[2] is string cur && !string.IsNullOrWhiteSpace(cur)
            ? cur.Trim().ToUpperInvariant()
            : "TRY";

        if (isPrivacy)
        {
            var symbol = currency switch
            {
                "USD" => "$",
                "EUR" => "€",
                "GBP" => "£",
                _ => "₺"
            };
            return $"{symbol} ••••";
        }

        if (values[0] is decimal amount)
        {
            return parameter is string fmt && fmt == "unitless"
                ? amount.ToString("N2", Tr)
                : currency == "TRY"
                    ? $"{amount.ToString("N2", Tr)} TL"
                    : $"{amount.ToString("N2", Tr)} {currency}";
        }

        if (values[0] is string str)
            return str;

        return values[0]?.ToString() ?? string.Empty;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => [DependencyProperty.UnsetValue, DependencyProperty.UnsetValue];
}

internal sealed class SignedPrivacyAmountMultiConverter : IMultiValueConverter
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 3)
            return string.Empty;

        var isPrivacy = values[1] is bool b && b;
        var type = values[2]?.ToString() ?? string.Empty;
        if (isPrivacy)
            return "₺ ••••";

        if (values[0] is decimal amount)
        {
            var sign = string.Equals(type, "Gelir", StringComparison.OrdinalIgnoreCase)
                ? "+"
                : string.Equals(type, "Gider", StringComparison.OrdinalIgnoreCase)
                    ? "-"
                    : string.Empty;
            return $"{sign}₺{Math.Abs(amount).ToString("N2", Tr)}";
        }

        return values[0]?.ToString() ?? string.Empty;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => [DependencyProperty.UnsetValue, DependencyProperty.UnsetValue, DependencyProperty.UnsetValue];
}

internal sealed class TransactionTagsMultiConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not int txId || values[1] is not IReadOnlyDictionary<int, IReadOnlyList<string>> map)
            return string.Empty;

        return map.TryGetValue(txId, out var tags) && tags.Count > 0
            ? string.Join(" ", tags)
            : string.Empty;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => [DependencyProperty.UnsetValue, DependencyProperty.UnsetValue];
}

internal sealed class TransactionAttachmentLabelMultiConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not int txId || values[1] is not IReadOnlyDictionary<int, int> counts)
            return string.Empty;

        return counts.TryGetValue(txId, out var count) && count > 0
            ? $"{count} ek"
            : string.Empty;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => [DependencyProperty.UnsetValue, DependencyProperty.UnsetValue];
}
