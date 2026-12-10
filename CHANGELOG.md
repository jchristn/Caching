# Change Log

## v5.1.6

### Performance
- **Eviction is O(1) per entry.** `FIFOCache` and `LRUCache` found eviction victims by sorting every entry
  (`OrderBy` on the sequence) while holding the cache lock: once per capacity eviction, and once **per evicted
  entry** for memory-based eviction. With 100,000 entries each eviction took about 0.9 ms, and every other
  operation on the cache waited. Entries are now kept in a linked list in policy order (insertion for FIFO, use for
  LRU), and victims come off its head. 100,000 evictions at that size now take about 0.1 s instead of about 90 s.
- **The expiration sweep only looks at entries that have an expiration.** It used to scan every entry every
  `ExpirationIntervalMs` (default 1 s) under the cache lock, even when no entry could expire.

### Bug Fixes
- **Memory accounting with values that change after being added**: `CurrentMemoryBytes` was increased by
  `SizeEstimator(value)` on add and decreased by calling `SizeEstimator` again on remove, replace, eviction, and
  expiration. For a mutable value that changed size in between, or after `SizeEstimator` was replaced, the two
  differed, so `CurrentMemoryBytes` drifted permanently (it could go negative) and `MaxMemoryBytes` was enforced
  against the wrong total. Each entry now remembers the size it was added with, and exactly that is subtracted.
  Re-adding a changed object with `AddReplace` counts its new size.

### Documentation
- README: persistence semantics (the driver mirrors the cache, and eviction deletes from it), a cache-aside example
  for putting a cache in front of a database, how memory accounting treats changed values, and sharding caches for
  high read concurrency.
- `IPersistenceDriver` XML docs state when each method is called.

### Tests
- New cases: `Eviction/CapacityEvictionScales`, `Eviction/PolicyOrderAtScale`, `Memory/MemoryEvictionScales`,
  `Memory/MutableValueAccounting`, `Memory/EstimatorChangeAccounting`, `Expiration/SweepOnlyExpiring`, and
  `Expiration/ExpiringKeyReplaced`. On 5.1.5 the scale cases exceed their 5 s budget by more than an order of
  magnitude and the accounting cases fail; the expiration cases check that the new sweep bookkeeping stays correct.

No public API changes.


## v5.1.4

### Bug Fixes
- **Eviction order with tied timestamps**: `FIFOCache` ordered entries by `DataNode.Added` and `LRUCache` by `DataNode.LastUsed`, both `DateTime.UtcNow` values. Entries added or used within the same clock tick tied, and the tie was broken by `Dictionary` enumeration order, which after any removal reflects slot reuse rather than insertion or use. As a result:
  - `LRUCache` could evict the most recently used entry instead of the least recently used one.
  - `FIFOCache` could evict a newer entry instead of the oldest one.
  - `Oldest()` and `Newest()` could return the wrong key.
  - Both capacity-based and memory-based (`MaxMemoryBytes`) eviction were affected.
- Ordering now uses a strictly increasing internal sequence, assigned when an entry is added and, for LRU, every time it is used (`Get`, `TryGet`, `GetOrDefault`, a `GetOrAdd`/`GetOrAddAsync` hit, or a replace). Operations that happen back to back are always ordered correctly, whatever the clock resolution.
- `DataNode.Added` and `DataNode.LastUsed` are still set as before, but they are now informational only: changing them no longer affects eviction, `Oldest()`, or `Newest()`. No public API changes.

### Tests
- New `Eviction` cases: `FifoTiedTimestamps`, `LruTiedTimestamps`, and `MemoryTiedTimestamps` force every entry onto the same timestamp, and `TightLoopOrder` checks exact FIFO and LRU retention over 2,000 operations run back to back with no delays. All four failed on 5.1.3.
- Removed the `Task.Delay` calls between operations in the eviction tests; they had been hiding this bug.

## v5.1.3

### Maintenance
- No library code or dependency changes; the `Caching` package's public API and behavior are unchanged from 5.1.2.
- Test dependencies updated: `Touchstone.Core`, `Touchstone.Cli`, `Touchstone.XunitAdapter`, `Touchstone.NunitAdapter` (0.1.12 -> 0.2.0), `NUnit` (4.6.1 -> 5.0.0), `NUnit.Analyzers` (4.14.0 -> 4.15.0), `NUnit3TestAdapter` (6.2.0 -> 6.3.0), `Microsoft.NET.Test.Sdk` (18.9.0 -> 18.10.1).

### Tests
- `GetOrAdd refreshes an existing sliding-expiration entry` used a 50ms timing margin and failed intermittently; margins widened to 100ms on each side.

## v5.1.2

### Bug Fixes
- **Consistent Try contract**: `TryGet`, `TryAddReplace`, `TryGetOrAdd`, and `TryRemove` now return `false` (with the `out` value set to `default`) for every failure, and throw only `ObjectDisposedException` after disposal. Previously:
  - `TryGet(null)` threw `ArgumentNullException`, while the other Try methods returned `false` for a null key.
  - `TryAddReplace` and `TryGetOrAdd` let persistence driver exceptions (for example `IOException`) escape.
  - `TryGetOrAdd` let value factory exceptions escape.
  - `TryRemove` let persistence driver exceptions escape.
- Failures swallowed by Try methods are still recorded by telemetry (`outcome="error"`, `caching.errors`, error span status).
- If the persistence driver fails, the in-memory change has already been applied, exactly as with the throwing variant; `false` means the operation did not fully complete.

### Tests
- New `TryHelpersNeverThrow` and `TryFailuresRecorded` cases; `ArgumentValidation` now expects `TryGet(null)` to return `false`.

## v5.1.1

### Bug Fixes
- **Expiration task resilience**: A non-cancellation exception from the persistence driver's `DeleteAsync` or from an `Expired` event handler previously ended the background expiration task for that cache permanently, and skipped the remaining entries in that sweep. Each expired entry is now processed independently, failures are recorded (`caching.errors{cache.component="expiration"}`, sweep `outcome="error"`), and the task keeps running.
- **Sync GetOrAdd/AddOrUpdate lock scope**: The synchronous `GetOrAdd` and `AddOrUpdate` ran the caller's factory, the persistence write, and `Added`/`Replaced`/`Evicted` handlers while holding the internal cache lock, blocking every other cache operation and deadlocking if that code waited on another thread using the cache. They now match the async variants: the lookup holds the cache lock briefly, and the factory, persistence, and events run outside it. GetOrAdd and AddOrUpdate remain serialized with each other.
- **ExpirationIntervalMs takes effect immediately**: Setting `ExpirationIntervalMs` after construction (the only way to set it) only applied after the pending wait on the previous interval (1000ms by default) elapsed. The pending wait is now re-evaluated against the new interval.

### Tests
- New Touchstone `Resilience` suite (5 cases) reproducing each bug.

## v5.1.0

### New Features
- **Built-in telemetry**: Metrics and traces through the BCL `Meter` and `ActivitySource`, both named `Caching`. No OpenTelemetry or exporter dependency; effectively free until a collector subscribes. See `TELEMETRY.md`.
- **Metrics**: `caching.operation.duration` (per operation and outcome), `caching.lookups` (hit/miss), `caching.evictions` (by reason), `caching.expirations`, `caching.prepopulated`, `caching.errors` (by component and error type), `caching.persistence.duration` and `caching.persistence.calls`, `caching.expiration.sweep.duration` and `caching.expiration.sweep.last_success`, `caching.lock.wait.duration` and `caching.lock.waiting`, and gauges for entries, capacity, evict count, memory usage and limit, expiration interval, and build info.
- **Traces**: spans for every mutation, `stage:lock_wait` and `stage:value_factory` stages inside `GetOrAdd`/`AddOrUpdate`, a client span per persistence driver call, and a root span (linked to the creating trace) per expiration sweep that removed entries. Optional lookup spans via `Telemetry.TraceLookups`.
- **`CacheBase.Name`**: cache name used as the `cache.name` label.
- **`CacheBase.Telemetry`**: per-instance `CacheTelemetrySettings` (`Enable`, `EnableMetrics`, `EnableTraces`, `TraceLookups`, `RecordExceptionMessages`).
- **`CacheTelemetryNames`**: public constants for every meter, source, instrument, attribute, and span name.

### Dependencies
- Adds `System.Diagnostics.DiagnosticSource` 10.0.12 on `netstandard2.0`, `netstandard2.1`, and `net8.0` (in-box on `net10.0`).

### Tests
- New Touchstone `Telemetry` suite (17 cases) using in-memory `MeterListener`/`ActivityListener` capture, covering every instrument, span, failure path, cancellation, context propagation, and the no-listener path.

## v5.0.1

### Bug Fixes
- **Sliding expiration**: Refreshes entries using the original TTL instead of growing the expiration window on each access.
- **Concurrent GetOrAdd**: Ensures `GetOrAdd` and `GetOrAddAsync` only invoke the factory once for the same key under contention.
- **Concurrent AddOrUpdate**: Prevents lost updates when multiple callers update the same key concurrently.
- **Memory tracking**: `Prepopulate()` now updates `CurrentMemoryBytes` and honors `MaxMemoryBytes`.
- **Disposal consistency**: Read-only cache APIs now consistently throw `ObjectDisposedException` after disposal.

### Tests
- Migrated automated coverage to Touchstone shared descriptors with CLI, xUnit, and NUnit runners.

## v5.0.0 (Breaking Changes)

### Breaking Changes
- **Async-only persistence**: `IPersistenceDriver<T1, T2>` now uses async methods only (`WriteAsync`, `GetAsync`, `DeleteAsync`, `ClearAsync`, `ExistsAsync`, `EnumerateAsync`)
- **TryRemove signature**: Changed from `bool TryRemove(T1 key)` to `bool TryRemove(T1 key, out T2 val)` to return the removed value
- **Removed**: `IPersistenceDriverAsync` interface (consolidated into `IPersistenceDriver`)
- **Removed**: Deprecated `ICache<T1, T2>` type alias

### New Features
- **Async cache methods**: `AddReplaceAsync`, `GetOrAddAsync`, `AddOrUpdateAsync`, `RemoveAsync`, `ClearAsync`, `PrepopulateAsync`
- **GetOrDefault**: Returns default value instead of throwing when key not found
- **IEqualityComparer support**: Constructor parameter for custom key comparison
- **TimeSpan overloads**: `AddReplace(key, value, TimeSpan)` for relative expiration

### Bug Fixes
- **Thread-safe disposal**: `Dispose()` now holds lock for entire cleanup operation
- **Prepopulate race condition**: Fixed potential exception when another thread adds the same key during prepopulation

### Other
- Targets .NET 8.0 and .NET 10.0
- Improved exception handling in `TryAddReplace` (catches specific exceptions, not bare `Exception`)

## v4.0.0

- Expiration attribute for cached entries
- Statistics tracking (hit/miss counts, eviction counts, hit rate)
- Memory-based eviction with `MaxMemoryBytes` and `SizeEstimator`
- `GetOrAdd` and `AddOrUpdate` patterns
- Sliding expiration support
- More flexible persistence driver (interface instead of abstract class)

## v3.1.x

- `TryRemove` API
- Dependency updates
- Retargeting

## v3.0.x

- Breaking changes due to major code cleanup
- Allowed persistence driver to support non-string keys
- Prepopulation of persistence layer now a separate method `.Prepopulate()`
- Clearing the cache will now also clear the entire persistence layer

## v2.0.x

- Added persistence, prepopulation, and events
- `TryAddReplace` method

## v1.4.0

- `All()` API

## v1.3.5

- .NET 5.0 support
- IDisposable

## v1.3.4

- XML documentation
