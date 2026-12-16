using Crawler.Application.Abstractions;
using Crawler.Application.Jobs;
using Crawler.Domain;

namespace Crawler.UnitTests;

public class PageTreeBuilderTests
{
    private static PageRow Row(long id, long? parent, string url, int depth) =>
        new(id, parent, url, depth, PageStatus.Completed, 200, null, 0, 0, 0, null);

    [Fact]
    public void Builds_hierarchy_from_parent_pointers()
    {
        var rows = new[]
        {
            Row(1, null, "https://e.com/", 0),
            Row(2, 1, "https://e.com/b", 1),
            Row(3, 1, "https://e.com/a", 1),
            Row(4, 3, "https://e.com/a/x", 2)
        };

        var tree = PageTreeBuilder.Build(rows)!;

        Assert.Equal(1, tree.PageId);
        Assert.Equal(["https://e.com/a", "https://e.com/b"], tree.Children.Select(c => c.Url));
        Assert.Equal("https://e.com/a/x", Assert.Single(tree.Children[0].Children).Url);
    }

    [Fact]
    public void Returns_null_without_root() => Assert.Null(PageTreeBuilder.Build([]));
}
