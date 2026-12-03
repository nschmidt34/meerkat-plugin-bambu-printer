using System.Collections.ObjectModel;
using System.Globalization;

namespace Meerkat.Plugins.BambuPrinter.Protocol;

/// <summary>The lines of the terminal: a bounded record of what arrives and of what is sent. UI thread only.</summary>
public sealed class PrinterLog(TimeProvider time)
{
    public const int MaxLines = 500;
    public const int MaxLineLength = 320;

    public ObservableCollection<string> Lines { get; } = [];

    /// <summary>A text that must never show, which is the access code.</summary>
    public string? Secret { get; set; }

    public string Text => string.Join('\n', Lines);

    public void Add(string text)
    {
        if (Secret is { Length: > 0 } secret)
        {
            text = text.Replace(secret, "••••", StringComparison.Ordinal);
        }

        // What the printer sends must not be able to break or fake lines.
        text = new string([.. text.Select(character => char.IsControl(character) ? ' ' : character)]);
        if (text.Length > MaxLineLength)
        {
            text = text[..MaxLineLength] + "…";
        }

        Lines.Add($"{time.GetLocalNow().ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {text}");
        while (Lines.Count > MaxLines)
        {
            Lines.RemoveAt(0);
        }
    }

    public void Clear() => Lines.Clear();
}
