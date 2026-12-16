using System.Globalization;
using System.Text;

namespace OrderProcessor.App;

public sealed class ProcessingReport
{
    private readonly object _gate = new();
    private readonly List<ProcessedOrder> _processed = [];
    private readonly List<FailedOrder> _failed = [];
    private bool _cancelled;

    public IReadOnlyList<ProcessedOrder> Processed
    {
        get
        {
            ProcessedOrder[] copy;
            lock (_gate)
            {
                copy = _processed.ToArray();
            }

            return SortProcessed(copy);
        }
    }

    public IReadOnlyList<FailedOrder> Failed
    {
        get
        {
            FailedOrder[] copy;
            lock (_gate)
            {
                copy = _failed.ToArray();
            }

            return SortFailed(copy);
        }
    }

    public decimal GrandTotal
    {
        get
        {
            lock (_gate)
            {
                return _processed.Sum(p => p.Total);
            }
        }
    }

    /// <summary>True when the run was stopped before all rows were handled (partial result).</summary>
    public bool Cancelled
    {
        get
        {
            lock (_gate)
            {
                return _cancelled;
            }
        }
    }

    public void MarkCancelled()
    {
        lock (_gate)
        {
            _cancelled = true;
        }
    }

    public void AddProcessed(ProcessedOrder order)
    {
        lock (_gate)
        {
            _processed.Add(order);
        }
    }

    public void AddFailed(FailedOrder order)
    {
        lock (_gate)
        {
            _failed.Add(order);
        }
    }

    /// <summary>Records an order as processed or failed, based on the product lookup result.</summary>
    public void AddResult(Order order, ProductLookup lookup)
    {
        switch (lookup.Status)
        {
            case ProductLookupStatus.Found:
                AddProcessed(new ProcessedOrder(order, order.Quantity * lookup.Price));
                break;
            case ProductLookupStatus.NotFound:
                AddFailed(new FailedOrder(order.OrderId, FailureCategory.UnknownProduct, order.ProductId));
                break;
            default:
                AddFailed(new FailedOrder(order.OrderId, FailureCategory.ApiError, lookup.Detail));
                break;
        }
    }

    /// <summary>Text summary. Same input and same API behavior give the same text.</summary>
    public string ToText()
    {
        bool cancelled;
        ProcessedOrder[] processed;
        FailedOrder[] failed;
        lock (_gate)
        {
            cancelled = _cancelled;
            processed = _processed.ToArray();
            failed = _failed.ToArray();
        }

        processed = SortProcessed(processed);
        failed = SortFailed(failed);

        var grandTotal = processed.Sum(p => p.Total);

        var text = new StringBuilder();
        if (cancelled)
        {
            text.AppendLine("Status: cancelled (partial result)");
        }

        text.AppendLine($"Processed orders: {processed.Length}");
        text.AppendLine($"Failed orders: {failed.Length}");
        foreach (var group in failed.GroupBy(f => f.Category).OrderBy(g => g.Key))
        {
            text.AppendLine($"  {group.Key}: {group.Count()}");
            if (group.Key == FailureCategory.ApiError)
            {
                // Why the API calls failed (timeout, HTTP 429, HTTP 500, ...).
                foreach (var reason in group.GroupBy(f => f.Detail).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    text.AppendLine($"    {reason.Key}: {reason.Count()}");
                }
            }
        }

        text.AppendLine($"Grand total: {grandTotal.ToString("F2", CultureInfo.InvariantCulture)}");

        if (failed.Length > 0)
        {
            text.AppendLine();
            text.AppendLine("Failed orders (OrderId, Category, Detail):");
            foreach (var item in failed)
            {
                text.AppendLine($"{item.OrderId},{item.Category},{item.Detail}");
            }
        }

        return text.ToString();
    }

    private static ProcessedOrder[] SortProcessed(ProcessedOrder[] items) =>
        items.OrderBy(p => p.Order.OrderId, StringComparer.Ordinal).ToArray();

    private static FailedOrder[] SortFailed(FailedOrder[] items) =>
        items
            .OrderBy(f => f.OrderId, StringComparer.Ordinal)
            .ThenBy(f => f.Category)
            .ThenBy(f => f.Detail, StringComparer.Ordinal)
            .ToArray();
}
