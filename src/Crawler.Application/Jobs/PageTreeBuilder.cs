using Crawler.Application.Abstractions;
using Crawler.Domain;

namespace Crawler.Application.Jobs;

public sealed record PageTreeNode(
    long PageId,
    string Url,
    int Depth,
    PageStatus Status,
    int? HttpStatus,
    string? Title,
    int OutgoingLinks,
    int InternalLinks,
    double? DomainLinkRatio,
    string? Error,
    IReadOnlyList<PageTreeNode> Children);

/// <summary>
/// Builds the hierarchy from the "discovered by" parent pointer of each page. A page reachable from several
/// parents appears once, under the parent that discovered it first (the full graph lives in crawl_edges).
/// </summary>
public static class PageTreeBuilder
{
    public static PageTreeNode? Build(IReadOnlyList<PageRow> pages)
    {
        var root = pages.FirstOrDefault(p => p.ParentPageId is null);
        if (root is null)
        {
            return null;
        }

        var byParent = pages
            .Where(p => p.ParentPageId is not null)
            .ToLookup(p => p.ParentPageId!.Value);

        return BuildNode(root, byParent);
    }

    private static PageTreeNode BuildNode(PageRow row, ILookup<long, PageRow> byParent)
    {
        var children = byParent[row.PageId]
            .OrderBy(c => c.Url, StringComparer.Ordinal)
            .Select(c => BuildNode(c, byParent))
            .ToList();

        return new PageTreeNode(row.PageId, row.Url, row.Depth, row.Status, row.HttpStatus, row.Title,
            row.OutgoingLinks, row.InternalLinks, row.DomainLinkRatio, row.Error, children);
    }
}
