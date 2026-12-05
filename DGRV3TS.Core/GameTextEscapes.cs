using System.Text;

namespace DGRV3TS.Core;

internal static class GameTextEscapes
{
    public static string NormalizeLineBreaks(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static string DecodeLineBreaks(string text)
    {
        StringBuilder? result = null;
        var start = 0;
        for (var index = text.IndexOf('\\'); index >= 0 && index < text.Length;)
        {
            var length = ReadEscape(text.AsSpan(index), out var value);
            if (value == '\n')
            {
                result ??= new StringBuilder(text.Length);
                result.Append(text.AsSpan(start, index - start));
                result.Append('\n');
                start = index + length;
            }
            index = text.IndexOf('\\', index + Math.Max(1, length));
        }
        return result is null ? text : result.Append(text.AsSpan(start)).ToString();
    }

    // Let token scanners see line breaks while keeping their offsets in the original text.
    public static string MaskLineBreaks(string text)
    {
        char[]? masked = null;
        var index = 0;
        while ((index = text.IndexOf('\\', index)) >= 0)
        {
            var length = ReadEscape(text.AsSpan(index), out var value);
            if (value == '\n')
            {
                masked ??= text.ToCharArray();
                masked.AsSpan(index, length).Fill('\n');
            }
            index += Math.Max(1, length);
        }
        return masked is null ? text : new string(masked);
    }

    public static string Expand(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length;)
        {
            var length = ReadEscape(text.AsSpan(index), out var value);
            if (length == 0) result.Append(text[index++]);
            else
            {
                result.Append(value);
                index += length;
            }
        }
        return NormalizeLineBreaks(result.ToString());
    }

    public static int ReadEscape(ReadOnlySpan<char> text, out char value)
    {
        value = default;
        if (text.Length < 2 || text[0] != '\\') return 0;
        switch (text[1])
        {
            case '\\':
            case '"':
                value = text[1];
                return 2;
            case 'n':
                value = '\n';
                return 2;
            case 'r' when text[2..].StartsWith(@"\n", StringComparison.Ordinal):
                value = '\n';
                return 4;
            default:
                return 0;
        }
    }
}
