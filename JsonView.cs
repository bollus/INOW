using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Inow;

// The document is a selectable presentation. The original text is kept separate for lossless copy.
public sealed class JsonView : RichTextBox
{
    public string Text { get; private set; } = "";
    internal bool HasLongHex { get; private set; }
    internal bool Expanded { get; private set; }
    static readonly JsonSerializerOptions Pretty = new() {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public JsonView()
    {
        IsReadOnly = true;
        IsUndoEnabled = false;
        Document.PagePadding = new Thickness(0);
        Document.ColumnWidth = double.PositiveInfinity;
    }
    internal void Display(string text, bool expand = false)
    {
        Text = text;
        Expanded = expand;
        HasLongHex = false;
        Document.Blocks.Clear();
        if (text.Length == 0) return;
        string json;
        try {
            using var parsed = JsonDocument.Parse(text);
            json = JsonSerializer.Serialize(parsed.RootElement, Pretty);
        } catch (JsonException) {
            Document.Blocks.Add(new Paragraph(new Run(text)));
            return;
        }
        foreach (var row in json.Split('\n')) {
            string line = row.Trim();
            int depth = row.Length - row.TrimStart().Length;
            var p = new Paragraph { Margin = new Thickness(6 * Math.Min(depth, 16), 0, 0, 0),
                LineHeight = 21, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
            Document.Blocks.Add(p);
            void Paint(string value, string brush)
            {
                var run = new Run(value);
                run.SetResourceReference(TextElement.ForegroundProperty, brush);
                p.Inlines.Add(run);
            }
            bool comma = line.EndsWith(',');
            if (comma) line = line[..^1];
            int colon = line.StartsWith('"') ? line.IndexOf("\": ", StringComparison.Ordinal) : -1;
            bool hex = false;
            if (colon > 0) {
                var key = line[..(colon + 1)];
                hex = key.EndsWith("Hex\"", StringComparison.Ordinal);
                Paint(key, "JsonField");
                Paint(": ", "Secondary");
                line = line[(colon + 3)..];
            }
            if (hex && line.Length > 26 && line.StartsWith('"') && line.EndsWith('"') &&
                line.AsSpan(1,line.Length-2).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0) {
                HasLongHex = true;
                if (!expand) line = line[..5] + "…" + line[^5..] + $" · {(line.Length - 2) / 2} B";
            }
            Paint(line, line.StartsWith('"') ? (hex ? "Secondary" : "JsonString") :
                line is "[" or "]" or "{" or "}" or "{}" or "[]" ? "Secondary" : "JsonLiteral");
            if (comma) Paint(",", "Secondary");
        }
        ScrollToHome();
    }
}
