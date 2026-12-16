# Async pitfalls review (PDP 1.3)

Scope: `src/` and `tests/`. Searched for `.Result`, `.Wait()`, `GetAwaiter().GetResult()`, `async void`,
`Task.Run`, forgotten awaits, `Thread.Sleep` and blocking I/O inside async methods.
No `async void`, `.Result`, `.Wait()` or forgotten awaits were found.

## Fixed

| # | Where | Cause | Fix |
|---|---|---|---|
| 1 | `BenchmarkStore.Git` | Redirected stdout and stderr, but read only stdout with a blocking `ReadToEnd()`, then `WaitForExit()`. If git wrote enough to stderr to fill the pipe, git blocks and the app waits forever (deadlock). | Read stdout and stderr at the same time with `ReadToEndAsync`, then `WaitForExitAsync`. Method is now `GitAsync`. |
| 2 | `Program.RunProcess`, `SaveBenchmark`, `BenchmarkStore.Append` | Blocking file I/O (`File.WriteAllText`, `AppendAllText`, `ReadAllLines`) inside async methods holds a thread during the write. | Use the async file APIs. `Append` is now `AppendAsync`, `DescribeCommit` is now `DescribeCommitAsync`. |
| 3 | `BenchmarkStore.AppendAsync` | Read-modify-write with no serialization (check CSV exists, write header, append row, rebuild README from the CSV). Concurrent callers could write two headers, append against different snapshots, and overwrite each other's README. | The whole sequence runs under a `SemaphoreSlim(1, 1)` async lock. Covers calls in one process only, not several processes on the same directory. |
| 4 | Build settings | Nothing stopped a future forgotten `await` or an `async` method without `await`. | `CS4014` and `CS1998` are errors in `OrderProcessor.App.csproj`. |

New tests: `BenchmarkStoreTests` (async append, 20 concurrent appends give one header and all rows, and commit lookup finishes within 10 s).

## Checked, kept on purpose

| Where | Why it is fine |
|---|---|
| `ProductApiClient.Get`, `SequentialOrderProcessor` | The stage 1 baseline is blocking by design, to compare with async. It never runs inside the async path. |
| `ProcessorIntegrationTests.SyncOverAsyncHandler` (`GetAwaiter().GetResult()`) | Test only. The in-memory test server supports only async calls, and the sync baseline needs `HttpClient.Send`. Console and xUnit have no sync context that could deadlock, and no production code uses it. |
| `Console.CancelKeyPress` handler calls `cts.Cancel()` | The handler is removed in `finally` before `cts` is disposed, so it cannot touch a disposed source. |
| No `ConfigureAwait(false)` | Console app and tests have no `SynchronizationContext`. Add it if the code moves into a shared library. |
