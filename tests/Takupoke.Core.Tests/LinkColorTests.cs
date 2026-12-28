using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class LinkColorTests
{
    private static LinkItem Link(string id, string color, string href = "https://example.invalid/") =>
        new(id, "fictional", "架空リンク", href, color, true, 0, false, 0, [], "架空リンク");
    private static LinksPayload List(params LinkItem[] links) =>
        new("v1", "sha256-" + new string('a', 64), [new("fictional", "架空カテゴリ", 0, links)]);

    [Fact]
    public void ListWithAnUnknownColorIsAcceptedAndShowsThatLinkInGray()
    {
        var list = List(Link("a", "fictional-new-color"), Link("b", "teal")).Validated();
        Assert.Equal(["gray", "teal"], list.Items.Select(link => link.DisplayColor()));
        Assert.Equal("fictional-new-color", list.Items.First().Color);
    }
    [Fact]
    public void MergedListsPreferPublicIdsAndPreserveTieOrder()
    {
        var first = Link("first", "red") with { SortOrder = 1 };
        var second = Link("second", "blue") with { SortOrder = 1, Note = "架空の説明" };
        var everyone = List(first) with { Version = "v2", Access = "public" };
        var campus = List(first with { Color = "green" }, second, Link("early", "blue")) with { Version = "v2", Access = "campus" };
        var merged = LinksPayload.Merge(everyone.Validated(), campus.Validated())!;
        Assert.Single(merged.Categories);
        Assert.Equal(["early", "first", "second"], merged.Items.Select(item => item.Id));
        Assert.Equal("red", merged.Items.ElementAt(1).Color);
        Assert.Equal(second.Note, merged.Items.Last().Note);
        foreach (var note in new[] { " a", "a ", "a\nb", new string('a', 61) })
            Assert.Throws<InvalidDataException>(() => List(second with { Note = note }).Validated());
    }

    [Fact]
    public void OtherDefectsStillRejectTheWholeList()
    {
        foreach (var list in new[] { List(Link("a", " ")), List(Link("a", null!)), List(Link("a", "teal"), Link("a", "teal")), List(Link("a", "teal", "http://example.invalid/")) })
            Assert.Throws<InvalidDataException>(() => list.Validated());
    }
    [Fact]
    public void UnknownPersonalColorIsKeptButNeverNewlyAccepted()
    {
        var saved = new UserPreferences { LinkColors = new() { ["a"] = "fictional-new-color" } }.Validated();
        Assert.Equal("teal", saved.LinkColor(Link("a", "teal"))); Assert.Equal("gray", saved.LinkColor(Link("a", "fictional-other")));
        var other = (saved with { LinkColors = new(saved.LinkColors) { ["b"] = "red" } }).ValidatedChange(saved);
        Assert.Equal("fictional-new-color", other.LinkColors["a"]); Assert.Equal("red", other.LinkColor(Link("b", "teal")));
        Assert.Throws<InvalidDataException>(() => (saved with { LinkColors = new(saved.LinkColors) { ["b"] = "fictional-new-color" } }).ValidatedChange(saved));
        Assert.Throws<InvalidDataException>(() => (saved with { LinkColors = new() { ["a"] = "fictional-other" } }).ValidatedChange(saved));
        Assert.Equal("blue", (saved with { LinkColors = new() { ["a"] = "blue" } }).ValidatedChange(saved).LinkColor(Link("a", "teal")));
    }
}
