using System.Text;

namespace Nrtk;

// Godot's text columns count Unicode characters, while C# string offsets count UTF-16 units.
internal static class VoiceText
{
    internal static int Length(string text) => text.EnumerateRunes().Count();
    private static int Offset(string text, int column) => text.EnumerateRunes().Take(column).Sum(r => r.Utf16SequenceLength);
    internal static string Before(string text, int column) => text[..Offset(text, column)];
    internal static string After(string text, int column) => text[Offset(text, column)..];
    internal static string SingleLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    internal static string Separate(string speech, string left, string right)
    {
        string text = speech.Trim();
        if (text.Length == 0) return "";
        const string closing = ",.;:!?%)]}»";
        const string opening = "([{«";
        if (left.Length > 0 && !char.IsWhiteSpace(left[^1]) && !opening.Contains(left[^1]) && !closing.Contains(text[0]))
            text = " " + text;
        if (right.Length > 0 && !char.IsWhiteSpace(right[0]) && !closing.Contains(right[0]) && !opening.Contains(text[^1]))
            text += " ";
        return text;
    }
}
