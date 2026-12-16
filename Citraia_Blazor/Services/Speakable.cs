using System.Globalization;
using System.Text.RegularExpressions;

namespace CitraiaBlazor.Services;

/// <summary>
/// Writing things the way they are said. A text-to-speech model reads what it is given: "16 Dec. 2026" comes out as
/// "sixteen deck", "R&amp;D" as nonsense and "pp. 12-15" as the letters p p. <see cref="Line"/> rewrites one line of plain
/// text into words the voice says well, dates, money, abbreviations and symbols; the shape of the text (what is a sentence,
/// where lines end) is left alone, so it can be applied line by line.
/// </summary>
public static class Speakable
{
    private static readonly string[] Months =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    private static readonly Dictionary<string, int> MonthNumber = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jan"] = 1, ["feb"] = 2, ["mar"] = 3, ["apr"] = 4, ["jun"] = 6, ["jul"] = 7, ["aug"] = 8, ["sep"] = 9, ["sept"] = 9,
        ["oct"] = 10, ["nov"] = 11, ["dec"] = 12,
    };

    // 16/12/2026 or 16.12.2026 (day first, as in the UK; month first only when the second number cannot be a month).
    private static readonly Regex NumericDate = new(@"(?<![\w/.])(\d{1,2})[/.](\d{1,2})[/.](\d{4})(?![\w/])");
    private static readonly Regex IsoDate = new(@"(?<![\w-])(\d{4})-(\d{2})-(\d{2})(?![\w-])");
    private static readonly Regex MonthAbbreviation = new(
        @"\b(Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sept|Sep|Oct|Nov|Dec)\.?(?=\s+\d{1,4}\b)"  // Dec 16, Dec. 2026
        + @"|(?<=\d\s)(Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sept|Sep|Oct|Nov|Dec)\b");       // 16 Dec (a full stop after it stays)
    private static readonly Regex Version = new(@"(?<![\w.])\d+(?:\.\d+){2,}(?![\w])");   // 0.3.47 or 192.168.0.1: say each dot
    private static readonly Regex Money = new(@"([$£€])\s?(\d[\d,]*)(?:\.(\d+))?(?:\s(thousand|million|billion|trillion)\b|(k|K|m|M|bn|BN|b|B)\b)?");
    private static readonly Regex Range = new(@"(?<![\w.-])(\d{1,4})\s?[-–]\s?(\d{1,4})(?![\w-])");

    private static readonly Dictionary<char, (string One, string Many, string CentOne, string CentMany)> Currency = new()
    {
        ['$'] = ("dollar", "dollars", "cent", "cents"),
        ['£'] = ("pound", "pounds", "penny", "pence"),
        ['€'] = ("euro", "euros", "cent", "cents"),
    };

    private static readonly Dictionary<string, string> Magnitude = new(StringComparer.OrdinalIgnoreCase)
    {
        ["k"] = "thousand", ["m"] = "million", ["bn"] = "billion", ["b"] = "billion",
    };

    private static readonly (Regex Pattern, string Words)[] Abbreviations =
    [
        (new Regex(@"\be\.g\.,?", RegexOptions.IgnoreCase), "for example,"),
        (new Regex(@"\bi\.e\.,?", RegexOptions.IgnoreCase), "that is,"),
        (new Regex(@"\betc\.(?=\s+[A-Z]|\s*$)"), "and so on."),
        (new Regex(@"\betc\."), "and so on"),
        (new Regex(@"\bvs\.?(?=\s)", RegexOptions.IgnoreCase), "versus"),
        (new Regex(@"\bapprox\.", RegexOptions.IgnoreCase), "approximately"),
        (new Regex(@"\bpp\.(?=\s*\d)"), "pages"),
        (new Regex(@"\bp\.(?=\s*\d)"), "page"),
        (new Regex(@"\bch\.(?=\s*\d)", RegexOptions.IgnoreCase), "chapter"),
        (new Regex(@"\bfig\.(?=\s*\d)", RegexOptions.IgnoreCase), "figure"),
        (new Regex(@"\bNo\.(?=\s*\d)"), "number"),
    ];

    private static string DateWords(int day, int month, string year, string original) =>
        day is >= 1 and <= 31 && month is >= 1 and <= 12 ? $"{day} {Months[month - 1]} {year}" : original;

    private static string NumericDateWords(Match m)
    {
        var first = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var second = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return second <= 12 ? DateWords(first, second, m.Groups[3].Value, m.Value) : DateWords(second, first, m.Groups[3].Value, m.Value);
    }

    private static string IsoDateWords(Match m) =>
        DateWords(int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            m.Groups[1].Value, m.Value);

    private static string MonthName(Match m)
    {
        var word = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return Months[MonthNumber[word] - 1];
    }

    private static string MoneyWords(Match m)
    {
        var (one, many, centOne, centMany) = Currency[m.Groups[1].Value[0]];
        var whole = m.Groups[2].Value;
        var fraction = m.Groups[3].Success ? m.Groups[3].Value : "";
        var magnitude = m.Groups[4].Success ? m.Groups[4].Value : m.Groups[5].Success && Magnitude.TryGetValue(m.Groups[5].Value, out var word) ? word : "";
        var number = whole + (fraction.Length > 0 ? "." + fraction : "");
        if (magnitude.Length > 0) return $"{number} {magnitude.ToLowerInvariant()} {many}";
        if (fraction.Length == 2)   // $1,234.56 is said as dollars and cents
        {
            var units = int.Parse(whole.Replace(",", ""), CultureInfo.InvariantCulture);
            var cents = int.Parse(fraction, CultureInfo.InvariantCulture);
            var parts = new List<string>();
            if (units > 0) parts.Add($"{whole} {(units == 1 ? one : many)}");
            if (cents > 0) parts.Add($"{cents} {(cents == 1 ? centOne : centMany)}");
            return parts.Count > 0 ? string.Join(" and ", parts) : $"0 {many}";
        }
        return $"{number} {(number == "1" ? one : many)}";
    }

    private static string RangeWords(Match m)
    {
        var first = m.Groups[1].Value;
        var second = m.Groups[2].Value;
        // Pages and years ("12-15", "1999-2004", "3-10"): the same number of digits (or one more after a single digit),
        // counting up. The groups of a phone number differ in length.
        var sameSize = first.Length == second.Length || (first.Length == 1 && second.Length == 2);
        return sameSize && int.Parse(first, CultureInfo.InvariantCulture) < int.Parse(second, CultureInfo.InvariantCulture)
            ? $"{first} to {second}"
            : m.Value;
    }

    /// <summary>One line of plain text with dates, money, abbreviations and symbols turned into words.</summary>
    public static string Line(string line)
    {
        line = NumericDate.Replace(line, NumericDateWords);
        line = IsoDate.Replace(line, IsoDateWords);
        line = MonthAbbreviation.Replace(line, MonthName);
        line = Money.Replace(line, MoneyWords);
        line = Version.Replace(line, m => m.Value.Replace(".", " point "));
        line = Range.Replace(line, RangeWords);
        foreach (var (pattern, words) in Abbreviations) line = pattern.Replace(line, words);
        line = Regex.Replace(line, @"\b([CF])#", "$1 sharp");
        line = Regex.Replace(line, @"\bC\+\+", "C plus plus");
        line = Regex.Replace(line, @"(?<!\w)\.NET\b", "dot net");
        line = Regex.Replace(line, @"(?<=\w)\s?&\s?(?=\w)|\s&\s", " and ");
        line = Regex.Replace(line, @"\b(about|around|roughly|approximately)\s+~(?=\d)", "$1 ", RegexOptions.IgnoreCase);
        line = Regex.Replace(line, @"~(?=\d)", "about ");
        line = Regex.Replace(line, @"\band/or\b", "and or", RegexOptions.IgnoreCase);
        line = Regex.Replace(line, @"\bCitraia\b", "Sitray-uh", RegexOptions.IgnoreCase);   // how the app's name is said
        line = Regex.Replace(line, @"#(?=\d)", "number ");
        line = Regex.Replace(line, @"\b24/7\b", "24 7");
        line = Regex.Replace(line, @"(?<=[A-Za-z0-9])_(?=[A-Za-z0-9])", " ");        // read_aloud: two words
        line = Regex.Replace(line, @"\s[—–-]\s|(?<=\w)[—–](?=\w)", ", ");            // a dash is a short pause
        return Regex.Replace(line, @"\s+", " ").Trim();
    }
}
