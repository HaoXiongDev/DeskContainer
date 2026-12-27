using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests.Components;

public sealed class ShelfTests
{
    [Fact]
    public void OnlyAbsolutePathsAreStagedInDropOrder()
    {
        var shelf = new ShelfStore();
        shelf.Stage(["text", "", @"C:\A\a.txt", @"c:\a\A.TXT", @"C:\测试 目录", @"\\server\share\b.txt", "relative"]);
        Assert.Equal([@"C:\A\a.txt", @"C:\测试 目录", @"\\server\share\b.txt"], shelf.Items.Select(item => item.Value));
    }

    [Fact]
    public void DroppingAnItemAgainPromotesItWithoutDuplicates()
    {
        var shelf = new ShelfStore();
        shelf.Stage([@"C:\A", @"C:\B", @"C:\C"]);
        shelf.Stage([@"C:\c", @"C:\D", @"C:\b"]);
        Assert.Equal([@"C:\c", @"C:\D", @"C:\b", @"C:\A"], shelf.Items.Select(item => item.Value));
    }

    [Fact]
    public void StagedItemsRemainUntilRemovedOrCleared()
    {
        var shelf = new ShelfStore();
        shelf.Stage(Enumerable.Range(1, 40).Select(i => $@"C:\files\{i}.txt"));
        Assert.Equal(40, shelf.Items.Count);
        var remove = shelf.Items[1];
        shelf.Remove(remove);
        Assert.Equal(39, shelf.Items.Count);
        Assert.DoesNotContain(remove, shelf.Items);
        shelf.Clear();
        Assert.Empty(shelf.Items);
    }
}
