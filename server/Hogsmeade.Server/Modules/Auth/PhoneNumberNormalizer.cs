namespace Hogsmeade.Server.Modules.Auth;

public static class PhoneNumberNormalizer
{
    public static bool TryNormalize(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        Span<char> digits = stackalloc char[11];
        var count = 0;
        foreach (var c in input)
        {
            if (c is not (>= '0' and <= '9'))
            {
                continue;
            }

            if (count == digits.Length)
            {
                return false;
            }

            digits[count++] = c;
        }

        if (count == 10)
        {
            digits[..10].CopyTo(digits[1..]);
            digits[0] = '7';
            count = 11;
        }
        else if (count == 11)
        {
            if (digits[0] == '8')
            {
                digits[0] = '7';
            }
            else if (digits[0] != '7')
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (digits[1] is < '3' or > '9')
        {
            return false;
        }

        normalized = new string(digits[..count]);
        return true;
    }
}
