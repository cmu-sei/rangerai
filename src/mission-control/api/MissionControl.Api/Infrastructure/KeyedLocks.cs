// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// One request at a time for each key, in this process (the database is one file, so there is one). The writes of a
/// scenario's Chronicle record and the executions made from it take turns, as do the moves of an execution's clock,
/// since each reads, writes to Chronicle and then saves.
/// </summary>
public sealed class KeyedLocks
{
    /// <summary>Each key's gate and how many requests hold or wait for it; a gate nobody wants is dropped.</summary>
    private readonly Dictionary<string, (SemaphoreSlim Gate, int Wanted)> gates = [];

    public static string Scenario(int id) => $"scenario:{id}";

    public static string Execution(int id) => $"execution:{id}";

    /// <summary>Waits for <paramref name="key"/>'s turn; dispose the result to end it.</summary>
    public async Task<IDisposable> Hold(string key, CancellationToken ct)
    {
        SemaphoreSlim gate;
        lock (gates)
        {
            var entry = gates.TryGetValue(key, out var found) ? found : (Gate: new SemaphoreSlim(1, 1), Wanted: 0);
            gate = entry.Gate;
            gates[key] = (gate, entry.Wanted + 1);
        }
        try
        {
            await gate.WaitAsync(ct);
        }
        catch
        {
            Leave(key);
            throw;
        }
        return new Turn(this, key, gate);
    }

    /// <summary>Takes <paramref name="key"/>'s turn if nobody has it, without waiting; null when someone does.</summary>
    public IDisposable? TryHold(string key)
    {
        SemaphoreSlim gate;
        lock (gates)
        {
            var entry = gates.TryGetValue(key, out var found) ? found : (Gate: new SemaphoreSlim(1, 1), Wanted: 0);
            gate = entry.Gate;
            gates[key] = (gate, entry.Wanted + 1);
        }
        if (gate.Wait(0))
            return new Turn(this, key, gate);
        Leave(key);
        return null;
    }

    private void Leave(string key)
    {
        lock (gates)
        {
            var (gate, wanted) = gates[key];
            if (wanted > 1)
                gates[key] = (gate, wanted - 1);
            else
                gates.Remove(key);
        }
    }

    private sealed class Turn(KeyedLocks locks, string key, SemaphoreSlim gate) : IDisposable
    {
        private int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) != 0)
                return;
            gate.Release();
            locks.Leave(key);
        }
    }
}
