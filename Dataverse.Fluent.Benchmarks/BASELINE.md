# Benchmark baseline

The last recorded results of the `EndToEnd` benchmarks. Compare the **Allocated** column first: it does not depend on
the machine, while the times do. See [CONTRIBUTING.md](../CONTRIBUTING.md#benchmarks) for how to run them.

- Recorded 2026-12-06, on `release/2.0.0` at commit `717e3a5`.
- .NET 10.0.15, Arm64, Windows. BenchmarkDotNet 0.15.8.
- Run with `--job short` (3 warm-up and 3 measured iterations), so the times are rough: the Error column is wide.
  Record a default run when a time matters.

## Writes

| Method                                      | Mean     | Error     | StdDev    | Gen0   | Allocated |
|-------------------------------------------- |---------:|----------:|----------:|-------:|----------:|
| Create: Set x4                            | 6.099 μs | 26.907 μs | 1.4749 μs | 2.2583 |   9.32 KB |
| Create: Set on a [JsonConverter] property | 2.995 μs | 19.667 μs | 1.0780 μs | 1.3885 |   5.68 KB |
| Create: SetFrom                           | 5.213 μs | 15.031 μs | 0.8239 μs | 3.0212 |  12.43 KB |
| Update, returning the record              | 7.993 μs | 12.655 μs | 0.6937 μs | 2.1667 |   8.85 KB |

The `SetFrom` row was recorded 2026-12-06 with `--job short`, after #334. Before it: 14.5 KB.

## Reads

| Method                                            | Mean         | Error        | StdDev      | Gen0     | Gen1     | Gen2     | Allocated  |
|-------------------------------------------------- |-------------:|-------------:|------------:|---------:|---------:|---------:|-----------:|
| Retrieve one record                             |     5.640 μs |    31.013 μs |   1.6999 μs |   2.0142 |        - |        - |    8.24 KB |
| Retrieve one record, through AddDataverseClient |     5.415 μs |     1.918 μs |   0.1051 μs |   2.2278 |        - |        - |    9.15 KB |
| Retrieve one record, with an expand             |    14.297 μs |    39.107 μs |   2.1436 μs |   3.4790 |        - |        - |   14.26 KB |
| Delta page, 2000 rows                           | 4,695.819 μs | 6,122.756 μs | 335.6089 μs | 546.8750 | 453.1250 | 156.2500 | 3823.56 KB |

## Query pages

| Method                       | Rows | Mean        | Error       | StdDev    | Gen0      | Gen1      | Gen2     | Allocated   |
|----------------------------- |----- |------------:|------------:|----------:|----------:|----------:|---------:|------------:|
| Query page                 | 100  |    180.5 μs |  1,392.8 μs |  76.35 μs |   48.8281 |   14.6484 |        - |   202.83 KB |
| Query page, with an expand | 100  |    443.3 μs |    122.1 μs |   6.69 μs |   60.5469 |   48.8281 |  48.8281 |   369.97 KB |
| Query page                 | 5000 |  8,813.1 μs | 13,801.2 μs | 756.49 μs | 1343.7500 | 1187.5000 | 375.0000 |  9915.17 KB |
| Query page, with an expand | 5000 | 27,010.0 μs |  9,716.1 μs | 532.57 μs | 2000.0000 | 1406.2500 | 343.7500 | 18093.48 KB |

## Batches

| Method                                       | Mean     | Error     | StdDev    | Gen0      | Gen1      | Gen2     | Allocated |
|--------------------------------------------- |---------:|----------:|----------:|----------:|----------:|---------:|----------:|
| Batch of 1000 creates                      | 4.081 ms |  7.033 ms | 0.3855 ms |  906.2500 |  859.3750 | 234.3750 |   6.15 MB |
| Batch of 1000 creates, through WithOptions | 7.495 ms | 23.128 ms | 1.2677 ms | 1531.2500 |  812.5000 | 312.5000 |   9.43 MB |
| Batch of 1000 retrieves                    | 7.610 ms |  6.030 ms | 0.3305 ms | 1296.8750 | 1039.0625 | 492.1875 |   6.33 MB |

Recorded 2026-12-06 with `--job short`, after #333. Before it: 16.07 ms and 16.58 MB, 16.07 ms and 19.86 MB, and
15.56 ms and 17.77 MB.

## Bulk

| Method                          | Mean     | Error    | StdDev   | Gen0       | Gen1      | Gen2      | Allocated |
|-------------------------------- |---------:|---------:|---------:|-----------:|----------:|----------:|----------:|
| Bulk create of 10,000 records | 35.42 ms | 1.184 ms | 3.474 ms | 14400.0000 | 1400.0000 |  800.0000 |  63.91 MB |

Recorded 2026-12-06 with the default job, after #336.

## Heap held by a bulk create

`dotnet run -c Release -- bulk-heap`: a bulk create of 50,000 records in requests of 1000 holds **36.3 MB** while the
first request is on its way.
