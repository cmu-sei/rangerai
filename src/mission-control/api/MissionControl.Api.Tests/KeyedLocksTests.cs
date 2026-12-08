// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Tests;

public class KeyedLocksTests
{
    [Fact]
    public async Task One_key_is_held_by_one_request_at_a_time_and_other_keys_dont_wait()
    {
        var locks = new KeyedLocks();
        var first = await locks.Hold("scenario:1", CancellationToken.None);

        var second = locks.Hold("scenario:1", CancellationToken.None);
        using (await locks.Hold("scenario:2", CancellationToken.None)) { }
        Assert.False(second.IsCompleted);

        first.Dispose();
        first.Dispose(); // ending a turn twice gives nobody a second one
        using var turn = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(locks.Hold("scenario:1", CancellationToken.None).IsCompleted);
    }

    [Fact]
    public async Task A_wait_that_is_cancelled_gives_up_its_place_and_the_key_is_free_once_its_holder_is_done()
    {
        var locks = new KeyedLocks();
        var holder = await locks.Hold("execution:7", CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        var waiting = locks.Hold("execution:7", cancel.Token);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        holder.Dispose();

        using var next = await locks.Hold("execution:7", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    }
}
