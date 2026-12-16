using System.Globalization;
using System.Text;

namespace Hogsmeade.Server.Modules.Auth;

public sealed record NicknameValidationResult(bool IsValid, string? DisplayName = null, string? Error = null, string? Message = null);

public sealed class NicknameModerator
{
    private const int MaxDisplayNameLength = 64;

    // Baseline substring filter: may match inside longer words (e.g. foreign surnames).
    private static readonly string[] ForbiddenCyrillicStems =
    [
        "хуй", "хуя", "хуе", "хуё", "хуи",
        "пизд", "бляд", "блят",
        "ебат", "ебал", "еба", "ебуч", "ебис",
        "сука", "сучк", "мудак", "мудил", "долбоеб",
        "гандон", "гондон", "пидор", "пидар", "педик",
        "нацист", "гитлер",
    ];

    private static readonly string[] ForbiddenLatinStems =
    [
        "huy", "hui", "huj", "huila",
        "pizd", "blyad", "bljat", "blyat",
        "ebat", "ebal", "ebuch", "ebis",
        "suka", "sucka", "pidor", "pidar",
        "mudak", "dolboeb", "gandon", "gondon", "pedik",
        "fuck", "shit", "bitch", "cunt", "nigger", "faggot",
        "hitler", "nazi", "nazist", "whore", "slut",
    ];

    public NicknameValidationResult Validate(string? rawDisplayName)
    {
        var displayName = Sanitize(rawDisplayName);
        if (string.IsNullOrEmpty(displayName))
        {
            return new NicknameValidationResult(
                false,
                Error: "invalid_nickname",
                Message: "Ник не может быть пустым.");
        }

        BuildModerationForms(displayName, out var cyrillic, out var latin);
        if (ContainsAny(cyrillic, ForbiddenCyrillicStems) || ContainsAny(latin, ForbiddenLatinStems))
        {
            return new NicknameValidationResult(
                false,
                Error: "forbidden_nickname",
                Message: "Ник содержит запрещённые слова. Выберите другой ник.");
        }

        return new NicknameValidationResult(true, DisplayName: displayName);
    }

    private static string? Sanitize(string? rawDisplayName)
    {
        if (string.IsNullOrWhiteSpace(rawDisplayName))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(rawDisplayName.Length, MaxDisplayNameLength));
        var pendingSpace = false;
        for (var i = 0; i < rawDisplayName.Length; i++)
        {
            var c = rawDisplayName[i];
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                continue;
            }

            var charCount = 1;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= rawDisplayName.Length || !char.IsLowSurrogate(rawDisplayName[i + 1]))
                {
                    continue;
                }

                charCount = 2;
            }
            else if (char.IsLowSurrogate(c))
            {
                continue;
            }

            var spaceCount = pendingSpace ? 1 : 0;
            if (builder.Length + spaceCount + charCount > MaxDisplayNameLength)
            {
                break;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (charCount == 2)
            {
                builder.Append(rawDisplayName[++i]);
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    private static void BuildModerationForms(string displayName, out string cyrillic, out string latin)
    {
        var cyrillicBuilder = new StringBuilder(displayName.Length);
        var latinBuilder = new StringBuilder(displayName.Length);

        foreach (var raw in displayName)
        {
            var c = char.ToLowerInvariant(raw);
            if (c == 'ё')
            {
                c = 'е';
            }

            AppendCollapsed(cyrillicBuilder, MapToCyrillic(c));
            AppendLatin(latinBuilder, c);
        }

        cyrillic = cyrillicBuilder.ToString();
        latin = latinBuilder.ToString();
    }

    private static char MapToCyrillic(char c) => c switch
    {
        'a' => 'а',
        'b' => 'в',
        'c' => 'с',
        'e' => 'е',
        'h' => 'н',
        'k' => 'к',
        'm' => 'м',
        'o' => 'о',
        'p' => 'р',
        't' => 'т',
        'u' => 'у',
        'x' => 'х',
        'y' => 'у',
        '0' => 'о',
        '1' => 'и',
        '3' => 'е',
        '4' => 'а',
        '5' => 'с',
        '6' => 'б',
        '7' => 'т',
        '8' => 'в',
        '@' => 'а',
        '$' => 'с',
        _ => c,
    };

    private static void AppendLatin(StringBuilder builder, char c)
    {
        switch (c)
        {
            case 'а': builder.Append('a'); break;
            case 'б': builder.Append('b'); break;
            case 'в': builder.Append('v'); break;
            case 'г': builder.Append('g'); break;
            case 'д': builder.Append('d'); break;
            case 'е': builder.Append('e'); break;
            case 'ж': builder.Append("zh"); break;
            case 'з': builder.Append('z'); break;
            case 'и': case 'й': builder.Append('i'); break;
            case 'к': builder.Append('k'); break;
            case 'л': builder.Append('l'); break;
            case 'м': builder.Append('m'); break;
            case 'н': builder.Append('n'); break;
            case 'о': builder.Append('o'); break;
            case 'п': builder.Append('p'); break;
            case 'р': builder.Append('r'); break;
            case 'с': builder.Append('s'); break;
            case 'т': builder.Append('t'); break;
            case 'у': builder.Append('u'); break;
            case 'ф': builder.Append('f'); break;
            case 'х': builder.Append('h'); break;
            case 'ц': builder.Append('c'); break;
            case 'ч': builder.Append("ch"); break;
            case 'ш': builder.Append("sh"); break;
            case 'щ': builder.Append('s'); break;
            case 'ы': builder.Append('y'); break;
            case 'э': builder.Append('e'); break;
            case 'ю': builder.Append('u'); break;
            case 'я': builder.Append("ya"); break;
            case 'ъ': case 'ь': break;
            case '0': AppendCollapsed(builder, 'o'); break;
            case '1': AppendCollapsed(builder, 'i'); break;
            case '3': AppendCollapsed(builder, 'e'); break;
            case '4': AppendCollapsed(builder, 'a'); break;
            case '5': AppendCollapsed(builder, 's'); break;
            case '6': case '8': AppendCollapsed(builder, 'b'); break;
            case '7': AppendCollapsed(builder, 't'); break;
            case '@': AppendCollapsed(builder, 'a'); break;
            case '$': AppendCollapsed(builder, 's'); break;
            default:
                if (char.IsLetterOrDigit(c))
                {
                    AppendCollapsed(builder, c);
                }

                break;
        }
    }

    private static void AppendCollapsed(StringBuilder builder, char c)
    {
        if (!char.IsLetterOrDigit(c))
        {
            return;
        }

        if (builder.Length > 0 && builder[^1] == c)
        {
            return;
        }

        builder.Append(c);
    }

    private static bool ContainsAny(string normalized, string[] stems)
    {
        foreach (var stem in stems)
        {
            if (normalized.Contains(stem, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
