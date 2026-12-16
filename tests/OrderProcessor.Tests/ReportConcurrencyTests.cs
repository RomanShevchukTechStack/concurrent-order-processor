using OrderProcessor.App;
using Xunit.Abstractions;

namespace OrderProcessor.Tests;

public class ReportConcurrencyTests(ITestOutputHelper output)
{
    private const int Workers = 16;
    private const int PerWorker = 2_000;

    [Fact]
    public void Unsafe_aggregation_loses_or_duplicates_updates()
    {
        const int maxRounds = 200;

        for (var round = 1; round <= maxRounds; round++)
        {
            var result = RunRound(new UnsafeAggregator(), Workers, PerWorker);
            if (!result.IsCorrect)
            {
                output.WriteLine($"Wrong result in round {round}: {result.Describe()}");
                foreach (var error in result.Errors)
                {
                    output.WriteLine($"  {error.GetType().Name}: {error.Message}");
                }

                return;
            }
        }

        Assert.Fail($"No lost or duplicated update in {maxRounds} rounds. Raise workers or per-worker adds.");
    }

    [Fact]
    public void Safe_aggregation_is_exact_in_every_round()
    {
        for (var round = 1; round <= 50; round++)
        {
            var result = RunRound(new ReportAggregator(new ProcessingReport()), Workers, PerWorker);
            Assert.True(result.IsCorrect, $"Round {round}: {result.Describe()}");
        }
    }

    [Fact]
    public void AddResult_concurrently_counts_each_order_once()
    {
        const int total = Workers * PerWorker;
        var report = new ProcessingReport();

        RunWorkers(Workers, worker =>
        {
            for (var i = 0; i < PerWorker; i++)
            {
                var order = new Order($"W{worker}-{i}", "C1", "P001", 2);
                var lookup = (i % 3) switch
                {
                    0 => ProductLookup.Found(1.5m),
                    1 => ProductLookup.NotFound(),
                    _ => ProductLookup.Error("HTTP 500"),
                };
                report.AddResult(order, lookup);
            }
        });

        var processed = report.Processed;
        var failed = report.Failed;
        var ids = processed.Select(p => p.Order.OrderId).Concat(failed.Select(f => f.OrderId)).ToList();

        Assert.Equal(total, processed.Count + failed.Count);
        Assert.Equal(total, ids.Distinct().Count());
        Assert.Equal(processed.Count * 3m, report.GrandTotal);
    }

    [Fact]
    public void Reading_while_writing_does_not_throw()
    {
        var report = new ProcessingReport();
        using var stop = new CancellationTokenSource();

        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                _ = report.Processed.Count;
                _ = report.Failed.Count;
                _ = report.GrandTotal;
                _ = report.Cancelled;
                _ = report.ToText();
            }
        });

        RunWorkers(Workers, worker =>
        {
            for (var i = 0; i < 500; i++)
            {
                report.AddResult(new Order($"W{worker}-{i}", "C1", "P001", 1), ProductLookup.Found(1m));
                report.AddFailed(new FailedOrder($"F{worker}-{i}", FailureCategory.InvalidRow, "bad"));
            }
        });

        stop.Cancel();
        reader.GetAwaiter().GetResult();

        Assert.Equal(Workers * 500, report.Processed.Count);
        Assert.Equal(Workers * 500, report.Failed.Count);
    }

    private static RoundResult RunRound(IAggregator aggregator, int workers, int perWorker)
    {
        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        RunWorkers(workers, worker =>
        {
            try
            {
                for (var i = 0; i < perWorker; i++)
                {
                    var order = new Order($"W{worker}-{i}", "C1", "P001", 1);
                    aggregator.Add(new ProcessedOrder(order, 1m));
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        });

        // A corrupted list can also throw when read (size larger than its array).
        ProcessedOrder[] items;
        try
        {
            items = aggregator.Items.ToArray();
        }
        catch (ArgumentException ex)
        {
            errors.Add(ex);
            items = [];
        }

        var missing = items.Count(x => x is null);
        var distinct = items.Where(x => x is not null).Select(x => x.Order.OrderId).Distinct().Count();

        return new RoundResult(
            workers * perWorker,
            aggregator.Count,
            aggregator.Total,
            distinct,
            missing,
            errors.ToArray());
    }

    private static void RunWorkers(int workers, Action<int> work)
    {
        using var start = new Barrier(workers);
        var threads = Enumerable.Range(0, workers)
            .Select(worker => new Thread(() =>
            {
                start.SignalAndWait();
                work(worker);
            }))
            .ToList();

        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
    }

    private sealed record RoundResult(
        int Expected,
        int Count,
        decimal Total,
        int DistinctIds,
        int NullItems,
        IReadOnlyList<Exception> Errors)
    {
        public bool IsCorrect =>
            Count == Expected && Total == Expected && DistinctIds == Expected && NullItems == 0 && Errors.Count == 0;

        public string Describe() =>
            $"expected {Expected}, count {Count}, total {Total}, distinct ids {DistinctIds}, " +
            $"null items {NullItems}, exceptions {Errors.Count}";
    }
}
