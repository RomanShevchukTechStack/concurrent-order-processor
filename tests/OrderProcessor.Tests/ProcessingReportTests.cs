using OrderProcessor.App;

namespace OrderProcessor.Tests;

public class ProcessingReportTests
{
    [Fact]
    public void Found_product_adds_processed_order_with_total()
    {
        var report = new ProcessingReport();
        var order = new Order("O1", "C1", "P001", 3);

        report.AddResult(order, ProductLookup.Found(5.37m));

        Assert.Single(report.Processed);
        Assert.Equal(16.11m, report.GrandTotal);
        Assert.Empty(report.Failed);
    }

    [Fact]
    public void Missing_product_is_reported_as_unknown_product()
    {
        var report = new ProcessingReport();

        report.AddResult(new Order("O1", "C1", "X999", 1), ProductLookup.NotFound());

        Assert.Equal(new FailedOrder("O1", FailureCategory.UnknownProduct, "X999"), Assert.Single(report.Failed));
        Assert.Equal(0m, report.GrandTotal);
    }

    [Fact]
    public void Cancelled_report_shows_status_line_and_normal_report_does_not()
    {
        var report = new ProcessingReport();
        report.AddResult(new Order("O1", "C1", "P001", 1), ProductLookup.Found(2m));

        Assert.DoesNotContain("cancelled", report.ToText());

        report.MarkCancelled();

        Assert.True(report.Cancelled);
        Assert.StartsWith("Status: cancelled (partial result)", report.ToText());
        Assert.Contains("Processed orders: 1", report.ToText());
    }

    [Fact]
    public void Api_errors_are_counted_by_reason_and_other_orders_keep_their_totals()
    {
        var report = new ProcessingReport();
        report.AddResult(new Order("O1", "C1", "P001", 2), ProductLookup.Found(5m));
        report.AddResult(new Order("O2", "C1", "P001", 1), ProductLookup.Error("HTTP 500"));
        report.AddResult(new Order("O3", "C1", "P001", 1), ProductLookup.Error("timeout"));
        report.AddResult(new Order("O4", "C1", "P001", 1), ProductLookup.Error("HTTP 500"));
        report.AddResult(new Order("O5", "C1", "X999", 1), ProductLookup.NotFound());

        var text = report.ToText();

        Assert.Equal(10m, report.GrandTotal);
        Assert.Equal(["O2", "O3", "O4", "O5"], report.Failed.Select(f => f.OrderId));
        Assert.Contains("  ApiError: 3\n    HTTP 500: 2\n    timeout: 1\n", text.Replace("\r\n", "\n"));
        Assert.Contains("  UnknownProduct: 1\n", text.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Output_order_does_not_depend_on_insertion_order()
    {
        var first = new ProcessingReport();
        var second = new ProcessingReport();
        var orders = new[] { "O3", "O1", "O2" };

        foreach (var id in orders)
        {
            first.AddResult(new Order(id, "C1", "P001", 1), ProductLookup.Found(1m));
            first.AddResult(new Order(id + "x", "C1", "P001", 1), ProductLookup.Error("HTTP 500"));
        }

        foreach (var id in orders.Reverse())
        {
            second.AddResult(new Order(id + "x", "C1", "P001", 1), ProductLookup.Error("HTTP 500"));
            second.AddResult(new Order(id, "C1", "P001", 1), ProductLookup.Found(1m));
        }

        Assert.Equal(first.ToText(), second.ToText());
        Assert.Equal(["O1", "O2", "O3"], first.Processed.Select(p => p.Order.OrderId));
        Assert.Equal(["O1x", "O2x", "O3x"], first.Failed.Select(f => f.OrderId));
    }

    [Fact]
    public void Lookup_error_is_reported_as_api_error_with_detail()
    {
        var report = new ProcessingReport();

        report.AddResult(new Order("O1", "C1", "P001", 1), ProductLookup.Error("HTTP 500"));

        Assert.Equal(new FailedOrder("O1", FailureCategory.ApiError, "HTTP 500"), Assert.Single(report.Failed));
    }

    [Fact]
    public void Text_has_counts_per_category_total_and_failed_list()
    {
        var report = new ProcessingReport();
        report.AddResult(new Order("O1", "C1", "P001", 2), ProductLookup.Found(5.37m));
        report.AddResult(new Order("O2", "C1", "X999", 1), ProductLookup.NotFound());
        report.AddFailed(new FailedOrder("O3", FailureCategory.InvalidRow, "empty customer id"));

        var text = report.ToText();

        Assert.Contains("Processed orders: 1", text);
        Assert.Contains("Failed orders: 2", text);
        Assert.Contains("  InvalidRow: 1", text);
        Assert.Contains("  UnknownProduct: 1", text);
        Assert.Contains("Grand total: 10.74", text);
        Assert.Contains("O2,UnknownProduct,X999", text);
        Assert.Contains("O3,InvalidRow,empty customer id", text);
    }
}
