namespace Gymnast_Tool_Suite.Core;

internal static class Arithmetic
{
    public static bool Integer(string? text, out int result)
    {
        result = 0;
        if (!TryRead(text, out double value) || value != Math.Truncate(value) ||
            value is < int.MinValue or > int.MaxValue) return false;
        result = (int)value;
        return true;
    }

    public static bool TryRead(string? text, out double value)
    {
        value = 0;
        if (text is not { Length: > 0 and <= 512 }) return false;
        int i = 0;
        char Peek() => i < text.Length ? text[i] : '\0';
        bool Take(char op)
        {
            while (char.IsWhiteSpace(Peek())) i++;
            if (Peek() != op) return false;
            i++;
            return true;
        }
        double Factor(int depth)
        {
            if (depth > 48) return double.NaN;
            if (Take('-')) return -Factor(depth + 1);
            if (Take('+')) return Factor(depth + 1);
            if (Take('('))
            {
                double inner = Sum(depth + 1);
                return Take(')') ? inner : double.NaN;
            }
            int start = i;
            while (char.IsAsciiDigit(Peek()) || Peek() == '.') i++;
            if (Peek() is 'e' or 'E')
            {
                i++;
                if (Peek() is '+' or '-') i++;
                while (char.IsAsciiDigit(Peek())) i++;
            }
            return double.TryParse(text.AsSpan(start, i - start), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : double.NaN;
        }
        double Product(int depth)
        {
            double n = Factor(depth);
            while (true)
            {
                if (Take('*')) n *= Factor(depth);
                else if (Take('/')) n /= Factor(depth);
                else return n;
            }
        }
        double Sum(int depth)
        {
            double n = Product(depth);
            while (true)
            {
                if (Take('+')) n += Product(depth);
                else if (Take('-')) n -= Product(depth);
                else return n;
            }
        }
        value = Sum(0);
        return i == text.Length && double.IsFinite(value);
    }
}
