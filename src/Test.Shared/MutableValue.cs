namespace Test.Shared
{
    /// <summary>
    /// A cache value whose size changes after it is added, as a mutable object cached by reference does.
    /// </summary>
    public sealed class MutableValue
    {
        /// <summary>
        /// Gets or sets the size the test size estimator reports for this value.
        /// </summary>
        public long Size { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="MutableValue"/> class.
        /// </summary>
        /// <param name="size">The initial size.</param>
        public MutableValue(long size)
        {
            Size = size;
        }
    }
}
