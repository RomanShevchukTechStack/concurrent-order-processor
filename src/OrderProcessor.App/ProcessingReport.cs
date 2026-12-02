using System.Globalization;
using System.Text;

namespace OrderProcessor.App;

public sealed class ProcessingReport
{
    private readonly List<ProcessedOrder> _processed = [];
    private readonly List<FailedOrder> _failed = [];

    public IReadOnlyList<ProcessedOrder> Processed => _processed;

    public IReadOnlyList<FailedOrder> Failed => _failed;

    public decimal GrandTotal => _processed.Sum(p => p.Total);

    /// <summary>True when the run was stopped before all rows were handled (partial result).</summary>
    public bool Cancelled { get; private set; }

    public void MarkCancelled() => Cancelled = true;

    public void AddProcessed(ProcessedOrder order) => _processed.Add(order);

    public void AddFailed(FailedOrder order) => _failed.Add(order);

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
        var text = new StringBuilder();
        if (Cancelled)
        {
            text.AppendLine("Status: cancelled (partial result)");
        }

        text.AppendLine($"Processed orders: {_processed.Count}");
        text.AppendLine($"Failed orders: {_failed.Count}");
        foreach (var group in _failed.GroupBy(f => f.Category).OrderBy(g => g.Key))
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

        text.AppendLine($"Grand total: {GrandTotal.ToString("F2", CultureInfo.InvariantCulture)}");

        if (_failed.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Failed orders (OrderId, Category, Detail):");
            foreach (var failed in _failed)
            {
                text.AppendLine($"{failed.OrderId},{failed.Category},{failed.Detail}");
            }
        }

        return text.ToString();
    }
}
