using Writure.Core.Model;

namespace Writure.Core.Input;

// Convert only a complete prefix followed by one ASCII space in a flowing body.
// A pasted longer string remains literal.
public static class StandardInput
{
    public static DocumentPart Apply(DocumentPart previous, string text, ProjectSnapshot snapshot)
    {
        if (previous.Kind == PartKind.Body && previous.Template is null && previous.Placement is null && !previous.HasLinkedRegions &&
            text == previous.Text + " ")
        {
            var rule = InputRules.Effective(snapshot).FirstOrDefault(r => r.Token == previous.Text);
            if (rule is not null)
            {
                if (rule.TemplateId is not Guid id)
                    return previous with { Kind = PartKind.Heading, Text = "" };
                var definition = snapshot.Definitions.Where(d => d.Id == id).MaxBy(d => d.Version)!;
                return previous with { Text = "", Template = definition.Reference, FieldValues = definition.DefaultFields(), Size = null };
            }
        }
        return previous with { Text = text };
    }
}
