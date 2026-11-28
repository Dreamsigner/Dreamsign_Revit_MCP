using System.Diagnostics;

namespace Dreamsign.Scripting;

/// <summary>
/// Cooperative execution deadline. The compiler inserts <see cref="Check"/> into every loop body,
/// local function, method and lambda block of a script; the host opens a scope around the run.
/// This bounds accidental endless loops; it is not a security sandbox.
/// </summary>
public static class ScriptDeadline
{
    private static readonly AsyncLocal<long?> DeadlineTimestamp = new();

    /// <summary>Starts a deadline for the current execution flow; disposing restores the previous one.</summary>
    public static IDisposable Start(TimeSpan budget)
    {
        var previous = DeadlineTimestamp.Value;
        DeadlineTimestamp.Value = Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency);
        return new Scope(previous);
    }

    /// <summary>Throws <see cref="ScriptTimeoutException"/> once the current deadline has passed; no effect without a deadline.</summary>
    public static void Check()
    {
        var deadline = DeadlineTimestamp.Value;
        if (deadline is long limit && Stopwatch.GetTimestamp() > limit)
            throw new ScriptTimeoutException();
    }

    private sealed class Scope(long? previous) : IDisposable
    {
        public void Dispose() => DeadlineTimestamp.Value = previous;
    }
}

/// <summary>Raised when a script runs past its execution deadline.</summary>
public sealed class ScriptTimeoutException : Exception
{
    public ScriptTimeoutException()
        : base("Script exceeded its execution time")
    {
    }
}
