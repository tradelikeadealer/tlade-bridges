// TLADe — the .NET semantics the C# calc library relies on, written once for its Java copy (MotiveWave).
//
// Not a port of a terminal file: the C# files (tools/indicatorV3/calc/*.cs) read these behaviours from the .NET runtime
// (net10.0, where their golden harnesses run), and the Java copy must reproduce them exactly:
//   - double.CompareTo / double.Equals / Dictionary<double,..> keys (-0.0 == 0.0, NaN == NaN, NaN sorts first);
//   - Math.Round (banker's rounding, MidpointRounding.ToEven) and MidpointRounding.AwayFromZero;
//   - List<T>.Sort(Comparison<T>): the runtime's introspective sort, which is NOT stable (ArraySortHelper<T>);
//   - LINQ OrderBy / OrderByDescending: stable;
//   - DateTime arithmetic on the proleptic Gregorian calendar, UTC (no time-zone data anywhere);
//   - Convert.ToDouble(object), string.Format of an object, char.IsWhiteSpace.
// Package-private: the library's own helper, not part of its API.
package tlade.calc;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Comparator;
import java.util.List;
import java.util.Map;
import java.util.NoSuchElementException;
import java.util.function.ToDoubleFunction;
import java.util.function.ToLongFunction;

final class DotNet
{
    private DotNet() { }

    // ── double comparison and equality as .NET ──────────────────────────────────────────────────────────
    /** double.CompareTo: -0.0 equals 0.0, NaN is less than every number and equal to NaN. */
    static int compare(double a, double b)
    {
        if (a < b) return -1;
        if (a > b) return 1;
        if (a == b) return 0;
        if (Double.isNaN(a)) return Double.isNaN(b) ? 0 : -1;
        return 1;
    }

    /** double.Equals (EqualityComparer&lt;double&gt;.Default): == plus NaN equal to NaN. */
    static boolean equal(double a, double b) { return a == b || (Double.isNaN(a) && Double.isNaN(b)); }

    /** A double as a hash key with .NET's equality: -0.0 folded into 0.0 (Java's Double.equals tells them apart). */
    static Double key(double x) { return x == 0.0 ? 0.0 : x; }

    /** List&lt;double&gt;.Contains. */
    static boolean contains(List<Double> list, double v) { for (Double d : list) if (equal(d, v)) return true; return false; }

    /** List&lt;double&gt;.IndexOf. */
    static int indexOf(List<Double> list, double v) { for (int i = 0; i < list.size(); i++) if (equal(list.get(i), v)) return i; return -1; }

    // ── rounding ────────────────────────────────────────────────────────────────────────────────────────
    /** Math.Round(x): to the nearest integer, ties to even. */
    static double round(double x) { return Math.rint(x); }

    /** Math.Round(x, digits): .NET scales by 10^digits, rounds to even, scales back (when |x| &lt; 1e16). */
    static double round(double x, int digits)
    {
        if (Math.abs(x) < 1e16)
        {
            double power10 = Math.pow(10, digits);
            x *= power10;
            x = Math.rint(x);
            x /= power10;
        }
        return x;
    }

    /** Math.Round(x, MidpointRounding.AwayFromZero). */
    static double roundAwayFromZero(double x)
    {
        if (Double.isNaN(x) || Double.isInfinite(x)) return x;
        double f = Math.floor(x), diff = x - f;     // exact for every double
        if (diff > 0.5) return f + 1;
        if (diff < 0.5) return f;
        return x > 0 ? f + 1 : f;
    }

    // ── sorting ─────────────────────────────────────────────────────────────────────────────────────────
    /** LINQ OrderBy(key) on a double key: stable, .NET's double ordering. */
    static <T> List<T> orderBy(Collection<T> src, ToDoubleFunction<T> key)
    {
        List<T> o = new ArrayList<>(src);
        o.sort((a, b) -> compare(key.applyAsDouble(a), key.applyAsDouble(b)));
        return o;
    }

    /** LINQ OrderByDescending(key) on a double key: stable (equal keys keep their order). */
    static <T> List<T> orderByDescending(Collection<T> src, ToDoubleFunction<T> key)
    {
        List<T> o = new ArrayList<>(src);
        o.sort((a, b) -> compare(key.applyAsDouble(b), key.applyAsDouble(a)));
        return o;
    }

    /** LINQ OrderBy / OrderByDescending on a long key: stable. */
    static <T> List<T> orderByLong(Collection<T> src, ToLongFunction<T> key, boolean descending)
    {
        List<T> o = new ArrayList<>(src);
        o.sort(descending ? (a, b) -> Long.compare(key.applyAsLong(b), key.applyAsLong(a)) : (a, b) -> Long.compare(key.applyAsLong(a), key.applyAsLong(b)));
        return o;
    }

    /**
     * List&lt;T&gt;.Sort(Comparison&lt;T&gt;) exactly as the .NET runtime does it (ArraySortHelper&lt;T&gt;.IntrospectiveSort):
     * insertion sort up to 16 elements, median-of-three quicksort, heapsort past the depth limit. Not stable: equal
     * elements end in the order this algorithm leaves them, which the C# results depend on.
     */
    static <T> void listSort(List<T> list, Comparator<? super T> comparer)
    {
        int n = list.size();
        if (n > 1)
        {
            @SuppressWarnings("unchecked") T[] keys = (T[]) list.toArray();
            introSort(keys, 0, n, 2 * (log2(n) + 1), comparer);
            for (int i = 0; i < n; i++) list.set(i, keys[i]);
        }
    }

    private static int log2(int v) { return 31 - Integer.numberOfLeadingZeros(v); }

    private static <T> void introSort(T[] keys, int lo, int length, int depthLimit, Comparator<? super T> comparer)
    {
        int partitionSize = length;
        while (partitionSize > 1)
        {
            if (partitionSize <= 16)
            {
                if (partitionSize == 2) { swapIfGreater(keys, comparer, lo, lo + 1); return; }
                if (partitionSize == 3)
                {
                    swapIfGreater(keys, comparer, lo, lo + 1);
                    swapIfGreater(keys, comparer, lo, lo + 2);
                    swapIfGreater(keys, comparer, lo + 1, lo + 2);
                    return;
                }
                insertionSort(keys, lo, partitionSize, comparer);
                return;
            }
            if (depthLimit == 0) { heapSort(keys, lo, partitionSize, comparer); return; }
            depthLimit--;
            int p = pickPivotAndPartition(keys, lo, partitionSize, comparer);
            introSort(keys, lo + p + 1, partitionSize - (p + 1), depthLimit, comparer);
            partitionSize = p;
        }
    }

    private static <T> void swapIfGreater(T[] keys, Comparator<? super T> comparer, int i, int j)
    {
        if (comparer.compare(keys[i], keys[j]) > 0) { T k = keys[i]; keys[i] = keys[j]; keys[j] = k; }
    }

    private static <T> void swap(T[] a, int i, int j) { T t = a[i]; a[i] = a[j]; a[j] = t; }

    private static <T> int pickPivotAndPartition(T[] keys, int lo, int length, Comparator<? super T> comparer)
    {
        int hi = length - 1;
        int middle = hi >> 1;
        swapIfGreater(keys, comparer, lo, lo + middle);
        swapIfGreater(keys, comparer, lo, lo + hi);
        swapIfGreater(keys, comparer, lo + middle, lo + hi);
        T pivot = keys[lo + middle];
        swap(keys, lo + middle, lo + hi - 1);
        int left = 0, right = hi - 1;
        while (left < right)
        {
            while (comparer.compare(keys[lo + ++left], pivot) < 0) { }
            while (comparer.compare(pivot, keys[lo + --right]) < 0) { }
            if (left >= right) break;
            swap(keys, lo + left, lo + right);
        }
        if (left != hi - 1) swap(keys, lo + left, lo + hi - 1);
        return left;
    }

    private static <T> void heapSort(T[] keys, int lo, int n, Comparator<? super T> comparer)
    {
        for (int i = n >> 1; i >= 1; i--) downHeap(keys, lo, i, n, comparer);
        for (int i = n; i > 1; i--)
        {
            swap(keys, lo, lo + i - 1);
            downHeap(keys, lo, 1, i - 1, comparer);
        }
    }

    private static <T> void downHeap(T[] keys, int lo, int i, int n, Comparator<? super T> comparer)
    {
        T d = keys[lo + i - 1];
        while (i <= n / 2)
        {
            int child = 2 * i;
            if (child < n && comparer.compare(keys[lo + child - 1], keys[lo + child]) < 0) child++;
            if (!(comparer.compare(d, keys[lo + child - 1]) < 0)) break;
            keys[lo + i - 1] = keys[lo + child - 1];
            i = child;
        }
        keys[lo + i - 1] = d;
    }

    private static <T> void insertionSort(T[] keys, int lo, int length, Comparator<? super T> comparer)
    {
        for (int i = 0; i < length - 1; i++)
        {
            T t = keys[lo + i + 1];
            int j = i;
            while (j >= 0 && comparer.compare(t, keys[lo + j]) < 0)
            {
                keys[lo + j + 1] = keys[lo + j];
                j--;
            }
            keys[lo + j + 1] = t;
        }
    }

    // ── DateTime, UTC, proleptic Gregorian: pure arithmetic ─────────────────────────────────────────────
    static final long DAY_MS = 86400000L;

    /** Days since 1970-01-01 of a civil date (month 1-12). */
    static long daysFromCivil(int y, int m, int d)
    {
        y -= m <= 2 ? 1 : 0;
        long era = Math.floorDiv(y, 400);
        long yoe = y - era * 400;
        long doy = (153L * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1;
        long doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }

    /** { year, month 1-12, day } of a day count since 1970-01-01. */
    static int[] civilFromDays(long z)
    {
        z += 719468;
        long era = Math.floorDiv(z, 146097);
        long doe = z - era * 146097;
        long yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        long y = yoe + era * 400;
        long doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        long mp = (5 * doy + 2) / 153;
        long d = doy - (153 * mp + 2) / 5 + 1;
        long m = mp < 10 ? mp + 3 : mp - 9;
        return new int[] { (int) (y + (m <= 2 ? 1 : 0)), (int) m, (int) d };
    }

    static boolean isLeap(int y) { return (y % 4 == 0 && y % 100 != 0) || y % 400 == 0; }

    static int daysInMonth(int y, int m)
    {
        switch (m)
        {
            case 2: return isLeap(y) ? 29 : 28;
            case 4: case 6: case 9: case 11: return 30;
            default: return 31;
        }
    }

    /** new DateTime(y, m, d, h, 0, 0, DateTimeKind.Utc) - Epoch, in ms; throws as the constructor on an invalid date. */
    static long utcMs(int y, int m, int d, int h)
    {
        if (y < 1 || y > 9999 || m < 1 || m > 12 || d < 1 || d > daysInMonth(y, m) || h < 0 || h > 23)
            throw new IllegalArgumentException("Year, Month, and Day parameters describe an un-representable DateTime.");
        return daysFromCivil(y, m, d) * DAY_MS + h * 3600000L;
    }

    /** DateTime.DayOfWeek of a day count since 1970-01-01: Sunday = 0. */
    static int dayOfWeek(long days) { return (int) Math.floorMod(days + 4, 7L); }

    /** DateTime.ToString("yyyy-MM-dd"). */
    static String formatDate(int y, int m, int d)
    {
        char[] c = new char[10];
        c[0] = (char) ('0' + (y / 1000) % 10); c[1] = (char) ('0' + (y / 100) % 10); c[2] = (char) ('0' + (y / 10) % 10); c[3] = (char) ('0' + y % 10);
        c[4] = '-'; c[5] = (char) ('0' + m / 10); c[6] = (char) ('0' + m % 10);
        c[7] = '-'; c[8] = (char) ('0' + d / 10); c[9] = (char) ('0' + d % 10);
        return new String(c);
    }

    static String formatDays(long days) { int[] c = civilFromDays(days); return formatDate(c[0], c[1], c[2]); }

    /** DateTime.ParseExact(s, "yyyy-MM-dd", ...) as a day count since 1970-01-01; throws on any other shape. */
    static long parseDate(String s)
    {
        if (s == null || s.length() != 10 || s.charAt(4) != '-' || s.charAt(7) != '-') throw new IllegalArgumentException("String '" + s + "' was not recognized as a valid DateTime.");
        for (int i = 0; i < 10; i++) if (i != 4 && i != 7 && (s.charAt(i) < '0' || s.charAt(i) > '9')) throw new IllegalArgumentException("String '" + s + "' was not recognized as a valid DateTime.");
        int y = Integer.parseInt(s.substring(0, 4)), m = Integer.parseInt(s.substring(5, 7)), d = Integer.parseInt(s.substring(8, 10));
        if (y < 1 || m < 1 || m > 12 || d < 1 || d > daysInMonth(y, m)) throw new IllegalArgumentException("String '" + s + "' was not recognized as a valid DateTime.");
        return daysFromCivil(y, m, d);
    }

    // ── object conversions ──────────────────────────────────────────────────────────────────────────────
    /** Convert.ToDouble(object) for what MiniJson yields: null → 0, a number, a bool → 1 / 0, a string parsed (invariant). */
    static double toDouble(Object o)
    {
        if (o == null) return 0;
        if (o instanceof Double) return (Double) o;
        if (o instanceof Boolean) return ((Boolean) o) ? 1 : 0;
        if (o instanceof String) return Double.parseDouble(((String) o).trim());
        throw new ClassCastException("Unable to cast object of type '" + o.getClass().getName() + "' to type 'System.IConvertible'.");
    }

    /** An object as string.Format writes it (invariant culture for a number). */
    static String toStr(Object o)
    {
        if (o == null) return "";
        if (o instanceof String) return (String) o;
        if (o instanceof Boolean) return ((Boolean) o) ? "True" : "False";
        if (o instanceof Double) return doubleToString((Double) o);
        if (o instanceof List) return "System.Collections.Generic.List`1[System.Object]";
        if (o instanceof Map) return "System.Collections.Generic.Dictionary`2[System.String,System.Object]";
        return o.toString();
    }

    /** double.ToString() with the invariant culture: the shortest round-trip digits, "E+XX" from 1e17 or below 1e-4. */
    static String doubleToString(double d) { return doubleToString(d, '.'); }

    static String doubleToString(double d, char decimalSeparator)
    {
        if (Double.isNaN(d)) return "NaN";
        if (Double.isInfinite(d)) return d > 0 ? "Infinity" : "-Infinity";
        if (d == 0) return (1 / d < 0) ? "-0" : "0";
        java.math.BigDecimal b = new java.math.BigDecimal(Double.toString(Math.abs(d))).stripTrailingZeros();
        // Java's Double.toString never answers with one digit (5E-324 is "4.9E-324"); .NET does when one digit round-trips.
        if (b.precision() == 2)
        {
            java.math.BigDecimal one = b.round(new java.math.MathContext(1, java.math.RoundingMode.HALF_EVEN));
            if (Double.parseDouble(one.toString()) == Math.abs(d)) b = one.stripTrailingZeros();
        }
        String digits = b.unscaledValue().toString();
        int scale = digits.length() - b.scale();            // the decimal point sits after `scale` digits
        StringBuilder sb = new StringBuilder();
        if (d < 0) sb.append('-');
        int nMax = Math.max(digits.length(), 17);    // measured on net10.0: 1E+16 prints in full, 1E+17 does not
        if (scale > nMax || scale < -3)
        {
            sb.append(digits.charAt(0));
            if (digits.length() > 1) sb.append(decimalSeparator).append(digits, 1, digits.length());
            int e = scale - 1;
            sb.append('E').append(e < 0 ? '-' : '+');
            String es = Integer.toString(Math.abs(e));
            if (es.length() < 2) sb.append('0');
            sb.append(es);
        }
        else if (scale <= 0)
        {
            sb.append('0').append(decimalSeparator);
            for (int i = 0; i < -scale; i++) sb.append('0');
            sb.append(digits);
        }
        else if (scale >= digits.length())
        {
            sb.append(digits);
            for (int i = digits.length(); i < scale; i++) sb.append('0');
        }
        else sb.append(digits, 0, scale).append(decimalSeparator).append(digits, scale, digits.length());
        return sb.toString();
    }

    /** char.IsWhiteSpace. */
    static boolean isWhiteSpace(char c)
    {
        return (c >= '\t' && c <= '\r') || c == '\u0085' || Character.isSpaceChar(c);
    }

    /** dictionary[key]: KeyNotFoundException when absent. */
    static Object at(Map<String, Object> m, String key)
    {
        if (!m.containsKey(key)) throw new NoSuchElementException("The given key '" + key + "' was not present in the dictionary.");
        return m.get(key);
    }
}
