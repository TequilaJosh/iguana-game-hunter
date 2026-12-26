using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads a Super Chat amount as YouTube shows it ("$5.00", "CA$10.00", "¥500", "5,00 €") and
    /// gives its rough worth in US dollars, so ¥500 isn't taken for $500. The rates are fixed
    /// averages from 2026: close enough for handing out coins, not for bookkeeping.
    /// </summary>
    public static class Money
    {
        private static readonly Dictionary<string, double> Rates = new(StringComparer.OrdinalIgnoreCase)
        {
            ["USD"] = 1, ["EUR"] = 1.15, ["GBP"] = 1.34, ["JPY"] = 0.0062, ["CHF"] = 1.24, ["AUD"] = 0.70,
            ["CAD"] = 0.71, ["CNY"] = 0.148, ["HKD"] = 0.128, ["NZD"] = 0.58, ["KRW"] = 0.00067, ["INR"] = 0.0105,
            ["BRL"] = 0.195, ["RUB"] = 0.013, ["MXN"] = 0.058, ["ARS"] = 0.00068, ["BOB"] = 0.126, ["CLP"] = 0.00108,
            ["COP"] = 0.00028, ["PEN"] = 0.29, ["UYU"] = 0.025, ["PYG"] = 0.00016, ["CRC"] = 0.0022, ["GTQ"] = 0.131,
            ["HNL"] = 0.0376, ["DOP"] = 0.0168, ["NIO"] = 0.0273, ["SEK"] = 0.105, ["NOK"] = 0.104, ["DKK"] = 0.154,
            ["PLN"] = 0.268, ["THB"] = 0.030, ["IDR"] = 0.000056, ["CZK"] = 0.0475, ["HUF"] = 0.0032, ["ILS"] = 0.336,
            ["ISK"] = 0.0080, ["MYR"] = 0.246, ["PHP"] = 0.0163, ["RON"] = 0.219, ["SGD"] = 0.777, ["TRY"] = 0.0214,
            ["TWD"] = 0.0313, ["ZAR"] = 0.061, ["AED"] = 0.272, ["SAR"] = 0.267, ["VND"] = 0.000038,
        };

        private static readonly Dictionary<string, string> Symbols = new(StringComparer.OrdinalIgnoreCase)
        {
            ["$"] = "USD", ["US$"] = "USD", ["CA$"] = "CAD", ["C$"] = "CAD", ["A$"] = "AUD", ["AU$"] = "AUD",
            ["NZ$"] = "NZD", ["HK$"] = "HKD", ["NT$"] = "TWD", ["S$"] = "SGD", ["SG$"] = "SGD", ["MX$"] = "MXN",
            ["R$"] = "BRL", ["€"] = "EUR", ["£"] = "GBP", ["¥"] = "JPY", ["￥"] = "JPY", ["JP¥"] = "JPY", ["CN¥"] = "CNY",
            ["₩"] = "KRW", ["₹"] = "INR", ["₱"] = "PHP", ["₫"] = "VND", ["₪"] = "ILS", ["₽"] = "RUB", ["₺"] = "TRY",
            ["฿"] = "THB", ["zł"] = "PLN", ["Kč"] = "CZK", ["Ft"] = "HUF", ["RM"] = "MYR", ["Rp"] = "IDR",
            ["R"] = "ZAR", ["S/"] = "PEN", ["lei"] = "RON",
        };

        private static readonly Regex Number = new(@"\d(?:[\d.,'’\s]*\d)?", RegexOptions.Compiled);

        /// <summary>False when it isn't an amount of money in a currency we know.</summary>
        public static bool TryUsd(string? text, out double usd)
        {
            usd = 0;
            var s = (text ?? string.Empty).Replace('\u00A0', ' ').Replace('\u202F', ' ').Trim();
            var n = Number.Match(s);
            if (!n.Success) return false;
            var unit = (s[..n.Index] + s[(n.Index + n.Length)..]).Trim().TrimEnd('.');
            if (!Symbols.TryGetValue(unit, out var code)) code = unit;
            if (!Rates.TryGetValue(code, out var rate)) return false;
            if (!TryNumber(n.Value, out var amount) || amount <= 0) return false;
            usd = amount * rate;
            return true;
        }

        // "1,234.50", "1.234,50", "5,00", "5.000" (five thousand), "1 000".
        private static bool TryNumber(string s, out double value)
        {
            s = Regex.Replace(s, @"[\s'’]", "");
            int at = s.LastIndexOfAny(new[] { '.', ',' });
            if (at >= 0)
            {
                char sep = s[at];
                bool both = s.Contains('.') && s.Contains(',');
                bool isDecimal = both ? s.Count(c => c == sep) == 1
                                      : s.Count(c => c == sep) == 1 && s.Length - at - 1 != 3;
                var digits = s.Replace(".", "").Replace(",", "");
                s = isDecimal ? digits[..^(s.Length - at - 1)] + "." + s[(at + 1)..] : digits;
            }
            return double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        }
    }
}
