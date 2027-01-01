using System.Text;

namespace TractorTool.Plugins.AiSubtitle.Processing;

// The host streams chunks, which may end anywhere in a line or between CR and LF.
internal sealed class OutputLines(Action<string> handle)
{
    private readonly StringBuilder _pending = new();

    public void Read(string chunk)
    {
        foreach (var character in chunk)
            if (character is '\r' or '\n') Finish();
            else _pending.Append(character);
    }

    public void Finish()
    {
        if (_pending.Length == 0) return;
        handle(_pending.ToString());
        _pending.Clear();
    }
}
