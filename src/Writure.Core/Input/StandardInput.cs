using Writure.Core.Model;

namespace Writure.Core.Input;

// Only the exact prefix typed into an empty body is recognized at this checkpoint.
// Existing text, pasted longer strings, and headings are not reinterpreted.
public static class StandardInput
{
    public static DocumentPart Apply(DocumentPart previous, string text)
    {
        if (previous.Kind == PartKind.Body && previous.Text == "#" && text == "# ")
            return previous with { Kind = PartKind.Heading, Text = "" };
        return previous with { Text = text };
    }
}
