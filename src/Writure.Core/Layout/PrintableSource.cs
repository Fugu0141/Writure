using System.Text;
using System.Collections.Immutable;

namespace Writure.Core.Layout;

// UTF-16 offsets match native text controls. CRLF and expanded tabs are mapped
// to the original source character, not to the length of the rendered string.
internal sealed class PrintableSource
{
    private readonly int[] _starts;
    public string Text { get; }
    public PrintableSource(string source)
    {
        var text = new StringBuilder(source.Length);
        var starts = new List<int>(source.Length);
        for (var i = 0; i < source.Length; i++)
        {
            var start = i;
            var c = source[i];
            if (c == '\r')
            {
                if (i + 1 < source.Length && source[i + 1] == '\n') i++;
                c = '\n';
            }
            var count = c == '\t' ? 4 : 1;
            for (var j = 0; j < count; j++)
            {
                text.Append(c == '\t' ? ' ' : c);
                starts.Add(start);
            }
        }
        starts.Add(source.Length);
        Text = text.ToString();
        _starts = starts.ToArray();
    }

    public int SourceStart(int printableOffset) => _starts[printableOffset];

    public ImmutableArray<int> CaretOffsets(int printableStart, int length) =>
        ImmutableArray.Create(_starts, printableStart, checked(length + 1));
}
