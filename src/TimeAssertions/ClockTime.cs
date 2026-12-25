using System.Runtime.InteropServices;

namespace TimeAssertions;

/// <summary>A time of the fake clock in ticks: exact, or between two times while another thread moves the clock.</summary>
/// <param name="Earliest">The time without the moves that may not have reached the clock yet.</param>
/// <param name="Latest">The time with those moves.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ClockTime(long Earliest, long Latest)
{
    /// <summary>Gets the time, or <see langword="null"/> when it is not exact.</summary>
    public long? Exact => Earliest == Latest ? Latest : null;
}
