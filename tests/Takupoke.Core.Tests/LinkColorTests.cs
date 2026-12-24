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
