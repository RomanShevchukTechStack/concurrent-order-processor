using OrderProcessor.App;

namespace OrderProcessor.Tests;

public class BenchmarkStoreTests
{
    [Fact]
    public async Task Append_writes_header_row_and_markdown()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var row = new BenchmarkRow(
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "abc", "async", 2,
                "0", "0", "1", 1, new Measurement(5, 1.0, 1.0, 0, 0, 0), 2, 0, 10m);

            await BenchmarkStore.AppendAsync(dir, row);
            await BenchmarkStore.AppendAsync(dir, row);

            Assert.Equal(3, (await File.ReadAllLinesAsync(Path.Combine(dir, "results.csv"))).Length);
            Assert.Contains("| abc |", await File.ReadAllTextAsync(Path.Combine(dir, "README.md")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task DescribeCommit_completes_without_hanging()
    {
        var commit = await BenchmarkStore.DescribeCommitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(string.IsNullOrWhiteSpace(commit));
    }
}
