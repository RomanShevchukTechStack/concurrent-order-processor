namespace OrderProcessor.App;

/// <summary>
/// Stage 2, first step. Same sequential order as the baseline, but file and HTTP calls are
/// asynchronous. It is not faster yet: each order still waits for the previous one.
/// </summary>
public sealed class AsyncOrderProcessor(ProductApiClient client)
{
    /// <summary>
    /// Cancelling stops the run and returns the orders handled so far, marked as cancelled.
    /// A failed order never stops the run; only the token does.
    /// </summary>
    public async Task<ProcessingReport> ProcessAsync(string inputPath, CancellationToken ct = default)
    {
        var report = new ProcessingReport();
        var lineNumber = 0;

        try
        {
            await foreach (var line in File.ReadLinesAsync(inputPath, ct))
            {
                lineNumber++;
                if (lineNumber == 1 || string.IsNullOrWhiteSpace(line))
                {
                    continue; // header or blank line
                }

                if (!OrderParser.TryParse(line, lineNumber, out var order, out var failure))
                {
                    report.AddFailed(failure!);
                    continue;
                }

                report.AddResult(order!, await client.GetAsync(order!.ProductId, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            report.MarkCancelled();
        }

        return report;
    }
}