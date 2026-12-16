using OrderProcessor.App;

namespace OrderProcessor.Tests;

internal interface IAggregator
{
    int Count { get; }

    decimal Total { get; }

    IReadOnlyCollection<ProcessedOrder> Items { get; }

    void Add(ProcessedOrder order);
}

/// <summary>Deliberately not thread-safe. Used only to show lost and duplicated updates.</summary>
internal sealed class UnsafeAggregator : IAggregator
{
    private readonly List<ProcessedOrder> _items = [];
    private decimal _total;

    public int Count => _items.Count;

    public decimal Total => _total;

    public IReadOnlyCollection<ProcessedOrder> Items => _items;

    public void Add(ProcessedOrder order)
    {
        _items.Add(order);
        _total += order.Total;
    }
}

internal sealed class ReportAggregator(ProcessingReport report) : IAggregator
{
    public int Count => report.Processed.Count;

    public decimal Total => report.GrandTotal;

    public IReadOnlyCollection<ProcessedOrder> Items => report.Processed.ToArray();

    public void Add(ProcessedOrder order) => report.AddProcessed(order);
}
