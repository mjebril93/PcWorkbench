using System.Globalization;

namespace PcWorkbench.Core.CommandBar;

/// <summary>
/// Tiny arithmetic evaluator for the command bar: + - * / % ^ and parentheses, decimals, "x" for times.
/// A hand-written parser, so nothing in the text is ever executed.
/// </summary>
public static class Calculator
{
    public static bool LooksLikeMath(string text)
    {
        string t = text.Trim().TrimStart('=');
        return t.Length >= 3 && t.Any(char.IsDigit) && t.IndexOfAny(['+', '-', '*', '/', '^', '%', 'x', '×', '÷'], 1) > 0
               && t.All(c => char.IsDigit(c) || " .,+-*/^%()x×÷".Contains(c));
    }

    public static double? Evaluate(string text)
    {
        string t = text.Trim().TrimStart('=').Replace('x', '*').Replace('×', '*').Replace('÷', '/').Replace(",", "");
        int pos = 0;
        try
        {
            double v = Expr(t, ref pos);
            Skip(t, ref pos);
            return pos == t.Length && double.IsFinite(v) ? v : null;
        }
        catch (FormatException) { return null; }
    }

    public static string Format(double v) =>
        Math.Abs(v) >= 1e15 || (v != 0 && Math.Abs(v) < 1e-6) ? v.ToString("G6", CultureInfo.InvariantCulture)
        : Math.Round(v, 10).ToString("#,0.##########", CultureInfo.InvariantCulture);

    private static double Expr(string s, ref int p)
    {
        double v = Term(s, ref p);
        while (true)
        {
            Skip(s, ref p);
            if (p < s.Length && s[p] == '+') { p++; v += Term(s, ref p); }
            else if (p < s.Length && s[p] == '-') { p++; v -= Term(s, ref p); }
            else return v;
        }
    }

    private static double Term(string s, ref int p)
    {
        double v = Power(s, ref p);
        while (true)
        {
            Skip(s, ref p);
            if (p < s.Length && s[p] == '*') { p++; v *= Power(s, ref p); }
            else if (p < s.Length && s[p] == '/') { p++; double d = Power(s, ref p); if (d == 0) throw new FormatException(); v /= d; }
            else if (p < s.Length && s[p] == '%') { p++; double d = Power(s, ref p); if (d == 0) throw new FormatException(); v %= d; }
            else return v;
        }
    }

    private static double Power(string s, ref int p)
    {
        double b = Unary(s, ref p);
        Skip(s, ref p);
        if (p < s.Length && s[p] == '^') { p++; return Math.Pow(b, Power(s, ref p)); } // right-associative
        return b;
    }

    private static double Unary(string s, ref int p)
    {
        Skip(s, ref p);
        if (p < s.Length && s[p] == '-') { p++; return -Unary(s, ref p); }
        if (p < s.Length && s[p] == '+') { p++; return Unary(s, ref p); }
        if (p < s.Length && s[p] == '(')
        {
            p++;
            double v = Expr(s, ref p);
            Skip(s, ref p);
            if (p >= s.Length || s[p] != ')') throw new FormatException();
            p++;
            return v;
        }
        int start = p;
        while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '.')) p++;
        if (start == p) throw new FormatException();
        return double.Parse(s[start..p], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    private static void Skip(string s, ref int p)
    {
        while (p < s.Length && s[p] == ' ') p++;
    }
}
