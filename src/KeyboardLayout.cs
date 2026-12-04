using System;

internal static class KeyboardLayout
{
    public const int MaxTextLength = 20000;

    const string English = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>";
    const string Russian = "ёйцукенгшщзхъфывапролджэячсмитьбюЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ";

    public static string ConvertSelection(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        bool hasEnglish = false, hasRussian = false;
        foreach (char character in text)
        {
            if (IsEnglishLetter(character)) hasEnglish = true;
            else if (Russian.Contains(character)) hasRussian = true;
            else if (char.IsLetter(character)) return text;
            if (hasEnglish && hasRussian) return text;
        }
        if (!hasEnglish && !hasRussian) return text;

        char[] result = text.ToCharArray();
        for (int i = 0; i < result.Length; i++)
        {
            char character = text[i];
            int mapped = (hasEnglish ? English : Russian).IndexOf(character);
            if (mapped < 0) continue;

            // Ambiguous keys only turn into letters inside an English word fragment.
            if (hasEnglish && !IsEnglishLetter(character)
                && (i == 0 || i == text.Length - 1 || !IsEnglishLetter(text[i - 1]) || !IsEnglishLetter(text[i + 1])))
                continue;

            result[i] = (hasEnglish ? Russian : English)[mapped];
        }
        return new string(result);
    }

    static bool IsEnglishLetter(char character) => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    public static bool TryReplaceExactSelection(string document, string value, string before, string selection,
        string after, string replacement, out string updated)
    {
        updated = null;
        if (value == null || value.Length > MaxTextLength || value.Contains('\0') || value != document
            || before == null || after == null || string.IsNullOrEmpty(selection) || replacement?.Length != selection.Length
            || replacement.Contains('\0') || replacement == selection || string.Concat(before, selection, after) != value)
            return false;

        updated = string.Concat(before, replacement, after);
        return true;
    }
}
