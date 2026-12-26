using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests.Components;

public sealed class ShelfTests
{
    [Fact]
    public void StagingKeepsClipboardAndDeduplicatesPaths()
    {
        var shelf = new ShelfStore();
        shelf.ClipboardChanged([@"C:\A\a.txt", @"C:\B\a.txt"], null);
        shelf.Stage([@"C:\A\A.txt", @"C:\C", @"C:\C", "relative"]);
        Assert.Equal(3, shelf.Items.Count);
        Assert.True(shelf.Items[0].Manual && shelf.Items[0].Current);
        Assert.True(shelf.Items[1].Manual && !shelf.Items[1].Current);
        Assert.True(!shelf.Items[2].Manual && shelf.Items[2].Current);
        shelf.ClipboardChanged([], null);
        Assert.DoesNotContain(shelf.Items, i => i.Current);
    }

    [Fact]
    public void RecopyPromotesWithoutLosingManualRetention()
    {
        var shelf = new ShelfStore();
        shelf.Stage([@"C:\file"]);
        shelf.ClipboardChanged([], "hello");
        shelf.ClipboardChanged([@"C:\file"], null);
        Assert.True(shelf.Items[0].Current && shelf.Items[0].Manual);
        for (int i = 0; i < 40; i++) shelf.ClipboardChanged([], i.ToString());
        Assert.Equal(31, shelf.Items.Count);
        Assert.True(shelf.Items[^1].Manual);
        Assert.Equal("39", Assert.Single(shelf.Items, i => i.Current).Value);
        Assert.Equal("10", shelf.Items[^2].Value);
    }

    [Fact]
    public void TextKeepsWhitespaceAndCaseAndCanBeRemoved()
    {
        var shelf = new ShelfStore();
        const string snippet = "  code\r\n\tvalue  ";
        shelf.ClipboardChanged([], snippet);
        shelf.ClipboardChanged([], snippet.ToUpperInvariant());
        shelf.ClipboardChanged([], snippet);
        Assert.Equal(2, shelf.Items.Count);
        Assert.Equal(snippet, shelf.Items[0].Value);
        shelf.Remove(shelf.Items[0]);
        Assert.False(Assert.Single(shelf.Items).Current);
        shelf.Clear();
        Assert.Empty(shelf.Items);
    }
}
