// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Collections.Concurrent;

namespace ScenarioBuilder.Api.Infrastructure;

/// <summary>
/// One request at a time for each key, in this process (the database is one file, so there is one). A scenario's
/// release and the executions made from it take turns, as do the moves of an execution's clock, since each reads, writes
/// to Chronicle and then saves.
/// </summary>
public sealed class KeyedLocks
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new();

    public static string Scenario(int id) => $"scenario:{id}";

    public static string Execution(int id) => $"execution:{id}";

    /// <summary>Waits for <paramref name="key"/>'s turn; dispose the result to end it.</summary>
    public async Task<IDisposable> Hold(string key, CancellationToken ct)
    {
        var gate = gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Turn(gate);
    }

    private sealed class Turn(SemaphoreSlim gate) : IDisposable
    {
        private int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0)
                gate.Release();
        }
    }
}
