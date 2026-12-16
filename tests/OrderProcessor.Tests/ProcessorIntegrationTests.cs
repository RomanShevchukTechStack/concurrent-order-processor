using Microsoft.AspNetCore.Mvc.Testing;
using OrderProcessor.App;

namespace OrderProcessor.Tests;

/// <summary>Runs both processors against the real test API, hosted in memory.</summary>
public sealed class ProcessorIntegrationTests : IDisposable
{
    // Prices from ProductCatalog: P001 = 5.37, P002 = 5.74, P003 = 6.11.
    private const string SmallCsv = """
        OrderId,CustomerId,ProductId,Quantity
        O1,C1,P001,2
        O2,C1,P002,3
        O3,C2,X999,1
        O4,C2,P003,abc
        O5,,P001,1
        """;

    private readonly string _inputPath = Path.Combine(Path.GetTempPath(), $"orders-{Guid.NewGuid():N}.csv");

    public void Dispose()
    {
        if (File.Exists(_inputPath))
        {
            File.Delete(_inputPath);
        }
    }

    [Fact]
    public void Sequential_processor_gives_expected_report()
    {
        File.WriteAllText(_inputPath, SmallCsv);
        using var factory = ApiFactory(errorRate: 0);

        var report = new SequentialOrderProcessor(Client(factory)).Process(_inputPath);

        AssertSmallReport(report);
    }

    [Fact]
    public async Task Async_processor_gives_expected_report()
    {
        File.WriteAllText(_inputPath, SmallCsv);
        using var factory = ApiFactory(errorRate: 0);

        var report = await new AsyncOrderProcessor(Client(factory)).ProcessAsync(_inputPath);

        AssertSmallReport(report);
    }

    [Fact]
    public async Task Sync_and_async_give_identical_report_with_api_errors()
    {
        // Larger input with API failures. Each processor gets a fresh API, because the failure
        // pattern depends on how often each product was already requested.
        OrderGenerator.Generate(_inputPath, rows: 400, seed: 7);

        string syncText;
        using (var factory = ApiFactory(errorRate: 0.2))
        {
            syncText = new SequentialOrderProcessor(Client(factory)).Process(_inputPath).ToText();
        }

        string asyncText;
        using (var factory = ApiFactory(errorRate: 0.2))
        {
            asyncText = (await new AsyncOrderProcessor(Client(factory)).ProcessAsync(_inputPath)).ToText();
        }

        Assert.Contains("ApiError:", syncText);
        Assert.Equal(syncText, asyncText);
    }

    [Fact]
    public async Task Api_errors_are_reported_and_other_orders_keep_correct_totals()
    {
        File.WriteAllText(_inputPath, SmallCsv);
        using var factory = ApiFactory(errorRate: 1);

        var report = await new AsyncOrderProcessor(Client(factory)).ProcessAsync(_inputPath);

        // Every API call fails, but the two invalid rows still get their own parse reasons
        // and every valid order is listed as an API error, none lost.
        Assert.Empty(report.Processed);
        Assert.Equal(5, report.Failed.Count);
        Assert.Equal(3, report.Failed.Count(f => f.Category == FailureCategory.ApiError));
        Assert.Equal(2, report.Failed.Count(f => f.Category == FailureCategory.InvalidRow));
        Assert.Equal(["O1", "O2", "O3", "O4", "O5"], report.Failed.Select(f => f.OrderId).Order());
    }

    [Fact]
    public async Task Mixed_api_errors_lose_no_order_and_successful_totals_stay_correct()
    {
        const int rows = 400;
        OrderGenerator.Generate(_inputPath, rows, seed: 7);
        using var factory = ApiFactory(errorRate: 0.3);

        var report = await new AsyncOrderProcessor(Client(factory)).ProcessAsync(_inputPath);

        var ids = report.Processed.Select(p => p.Order.OrderId).Concat(report.Failed.Select(f => f.OrderId)).ToList();
        Assert.Equal(rows, ids.Count);
        Assert.Equal(rows, ids.Distinct().Count()); // none lost, none duplicated
        Assert.NotEmpty(report.Processed);
        Assert.Contains(report.Failed, f => f.Category == FailureCategory.ApiError);

        // Each successful total is quantity x the catalog price of its product, unaffected by other failures.
        Assert.All(report.Processed, p => Assert.Equal(p.Order.Quantity * CatalogPrice(p.Order.ProductId), p.Total));
    }

    [Fact]
    public async Task Slow_api_beyond_client_timeout_is_reported_as_timeout_and_run_finishes()
    {
        File.WriteAllText(_inputPath, "OrderId,CustomerId,ProductId,Quantity\nO1,C1,P001,1\n");
        using var factory = ApiFactory(errorRate: 0, delayMs: 300);
        var http = factory.CreateClient();
        http.Timeout = TimeSpan.FromMilliseconds(50);

        var report = await new AsyncOrderProcessor(new ProductApiClient(http)).ProcessAsync(_inputPath);

        Assert.Equal(new FailedOrder("O1", FailureCategory.ApiError, "timeout"), Assert.Single(report.Failed));
    }

    [Fact]
    public async Task Already_cancelled_token_processes_nothing_and_marks_report_cancelled()
    {
        File.WriteAllText(_inputPath, SmallCsv);
        using var factory = ApiFactory(errorRate: 0);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var report = await new AsyncOrderProcessor(Client(factory))
            .ProcessAsync(_inputPath, cts.Token)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(report.Cancelled);
        Assert.Empty(report.Processed);
        Assert.Empty(report.Failed);
    }

    [Fact]
    public async Task Cancel_mid_run_returns_partial_result_without_hanging()
    {
        // O1..O5 are valid; the token is cancelled while the 3rd API call is in flight.
        File.WriteAllText(_inputPath, """
            OrderId,CustomerId,ProductId,Quantity
            O1,C1,P001,1
            O2,C1,P001,1
            O3,C1,P001,1
            O4,C1,P001,1
            O5,C1,P001,1
            """);
        using var factory = ApiFactory(errorRate: 0);
        using var cts = new CancellationTokenSource();
        var client = new ProductApiClient(new HttpClient(new CancelOnCallHandler(factory.Server.CreateHandler(), cts, cancelOnCall: 3))
        {
            BaseAddress = new Uri("http://localhost/"),
        });

        var report = await new AsyncOrderProcessor(client)
            .ProcessAsync(_inputPath, cts.Token)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(report.Cancelled);
        Assert.Equal(["O1", "O2"], report.Processed.Select(p => p.Order.OrderId));
        Assert.Equal(10.74m, report.GrandTotal); // 2 x 5.37
        Assert.Empty(report.Failed); // the cancelled order is not a failure
    }

    [Fact]
    public async Task Parallel_feeding_gives_same_report_as_sequential()
    {
        OrderGenerator.Generate(_inputPath, rows: 400, seed: 7);

        string sequential;
        using (var factory = ApiFactory(errorRate: 0))
        {
            sequential = new SequentialOrderProcessor(Client(factory)).Process(_inputPath).ToText();
        }

        using (var factory = ApiFactory(errorRate: 0))
        {
            var report = await ProcessInParallel(Client(factory), maxParallel: 8);
            Assert.Equal(sequential, report.ToText());
        }
    }

    [Fact]
    public async Task Parallel_feeding_with_api_errors_counts_each_order_once()
    {
        const int rows = 400;
        OrderGenerator.Generate(_inputPath, rows, seed: 7);

        ProcessingReport sequential;
        using (var factory = ApiFactory(errorRate: 0.2))
        {
            sequential = new SequentialOrderProcessor(Client(factory)).Process(_inputPath);
        }

        ProcessingReport parallel;
        using (var factory = ApiFactory(errorRate: 0.2))
        {
            parallel = await ProcessInParallel(Client(factory), maxParallel: 8);
        }

        // Which order hits the Nth request of a product depends on timing, so the failed orders can
        // differ from the sequential run. The number of failures per reason cannot.
        var ids = parallel.Processed.Select(p => p.Order.OrderId).Concat(parallel.Failed.Select(f => f.OrderId)).ToList();
        Assert.Equal(rows, ids.Count);
        Assert.Equal(rows, ids.Distinct().Count());
        Assert.Equal(FailureCounts(sequential), FailureCounts(parallel));
        Assert.All(parallel.Processed, p => Assert.Equal(p.Order.Quantity * CatalogPrice(p.Order.ProductId), p.Total));
        Assert.Equal(parallel.Processed.Sum(p => p.Total), parallel.GrandTotal);
    }

    /// <summary>Test-only parallel loop: many API calls at once, all writing to one shared report.</summary>
    private async Task<ProcessingReport> ProcessInParallel(ProductApiClient client, int maxParallel)
    {
        var report = new ProcessingReport();
        var orders = new List<Order>();
        var lineNumber = 0;
        foreach (var line in File.ReadLines(_inputPath))
        {
            lineNumber++;
            if (lineNumber == 1 || string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (OrderParser.TryParse(line, lineNumber, out var order, out var failure))
            {
                orders.Add(order!);
            }
            else
            {
                report.AddFailed(failure!);
            }
        }

        await Parallel.ForEachAsync(
            orders,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel },
            async (order, ct) => report.AddResult(order, await client.GetAsync(order.ProductId, ct)));

        return report;
    }

    private static string[] FailureCounts(ProcessingReport report) =>
        report.Failed
            .GroupBy(f => $"{f.Category}:{f.Detail}")
            .Select(g => $"{g.Key}={g.Count()}")
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static decimal CatalogPrice(string productId) =>
        OrderProcessor.Api.ProductCatalog.TryGet(productId, out var product)
            ? product.Price
            : throw new InvalidOperationException($"Unknown product {productId}");

    private static void AssertSmallReport(ProcessingReport report)
    {
        Assert.Equal(["O1", "O2"], report.Processed.Select(p => p.Order.OrderId));
        Assert.Equal(27.96m, report.GrandTotal); // 2 x 5.37 + 3 x 5.74

        Assert.Equal(
            [
                new FailedOrder("O3", FailureCategory.UnknownProduct, "X999"),
                new FailedOrder("O4", FailureCategory.InvalidRow, "quantity 'abc' is not a number"),
                new FailedOrder("O5", FailureCategory.InvalidRow, "empty customer id"),
            ],
            report.Failed);
    }

    private static WebApplicationFactory<Program> ApiFactory(double errorRate, int delayMs = 0) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Simulation:ErrorRate", errorRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("Simulation:DelayMs", delayMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("Simulation:TimeoutMs", "20");
            builder.UseSetting("Simulation:Seed", "42");
        });

    private static ProductApiClient Client(WebApplicationFactory<Program> factory) =>
        new(new HttpClient(new SyncOverAsyncHandler(factory.Server.CreateHandler()))
        {
            BaseAddress = new Uri("http://localhost/"),
        });

    /// <summary>Cancels the token when the Nth request starts, so the cancel lands mid-run.</summary>
    private sealed class CancelOnCallHandler(HttpMessageHandler inner, CancellationTokenSource cts, int cancelOnCall)
        : DelegatingHandler(inner)
    {
        private int _calls;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == cancelOnCall)
            {
                await cts.CancelAsync();
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// The in-memory test server only supports async calls. This lets the blocking
    /// <c>HttpClient.Send</c> used by the sequential processor work in tests.
    /// </summary>
    private sealed class SyncOverAsyncHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            SendAsync(request, cancellationToken).GetAwaiter().GetResult();
    }
}
