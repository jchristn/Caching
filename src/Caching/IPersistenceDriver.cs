namespace Caching
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Persistence driver interface. Implement this interface for custom persistence.
    /// All methods are async for non-blocking I/O operations.
    /// </summary>
    /// <remarks>
    /// The driver mirrors the cache; it is not a read-through or write-behind backing store. The cache calls
    /// <see cref="WriteAsync"/> when an entry is added or replaced; <see cref="DeleteAsync"/> when an entry is removed,
    /// evicted, or expires; <see cref="ClearAsync"/> on clear; and <see cref="EnumerateAsync"/> and
    /// <see cref="GetAsync"/> only from Prepopulate. A cache miss never calls the driver. To cache a store that must
    /// keep entries the cache evicts, use the cache without a driver and read and write the store yourself.
    /// </remarks>
    /// <typeparam name="T1">Type of key.</typeparam>
    /// <typeparam name="T2">Type of value.</typeparam>
    public interface IPersistenceDriver<T1, T2>
    {
        /// <summary>
        /// Delete data by its key.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteAsync(T1 key, CancellationToken cancellationToken = default);

        /// <summary>
        /// Delete all persisted contents.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ClearAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Retrieve data by its key.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Data.</returns>
        Task<T2> GetAsync(T1 key, CancellationToken cancellationToken = default);

        /// <summary>
        /// Write data associated with a key.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="data">Data.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteAsync(T1 key, T2 data, CancellationToken cancellationToken = default);

        /// <summary>
        /// Check if data exists for a given key.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>True if exists.</returns>
        Task<bool> ExistsAsync(T1 key, CancellationToken cancellationToken = default);

        /// <summary>
        /// Enumerate keys.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>List of keys.</returns>
        Task<List<T1>> EnumerateAsync(CancellationToken cancellationToken = default);
    }
}
