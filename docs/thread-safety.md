# Thread-safe result aggregation (PDP 2.1)

Goal: in stage 3 many orders are processed at once and every worker writes its result into one
`ProcessingReport`. The report must count each successful order exactly once and keep the total
correct, whatever the timing.

## What was unsafe

Before 2.1, `ProcessingReport` used two plain `List<T>` fields with no synchronization, and the
`Processed` and `Failed` properties returned the live lists. This was fine while one thread wrote
the report. With several writers:

- `List<T>.Add` is a read-modify-write of the internal array and `_size`. Two threads can write the
  same slot, leave a slot empty (`null`), or corrupt the list during a resize.
- `total += x` is read, add, write. Two threads can read the same value, and one update is lost.
- Reading the live list while another thread adds can throw (`Sum`, `GroupBy`, enumeration).

## Fix

| Change | Why |
|---|---|
| One private `_gate` object; `AddProcessed`, `AddFailed`, `MarkCancelled` and all reads take `lock (_gate)` | All shared state is touched only under one lock, so no lost or duplicated updates, and every write is visible to later readers |
| `Processed` and `Failed` return array copies taken under the lock | A reader never enumerates a list that is being modified |
| `ToText()` copies the flag and both lists in one lock, then formats outside it | The text is from one consistent moment and the lock is held only briefly |
| Output sorted by `OrderId` (failed: then category, detail) | Concurrent writers finish in any order; sorting makes equal results give equal text |

`decimal` addition is exact, so the grand total does not depend on order either.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| `Interlocked` counters + `ConcurrentBag<T>` | `Interlocked` has no `decimal`; separate atomic fields do not give one consistent state of list + total; bag has no order |
| `ConcurrentQueue<T>` only | Safe adds, but the total and the two lists still need a consistent snapshot |
| `Channel<T>` with one reader that aggregates | No shared state at all, but more code; kept for the optional producer/consumer stretch goal |
| Per-worker results merged at the end | No contention, but more plumbing and no partial result on cancel |

`lock` was chosen as the smallest correct change. The lock is held for nanoseconds while each order
waits milliseconds for an HTTP call, so contention is not expected. This is to be confirmed by
profiling in 3.2.

## Tests

| Test | What it shows |
|---|---|
| `ReportConcurrencyTests.Unsafe_aggregation_loses_or_duplicates_updates` | 16 threads started together by a `Barrier`, 2,000 adds each, into a test-only `UnsafeAggregator` (plain `List` and `+=`). Repeats rounds until the result is wrong |
| `ReportConcurrencyTests.Safe_aggregation_is_exact_in_every_round` | Same load on `ProcessingReport`, 50 rounds: count, total and distinct `OrderId`s are exact every round |
| `ReportConcurrencyTests.AddResult_concurrently_counts_each_order_once` | Concurrent `AddResult` with found, unknown and API error lookups: processed + failed = input, no duplicate ids |
| `ReportConcurrencyTests.Reading_while_writing_does_not_throw` | Reads `Processed`, `Failed`, `GrandTotal`, `Cancelled`, `ToText()` in a loop during writes |
| `ProcessingReportTests.Output_order_does_not_depend_on_insertion_order` | Same results added in different order give the same text |
| `ProcessorIntegrationTests.Parallel_feeding_gives_same_report_as_sequential` | 400 orders, 8 parallel API calls against the in-memory API, no errors: text identical to the sequential processor |
| `ProcessorIntegrationTests.Parallel_feeding_with_api_errors_counts_each_order_once` | Same with 20% API errors: all 400 orders present once, failure counts per reason equal to sequential, totals correct |

The parallel loop in the integration tests is test-only. The app still processes orders
sequentially until stage 3.

## Results

Unsafe version, 32,000 adds expected (16 threads x 2,000), first failing round:

| Measure | Expected | Got |
|---|---|---|
| Count | 32000 | 15136 |
| Total | 32000 | 11668 |
| Distinct order ids | 32000 | 13094 |
| Empty (`null`) slots | 0 | 2042 |

In other runs the list was so corrupted that reading it threw
`ArgumentException: Source array was not long enough`. The test counts that as a wrong result too.
The race showed up in the first round in every run observed.

Safe version: 50 of 50 rounds exact. All concurrency tests passed 20 runs in a row; the parallel
integration tests passed 10 runs in a row.

Note: a passing race test does not prove safety, it only shows the safe version survives a hard
attempt. The proof is that all shared state in `ProcessingReport` is accessed only under `_gate`.

## Stage 3 note

The test API fails "the Nth request for a product". With parallel calls, which order sends that Nth
request depends on timing, so with simulated errors the set of failed orders can differ between
runs while the counts per reason stay the same. The grand total can differ too, because different
orders succeed. Repeated-run checks in 2.2 should compare failure counts per reason and "each order
once" when errors are simulated, and exact report text only for runs without errors.
