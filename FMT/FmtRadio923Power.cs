using System;
using System.Globalization;

// SI4463 Rev C, Rev 1.0, Fig 10, Class E reference board at 915 MHz.
// https://www.silabs.com/documents/public/data-sheets/Si4463-61-60-C.pdf#page=35
// Digitized estimates in hundredths of dBm, indexed by PA_PWR_LVL - 1.
// Retain digits for mW conversion. This is neither 923 MHz calibration nor EIRP.
internal static class Radio923Power
{
    private static readonly short[] Curve =
    {
        -2103, -1298, -861, -575, -354, -179, -33, 88, 198, 294, 381, 459, 532, 598, 660, 716,
        769, 820, 868, 913, 956, 996, 1034, 1070, 1106, 1140, 1172, 1204, 1234, 1263, 1290, 1316,
        1342, 1368, 1392, 1416, 1438, 1461, 1483, 1504, 1525, 1545, 1564, 1583, 1601, 1619, 1637, 1651,
        1668, 1683, 1699, 1713, 1727, 1740, 1754, 1766, 1778, 1790, 1802, 1812, 1823, 1832, 1841, 1849,
        1858, 1866, 1873, 1881, 1888, 1895, 1902, 1906, 1913, 1918, 1923, 1927, 1932, 1936, 1940, 1944,
        1949, 1952, 1955, 1959, 1963, 1966, 1968, 1971, 1974, 1977, 1980, 1982, 1985, 1986, 1989, 1990,
        1993, 1995, 1997, 1999, 2001, 2002, 2004, 2006, 2008, 2010, 2011, 2013, 2014, 2016, 2017, 2019,
        2019, 2021, 2022, 2023, 2024, 2026, 2027, 2028, 2029, 2031, 2032, 2033, 2033, 2035, 2035
    };

    internal static double Dbm(int level) =>
        level >= 1 && level <= Curve.Length ? Curve[level - 1] / 100.0 : double.NaN;

    internal static double Milliwatts(int level) => Math.Pow(10.0, Dbm(level) / 10.0);

    internal static string DbmText(int level)
    {
        double value = Dbm(level);
        return double.IsNaN(value) ? "—" : value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
    }

    internal static string MilliwattsText(int level)
    {
        double value = Milliwatts(level);
        if (double.IsNaN(value)) return "—";
        string format = value >= 99.5 ? "0" : value >= 1 ? "0.0" :
                        value >= 0.1 ? "0.00" : value >= 0.01 ? "0.000" : "0.0000";
        return value.ToString(format, CultureInfo.InvariantCulture);
    }

    internal static string Estimate(int level) => double.IsNaN(Dbm(level)) ? "—" :
        "≈ " + DbmText(level) + " dBm · " + MilliwattsText(level) + " mW";
}

