# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

A C# NuGet package providing thread-safe FIFO (first-in-first-out) and LRU (least-recently-used) cache implementations with support for events, persistence, and expiration.

**Targets:** .NET Standard 2.0/2.1, .NET 8.0, .NET 10.0

## Build and Test Commands

```bash
# Build the entire solution
dotnet build src/Caching.sln

# Build in Release mode (creates NuGet package)
dotnet build src/Caching.sln --configuration Release

# Build only the library
dotnet build src/Caching/Caching.csproj

# Run the basic test application
dotnet run --project src/Test/Test.csproj

# Run the persistence test application
dotnet run --project src/Test.Persistence/Test.Persistence.csproj

# Run the events test application
dotnet run --project src/Test.Events/Test.Events.csproj
```

## Architecture

### Core Components

**Cache Implementations** (`FIFOCache<T1, T2>`, `LRUCache<T1, T2>`)
- Both inherit from abstract base class `CacheBase<T1, T2>` (src/Caching/CacheBase.cs)
- T1 is the key type, T2 is the value type
- Thread-safe via internal `_CacheLock` object
- Internally store data in `Dictionary<T1, DataNode<T2>>` (`_Cache`), a `LinkedList<T1>` in eviction order (`_Order`), and the set of keys that have an expiration (`_Expiring`). Every add and removal goes through `CacheBase.InsertEntry`/`RemoveEntry`/`EvictFromHead` so the three stay in step; never touch `_Cache` directly. Eviction takes entries off the head of `_Order` (O(1) per entry); never sort the cache
- Both run a background `ExpirationTask` for automatic expiration handling; it checks only `_Expiring`

**DataNode** (src/Caching/DataNode.cs:9)
- Wraps cached values with metadata: `Added`, `LastUsed`, `Expiration`
- Tracks when entries were added and last accessed
- `Added`/`LastUsed` are informational only; ordering uses the internal `AddedSequence`/`LastUsedSequence`, stamped from `CacheSequence.Next()` (src/Caching/CacheSequence.cs), a process-wide `Interlocked` counter. Never order entries by wall-clock time: operations within one clock tick tie, and the tie falls back to dictionary slot order.

**Key Behavioral Differences:**
- **FIFO**: Eviction, `Oldest()`, and `Newest()` use `AddedSequence` - oldest entries are removed first regardless of access patterns (src/Caching/FIFOCache.cs:451)
- **LRU**: Eviction uses `LastUsedSequence` - least recently accessed entries are removed first; `MarkAccessed` (src/Caching/CacheBase.cs) refreshes it

### Persistence Layer

**IPersistenceDriver<T1, T2>** (src/Caching/IPersistenceDriver.cs:8)
- Async interface implemented for custom persistence. It mirrors the cache: `WriteAsync` on add, `DeleteAsync` on remove, eviction, and expiration, `ClearAsync` on clear; `GetAsync` only from `Prepopulate` (never on a miss)
- Reference implementation: `Test.Persistence.PersistenceDriver` (src/Test.Persistence/PersistenceDriver.cs:8) - simple file-based storage

### Events System

**CacheEvents<T1, T2>** (src/Caching/CacheEvents.cs)
- Provides event hooks for cache operations: `Added`, `Removed`, `Replaced`, `Evicted`, `Expired`, `Prepopulated`, `Cleared`, `Disposed`
- Events are invoked synchronously after the operation completes
- Access via `cache.Events.EventName += handler`

### Expiration Mechanism

- Background task runs every `ExpirationIntervalMs` (default: 1000ms) checking entries that have an expiration
- Memory: `DataNode.Size` holds the size counted when the entry was added; removal subtracts exactly that, never a fresh `EstimateSize`
- Expired entries trigger the `Expired` event and are removed automatically (src/Caching/FIFOCache.cs:435)
- Expiration timestamps must be in UTC and in the future

### Telemetry

- BCL-only: `Meter` and `ActivitySource` named `Caching` (src/Caching/CacheInstrumentation.cs). No OpenTelemetry/Radiant/exporter dependency in the library.
- Every telemetry name lives in `CacheTelemetryNames` (src/Caching/CacheTelemetryNames.cs); names are public contract.
- Public operations in `FIFOCache`/`LRUCache` are thin wrappers (timestamp, span, outcome via exception filter) around private `*Core` methods holding the logic.
- Persistence calls go through `CacheBase.InvokePersistenceAsync`, lock waits through `WaitAtomicLock[Async]`, factories through `InvokeValueFactory[Async]`.
- `LRUCache.cs` mirrors `FIFOCache.cs` exactly except for eviction ordering (`LastUsedSequence` vs `AddedSequence`), names, and `TelemetryCacheType`.
- Labels must stay bounded; never record keys or values. Telemetry is best-effort and must never change cache behavior.
- Documented in TELEMETRY.md; covered by src/Test.Shared/CacheTelemetryTestSuite.cs.

## Code Patterns

**Eviction Logic:**
- When capacity is reached, the oldest (FIFO) or least recently used (LRU) `EvictCount` entries are removed
- Uses LINQ `.OrderBy()` on the sequence and `.Take(EvictCount)` to select entries to evict (src/Caching/FIFOCache.cs:451)
- Persistence layer is notified of all deletions

**Thread Safety:**
- All public methods use `lock (_CacheLock)` for synchronization
- Get operations call `MarkAccessed` within the lock (updates `LastUsed` and `LastUsedSequence`)

**Try Pattern:**
- Methods with `Try` prefix (`TryGet`, `TryAddReplace`, `TryGetOrAdd`, `TryRemove`) return false (out = default) for every failure; the only exception they throw is `ObjectDisposedException`
- Implemented with `catch (Exception e) when (!(e is ObjectDisposedException))`; telemetry still records the swallowed failure

## NuGet Package Details

- Package ID: `Caching`
- Current version: see `<Version>` in src/Caching/Caching.csproj
- Package is generated on Release builds (`GeneratePackageOnBuild`)
- XML documentation is auto-generated (Caching.xml)
