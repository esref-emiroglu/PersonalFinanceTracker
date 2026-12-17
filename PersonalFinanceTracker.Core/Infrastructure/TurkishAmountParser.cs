using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal static class TurkishAmountParser
{
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    internal static bool TryParse(string? input, out decimal amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var value = input.Trim().Replace("\u00a0", " ");

        // Türkçe girişte virgül ondalık ayırıcıdır. Yalnız nokta ve sonunda
        // iki basamak olan 500.00 gibi değerler binlik ayırıcı sanılmamalı.
        if (!value.Contains(',') && value.Contains('.'))
        {
            var lastGroupLength = value[(value.LastIndexOf('.') + 1)..].Length;
            if (lastGroupLength != 3)
                return false;
        }

        return decimal.TryParse(value, NumberStyles.Number, TurkishCulture, out amount);
    }
}
