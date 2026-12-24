using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Integration.Tests;

/// <summary>The fictional pages the iOS comparison draws, by their name in the reference file.</summary>
public static class FictionalPdfPages
{
    public static PdfPageLayout[] Load(string fixtures, string id, string set = "recovery") =>
        [.. JsonNode.Parse(File.ReadAllText(Path.Combine(fixtures, "ios-parity.json")))![set]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == id)!["pages"]!.AsArray().Select(page => Page(page!))];

    /// <summary>Replays the exporter's drawing commands: W writes one glyph per character, L draws one rule.</summary>
    public static PdfPageLayout Page(JsonNode page)
    {
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        var ordered = page["ordered"]!.GetValue<bool>(); var height = page["glyphHeight"]!.GetValue<double>();
        var glyphs = new List<PdfGlyph>(); var rules = new List<PdfRule>(); int line = 0, order = 0;
        foreach (var fields in page["draw"]!.GetValue<string>().Split('\n').Select(command => command.Split('\t')))
        {
            if (fields[0] == "L") { rules.Add(new(Number(fields[1]), Number(fields[2]), Number(fields[3]), Number(fields[4]))); continue; }
            var step = Number(fields[4]); var letters = StringInfo.GetTextElementEnumerator(fields[1]);
            for (var index = 0; letters.MoveNext(); index++)
                glyphs.Add(new(letters.GetTextElement(), Number(fields[2]) + index * step, Number(fields[3]), step, height, ordered ? line : null, ordered ? order++ : null));
            line++;
        }
        return new(page["width"]!.GetValue<double>(), page["height"]!.GetValue<double>(), glyphs, rules);
    }
}
