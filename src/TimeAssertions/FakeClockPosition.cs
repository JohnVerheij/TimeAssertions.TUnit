using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Time.Testing;

namespace TimeAssertions;

/// <summary>
/// Where the fake clock of an <see cref="ObservableFakeTimeProvider"/> stands, kept from the moves made through that
/// provider. Reading the clock itself fires the timers that are due, on the thread that reads it, and an advance on another
/// thread can then return before its timers have fired. So the provider does not read it when a timer is set.
/// </summary>
/// <remarks>Not thread-safe: the provider uses it under its lock, except <see cref="Read"/>.</remarks>
/// <param name="fake">The fake clock, which has not moved yet.</param>
internal sealed class FakeClockPosition(FakeTimeProvider fake)
{
    /// <summary>The moves that may not have reached the clock yet, by the thread that makes them.</summary>
    private readonly Dictionary<int, long> _moves = [];

    /// <summary>The clock's time in ticks once every move has reached it.</summary>
    private long _latest = fake.Start.Ticks;

    /// <summary>The thread that moved the clock last, or 0 when none did.</summary>
    private int _lastMover;

    /// <summary>Gets the clock's time, as far as the current thread can tell.</summary>
    public ClockTime Time => _moves.Count is 0
        ? new(_latest, _latest)
        : new(_latest - _moves.Where(IsOnAnotherThread).Sum(static move => move.Value), _latest);

    /// <summary>Gets whether the current thread moved the clock last.</summary>
    public bool IsMovedByCurrentThread => _lastMover == Environment.CurrentManagedThreadId;

    /// <summary>Reads the clock itself. Callers must not hold a lock, since that can fire timers. In the callback of a timer
    /// it cannot: the clock fires one timer at a time.</summary>
    /// <returns>The clock's time, or <see langword="null"/> while <see cref="FakeTimeProvider.AutoAdvanceAmount"/> is set: the
    /// read would then move the clock.</returns>
    public DateTimeOffset? Read() => fake.AutoAdvanceAmount == TimeSpan.Zero ? fake.GetUtcNow() : null;

    /// <summary>Counts a move that the current thread is about to make.</summary>
    /// <param name="ticks">The distance in ticks.</param>
    public void StartMove(long ticks)
    {
        _lastMover = Environment.CurrentManagedThreadId;
        _moves[_lastMover] = ticks;
        _latest += ticks;
    }

    /// <summary>Notes that the current thread's move, if it makes one, has reached the clock: the move has returned, or it is
    /// firing timers.</summary>
    public void EndMove() => _moves.Remove(Environment.CurrentManagedThreadId);

    /// <summary>Takes over the clock's time after a move that was not made through the provider.</summary>
    /// <param name="ticks">The clock's time in ticks.</param>
    public void Reset(long ticks) => _latest = ticks;

    /// <summary>Tells whether a move is made by another thread than the current one.</summary>
    /// <param name="move">The move.</param>
    /// <returns>Whether another thread makes it.</returns>
    private static bool IsOnAnotherThread(KeyValuePair<int, long> move) => move.Key != Environment.CurrentManagedThreadId;
}
