using System.Globalization;

namespace Sefirah.Utils;

public static class ContactHelper
{
    private static readonly string[] PlaceholderColors =
    [
        "#FF6B6B", "#4ECDC4", "#45B7D1", "#96CEB4", "#FFEAA7",
        "#DDA0DD", "#98D8C8", "#F7DC6F", "#BB8FCE", "#85C1E9",
        "#F8C471", "#82E0AA", "#F1948A", "#85C1E9", "#D7BDE2",
        "#A9DFBF", "#F9E79F", "#AED6F1", "#FADBD8", "#D5DBDB"
    ];

    private static readonly char[] InitialSeparator = [' ', '\t', '\n', '\r'];

    public static string GetPlaceholderColorHex(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return PlaceholderColors[0];
        }

        var hash = StringComparer.Ordinal.GetHashCode(key);
        var index = (int)((uint)hash % (uint)PlaceholderColors.Length);
        return PlaceholderColors[index];
    }

    public static string GetInitials(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || PhoneNumberUtils.IsPhoneNumber(displayName))
        {
            return string.Empty;
        }

        // Whole characters as people see them. An emoji is two or more chars, and half of one isn't valid text.
        var initials = displayName.Split(InitialSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => StringInfo.GetNextTextElement(word))
            .ToList();

        // "Maa ❤️" is M, but a name of only emoji still gets its first one.
        var letters = initials.Where(initial => char.IsLetterOrDigit(initial, 0)).Take(2).ToList();
        return letters.Count > 0 ? string.Concat(letters).ToUpperInvariant() : initials.FirstOrDefault() ?? string.Empty;
    }
}
