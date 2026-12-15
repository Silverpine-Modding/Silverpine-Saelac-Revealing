#nullable enable

using System;
using System.Text;

namespace SilverpineMods.Revealing;

internal static class PromptText
{
    // Keep one record per line. Already-normalized strings need no allocation.
    internal static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        int i = 0;
        while (i < value!.Length)
        {
            char c = value[i];
            if (char.IsWhiteSpace(c) && (c != ' ' || i == 0 || i + 1 == value.Length ||
                char.IsWhiteSpace(value[i + 1]))) break;
            i++;
        }
        if (i == value.Length) return value;

        var result = new StringBuilder(value.Length).Append(value, 0, i);
        bool space = false;
        for (; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space && result.Length > 0) result.Append(' ');
            result.Append(c);
            space = false;
        }
        return result.ToString();
    }

    // Input is normalized when the pack is loaded. Substitute original tokens
    // only: a player's literal name must not be interpreted as another token.
    internal static string Expand(string text, string name, string he, string him, string his)
    {
        StringBuilder? result = null;
        int start = 0;
        for (int i = text.IndexOf('%'); i >= 0; i = text.IndexOf('%', i + 1))
        {
            string replacement;
            int length;
            bool pronoun = true;
            if (Matches(text, i, "%NAME%")) { replacement = name; length = 6; pronoun = false; }
            else if (Matches(text, i, "%HE%")) { replacement = he; length = 4; }
            else if (Matches(text, i, "%HIM%")) { replacement = him; length = 5; }
            else if (Matches(text, i, "%HIS%")) { replacement = his; length = 5; }
            else continue;

            result ??= new StringBuilder(text.Length);
            result.Append(text, start, i - start);
            int previous = result.Length - 1;
            if (previous >= 0 && result[previous] == ' ') previous--;
            if (pronoun && replacement.Length > 0 && (previous < 0 || Terminal(result[previous])))
                result.Append(char.ToUpperInvariant(replacement[0])).Append(replacement, 1, replacement.Length - 1);
            else
                result.Append(replacement);
            start = i + length;
            i = start - 1;
        }
        return result == null ? text : result.Append(text, start, text.Length - start).ToString();
    }

    private static bool Matches(string text, int index, string token) =>
        text.Length - index >= token.Length &&
        string.CompareOrdinal(text, index, token, 0, token.Length) == 0;

    private static bool Terminal(char c) => c is '.' or '!' or '?';

    internal static void AddRow(ref StringBuilder? details, string wearer, string slot, string item, string description)
    {
        if (details == null)
            details = new StringBuilder(192).Append("Visible clothing details for ").Append(wearer)
                .Append(" (the player's character):");
        details.Append("\n- Wearer: ").Append(wearer).Append(" | Slot: ").Append(Normalize(slot))
            .Append(" | Item: ").Append(Normalize(item)).Append(" | Visible detail: ").Append(description);
        if (!Terminal(description[description.Length - 1])) details.Append('.');
    }

    internal static string Insert(string? original, string? playerName, StringBuilder details)
    {
        if (string.IsNullOrEmpty(original)) return details.ToString();
        // Find the player's closing delimiter, not a later mod's "(...)" suffix.
        int open = playerName?.Length ?? 0;
        if (original!.Length > open + 1 && original[open] == ' ' && original[open + 1] == '(' &&
            original.StartsWith(playerName ?? "", StringComparison.Ordinal))
        {
            int depth = 1;
            for (int i = open + 2; i < original.Length; i++)
            {
                if (original[i] == '(') depth++;
                if (original[i] != ')' || --depth != 0) continue;
                int end = i;
                while (end > open + 2 && char.IsWhiteSpace(original[end - 1])) end--;
                return new StringBuilder(original.Length + details.Length + 2)
                    .Append(original, 0, end).Append('\n').Append(details).Append('\n')
                    .Append(original, i, original.Length - i).ToString();
            }
        }
        return original + "\n" + details;
    }
}
