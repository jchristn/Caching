# Caching fixes found while planning Redish's SQLite cache

Status: **implemented and released in 5.1.6**. Target was **5.1.6** (patch: no public API changes, no behavior changes beyond the fixes below).

Redish (a Redis-compatible server, `~/Code/RedisRespServer`) will keep its data in SQLite and use `LRUCache` as a
size-limited in-memory cache in front of it: up to millions of entries, a byte limit through `MaxMemoryBytes` and
`SizeEstimator`, values that are changed after they are added, and no cache expiration. Reviewing the library
for that use found the problems below. None is specific to Redish: any large cache hits them.

## 1. Eviction cost grows with the cache, under the cache lock

`FIFOCache` and `LRUCache` choose eviction victims by sorting every entry:

- Capacity eviction: `_Cache.OrderBy(x => x.Value.<Sequence>).Take(EvictCount)`, O(n log n) per eviction.
- Memory eviction: `_Cache.OrderBy(...).First()` inside a `while` loop, O(n log n) **per evicted entry**.

Both run while holding `_CacheLock`, so every other operation on the cache waits. At 100,000 entries with
`evictCount: 1`, each insert into a full cache sorts 100,000 entries.

**Fix.** Keep entries in an intrusive doubly linked list in policy order, alongside the dictionary:

- FIFO: new entries are appended; nothing moves on access. LRU: new entries are appended and `MarkAccessed`
  moves the entry to the tail (it already runs under `_CacheLock`).
- Replacing a key removes the old entry and appends the new one, as today.
- Eviction takes entries from the head: O(1) per entry. Memory eviction becomes O(entries evicted).
- Remove, expiration, Clear, Dispose, and Prepopulate keep the list in step with the dictionary.
- The internal `AddedSequence` and `LastUsedSequence` stay. `Oldest()` and `Newest()` keep their existing
  insertion-order meaning for both policies. FIFO can answer them from the list in O(1); LRU keeps its scan.
- The list link is an internal field on `DataNode<T>`; `DataNode`'s public surface is unchanged.

## 2. Memory accounting drifts when a cached value changes after it is added

`CurrentMemoryBytes` is increased by `EstimateSize(value)` when an entry is added, and decreased by calling
`EstimateSize` **again** when it is removed, replaced, evicted, or expired. If the value is a mutable object
that grew or shrank in between, or `SizeEstimator` was changed, the two estimates differ:

- `CurrentMemoryBytes` drifts permanently, and can go negative.
- A cache can then evict far more than it should, or stop enforcing `MaxMemoryBytes` at all.

**Fix.** Store the size estimated at add time on the entry (internal `DataNode` field) and subtract exactly that
amount when the entry leaves. Replacing a key re-estimates the new value, so a caller that changes a value in place
calls `AddReplace` with the same object to update its size.

## 3. The expiration sweep scans every entry each interval, under the cache lock

`ExpirationTask` runs `_Cache.Where(c => c.Value.Expiration != null && ...)` over all entries every
`ExpirationIntervalMs` (default 1 second), holding `_CacheLock`. A cache with a million entries and no expiring
entries still pays the full scan every second.

**Fix.** Track the keys of entries that have an expiration in an internal set (added on insert, removed when the
entry leaves) and sweep only those. Sliding expiration changes an entry's expiration time, not whether it has one,
so the set needs no update on access.

## 4. Documentation: persistence is a mirror, not a backing store

The persistence driver mirrors the cache: `WriteAsync` on add, `DeleteAsync` on remove, **eviction**, and
expiration, and `GetAsync` only from `Prepopulate`. That is tested and stays as is in a patch release, but it is
easy to misread as read-through or write-behind caching. With a database behind the driver, evicting an entry would
delete the database row.

**Fix (documentation only).**
- README: a "Persistence semantics" section stating when each driver method is called.
- A cache-aside example showing how to put the cache in front of a database without a driver: load on a miss,
  then write to the database and update the cache.
- XML docs on `IPersistenceDriver` and the `persistence` constructor parameters say the same.
- `CLAUDE.md` corrected: target frameworks are netstandard2.0, netstandard2.1, net8.0, net10.0 (not .NET 6);
  the base class is `CacheBase` in `CacheBase.cs` (not `ICache.cs`); `IPersistenceDriver` is an async interface.

## Out of scope (would need a minor release)

- Lock striping or a lock-free read path. `Get` must update LRU order, so it takes the cache lock. Callers with
  heavy read concurrency can shard across several caches by key hash (Redish will do this).
- A persistence mode that leaves the store alone on eviction.

## Tests (Touchstone, `src/Test.Shared`)

New cases. On 5.1.5 the scale cases exceed their budget by more than an order of magnitude (one eviction at
100,000 entries measured 0.9 ms, so 100,000 evictions take about 90 s; 5.1.6 takes about 0.1 s) and the
accounting cases fail (add 10, grow to 50, remove leaves -40). The expiration cases check that the new sweep
bookkeeping stays correct:

| Suite | Case | Checks |
|---|---|---|
| Eviction | `CapacityEvictionScales` | 200,000 inserts into a 100,000-entry cache with `evictCount: 1`, for each policy, within `ScaleBudget`; exact survivors |
| Eviction | `LruOrderAtScale` | After touching every other key of a full 50,000-entry LRU cache, the next 25,000 evictions remove exactly the untouched keys |
| Memory | `MemoryEvictionScales` | 100,000 inserts under `MaxMemoryBytes` that evict one entry each, within `ScaleBudget` |
| Memory | `MutableValueAccounting` | A value whose estimated size grows after being added: Remove, replace, eviction, expiration, and Clear all return `CurrentMemoryBytes` to exactly 0 |
| Memory | `EstimatorChangeAccounting` | Changing `SizeEstimator` while entries are cached does not change what their removal subtracts |
| Expiration | `SweepOnlyExpiring` | With 100,000 non-expiring entries and a few expiring ones, the expiring ones expire and the rest are untouched |
| Expiration | `ExpiringKeyReplaced` | A key replaced without an expiration no longer expires; a key replaced with one does |

The existing suites (including `TightLoopOrder`, the tied-timestamp cases, persistence, telemetry, and concurrency)
must pass unchanged. Run the full suite in Debug and Release, and through the console, xUnit, and NUnit runners.

## Release steps

1. Implement 1 to 4 in both `FIFOCache.cs` and `LRUCache.cs` (they stay mirrors), `DataNode.cs`, and `CacheBase.cs`.
2. Add the tests; run everything in Debug and Release.
3. Version 5.1.6 in `Caching.csproj`, with release notes; CHANGELOG entry; README "Current Release",
   "Persistence semantics", and cache-aside sections; TELEMETRY.md if any telemetry meaning changes (none expected);
   `CLAUDE.md` corrections.
4. Release build; check that the `.nupkg` and `.snupkg` are 5.1.6 and built from the final commit's sources.
5. Publish both to NuGet; commit and push to main; move this file to `archive/`.
