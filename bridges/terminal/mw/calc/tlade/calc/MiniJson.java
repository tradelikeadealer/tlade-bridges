// TLADe — Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave): MiniJson, one of its public classes, in
// its own file as Java requires.
// Objects are insertion-ordered maps (LinkedHashMap, as the C# Dictionary enumerates), arrays ArrayList, numbers Double,
// true / false Boolean, null null.
package tlade.calc;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** A small JSON reader (objects, arrays, numbers, strings, true/false/null): no extra assembly to reference. */
public final class MiniJson
{
    private MiniJson() { }

    public static Double num(Map<String, Object> o, String k)
    {
        Object v;
        return o != null && (v = o.get(k)) instanceof Double ? (Double) v : null;
    }

    public static Object parse(String s) { int[] i = { 0 }; return value(s, i); }

    private static void ws(String s, int[] i) { while (i[0] < s.length() && DotNet.isWhiteSpace(s.charAt(i[0]))) i[0]++; }

    // string.CompareOrdinal(s, i, word, 0, word.Length) == 0: the whole word at i (false past the end of s)
    private static boolean at(String s, int i, String word) { return s.regionMatches(i, word, 0, word.length()); }

    private static Object value(String s, int[] i)
    {
        ws(s, i);
        char c = s.charAt(i[0]);
        if (c == '{')
        {
            Map<String, Object> o = new LinkedHashMap<>(); i[0]++; ws(s, i);
            if (s.charAt(i[0]) == '}') { i[0]++; return o; }
            while (true)
            {
                ws(s, i); String k = str(s, i); ws(s, i); i[0]++;   // ':'
                o.put(k, value(s, i)); ws(s, i);
                if (s.charAt(i[0]++) == '}') return o;
            }
        }
        if (c == '[')
        {
            List<Object> a = new ArrayList<>(); i[0]++; ws(s, i);
            if (s.charAt(i[0]) == ']') { i[0]++; return a; }
            while (true)
            {
                a.add(value(s, i)); ws(s, i);
                if (s.charAt(i[0]++) == ']') return a;
            }
        }
        if (c == '"') return str(s, i);
        if (at(s, i[0], "true")) { i[0] += 4; return true; }
        if (at(s, i[0], "false")) { i[0] += 5; return false; }
        if (at(s, i[0], "null")) { i[0] += 4; return null; }
        int st = i[0];
        while (i[0] < s.length() && "+-0123456789.eE".indexOf(s.charAt(i[0])) >= 0) i[0]++;
        return parseDouble(s.substring(st, i[0]));
    }

    /** double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture) for the characters scanned above. */
    private static double parseDouble(String t)
    {
        // Java accepts a trailing 'd'/'f' and hex forms; neither can reach here (only +-0123456789.eE are scanned).
        if (t.isEmpty()) throw new NumberFormatException("The input string '' was not in a correct format.");
        return Double.parseDouble(t);
    }

    private static String str(String s, int[] i)
    {
        StringBuilder sb = new StringBuilder(); i[0]++;   // opening quote
        while (s.charAt(i[0]) != '"')
        {
            if (s.charAt(i[0]) == '\\')
            {
                i[0]++;
                char e = s.charAt(i[0]);
                if (e == 'u') { sb.append((char) Integer.parseInt(s.substring(i[0] + 1, i[0] + 5), 16)); i[0] += 4; }
                else sb.append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e == 'b' ? '\b' : e == 'f' ? '\f' : e);
            }
            else sb.append(s.charAt(i[0]));
            i[0]++;
        }
        i[0]++;
        return sb.toString();
    }
}
