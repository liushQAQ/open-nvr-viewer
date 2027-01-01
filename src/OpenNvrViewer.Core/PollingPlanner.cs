namespace OpenNvrViewer.Core;

/// <summary>Pure helpers for building polling (tour) pages from a weighted camera list.</summary>
public static class PollingPlanner
{
    public static readonly int[] ValidPageSizes = { 1, 4, 6, 9, 16 };

    /// <summary>Split <paramref name="items"/> into consecutive pages of at most <paramref name="pageSize"/> items.</summary>
    public static List<List<T>> BuildPages<T>(IReadOnlyList<T> items, int pageSize)
    {
        if (pageSize < 1) pageSize = 1;
        var pages = new List<List<T>>();
        for (int i = 0; i < items.Count; i += pageSize)
        {
            var page = new List<T>();
            for (int j = i; j < items.Count && j < i + pageSize; j++) page.Add(items[j]);
            pages.Add(page);
        }
        return pages;
    }

    /// <summary>Grid columns/rows for a polling page size (1, 4, 6, 9 or 16).</summary>
    public static (int Columns, int Rows) GridFor(int pageSize) => pageSize switch
    {
        1 => (1, 1),
        4 => (2, 2),
        6 => (3, 2),
        9 => (3, 3),
        16 => (4, 4),
        _ => pageSize <= 1 ? (1, 1) : pageSize <= 4 ? (2, 2) : pageSize <= 9 ? (3, 3) : (4, 4)
    };

    public static int NormalizePageSize(int pageSize)
        => Array.IndexOf(ValidPageSizes, pageSize) >= 0 ? pageSize : 4;
}
