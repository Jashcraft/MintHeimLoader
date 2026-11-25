using System.Text;

namespace MintHeimLoader.Core.Diagnostics;

/// <summary>
/// Minimal reader for Valve's text KeyValues format (<c>localconfig.vdf</c>, <c>libraryfolders.vdf</c>).
/// A block is a <see cref="VdfBlock"/>, a value is a string; keys are case-insensitive.
/// </summary>
public sealed class VdfBlock : Dictionary<string, object>
{
    public VdfBlock() : base(StringComparer.OrdinalIgnoreCase) { }

    public VdfBlock? Block(string key) => TryGetValue(key, out var v) ? v as VdfBlock : null;
    public string? Text(string key) => TryGetValue(key, out var v) ? v as string : null;
}

public static class Vdf
{
    /// <exception cref="FormatException">The text is not well-formed KeyValues.</exception>
    public static VdfBlock Parse(string text)
    {
        var tokens = new Tokenizer(text);
        var root = new VdfBlock();
        ReadEntries(tokens, root, topLevel: true);
        return root;
    }

    private static void ReadEntries(Tokenizer tokens, VdfBlock into, bool topLevel)
    {
        while (true)
        {
            var key = tokens.Next();

            if (key is null)
            {
                if (!topLevel) throw new FormatException("Unexpected end of file inside a block.");
                return;
            }

            if (key.Kind == Kind.Close)
            {
                if (topLevel) throw new FormatException("Unmatched '}'.");
                return;
            }

            if (key.Kind != Kind.Text) throw new FormatException("Expected a key.");

            var value = tokens.Next() ?? throw new FormatException($"Key '{key.Text}' has no value.");
            switch (value.Kind)
            {
                case Kind.Text:
                    into[key.Text] = value.Text;
                    break;
                case Kind.Open:
                    var child = new VdfBlock();
                    ReadEntries(tokens, child, topLevel: false);
                    into[key.Text] = child;
                    break;
                default:
                    throw new FormatException($"Key '{key.Text}' has an invalid value.");
            }
        }
    }

    private enum Kind { Text, Open, Close }

    private sealed record Token(Kind Kind, string Text = "");

    private sealed class Tokenizer(string text)
    {
        private int _i;

        public Token? Next()
        {
            while (_i < text.Length)
            {
                var c = text[_i];

                if (char.IsWhiteSpace(c)) { _i++; continue; }

                if (c == '/' && _i + 1 < text.Length && text[_i + 1] == '/')
                {
                    while (_i < text.Length && text[_i] != '\n') _i++;
                    continue;
                }

                if (c == '{') { _i++; return new Token(Kind.Open); }
                if (c == '}') { _i++; return new Token(Kind.Close); }
                if (c == '"') return new Token(Kind.Text, ReadQuoted());

                var start = _i;
                while (_i < text.Length && !char.IsWhiteSpace(text[_i]) && text[_i] is not ('{' or '}' or '"')) _i++;
                return new Token(Kind.Text, text[start.._i]);
            }

            return null;
        }

        private string ReadQuoted()
        {
            _i++; // opening quote
            var sb = new StringBuilder();

            while (_i < text.Length)
            {
                var c = text[_i++];
                if (c == '"') return sb.ToString();

                if (c == '\\' && _i < text.Length)
                {
                    var escaped = text[_i++];
                    sb.Append(escaped switch { 'n' => '\n', 't' => '\t', _ => escaped }); // \\ and \" fall through as themselves
                    continue;
                }

                sb.Append(c);
            }

            throw new FormatException("Unterminated quoted string.");
        }
    }
}
