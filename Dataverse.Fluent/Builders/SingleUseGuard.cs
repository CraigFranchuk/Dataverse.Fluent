namespace Dataverse.Fluent.Builders;

/// <summary>
/// Lets a builder be executed once. A builder holds the state of one request; running it twice would
/// silently repeat a write or reuse options meant for another call.
/// </summary>
/// <remarks>
/// <para>A mutable struct: declare the field without <see langword="readonly"/>.</para>
/// <para>
/// A terminal method calls <see cref="ThrowIfUsed"/> first, then validates and builds its request, and calls
/// <see cref="Use"/> only once the request is ready to send or return. A call that fails validation sends nothing, so it
/// leaves the builder usable, and the caller can correct it and call again.
/// </para>
/// </remarks>
internal struct SingleUseGuard
{
    private const string AlreadyExecuted =
        "This builder instance has already been executed and cannot be reused. Create a new builder for each operation.";

    private int _used;

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> when the builder was already used, without marking it.
    /// </summary>
    public void ThrowIfUsed()
    {
        if (Volatile.Read(ref _used) != 0)
            throw new InvalidOperationException(AlreadyExecuted);
    }

    /// <summary>
    /// Marks the builder as used. Throws <see cref="InvalidOperationException"/> when it already was.
    /// </summary>
    public void Use()
    {
        if (Interlocked.CompareExchange(ref _used, 1, 0) != 0)
            throw new InvalidOperationException(AlreadyExecuted);
    }
}
