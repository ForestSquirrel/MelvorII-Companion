// SPDX-License-Identifier: MIT
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>
/// JobSlot: a repeated start for the same key joins the running job (the UI restarts the All enemies run on every save
/// re-read; cancelling and restarting a run that outlasts the save interval piled up workers and memory).
/// </summary>
public class JobSlotTests
{
    private static Func<JobSlot<string>.Job, CancellationToken, Action<string>, string> Blocking(ManualResetEventSlim gate) =>
        (_, cancel, _) => { gate.Wait(cancel); return "done"; };

    [Fact]
    public async Task Same_key_joins_the_running_job()
    {
        var slot = new JobSlot<string>();
        using var gate = new ManualResetEventSlim();
        var first = slot.Start("start", Blocking(gate), "k");
        var again = slot.Start("start", Blocking(gate), "k");
        Assert.Same(first, again);
        Assert.False(first.Cancel.IsCancellationRequested);
        gate.Set();
        await first.Task!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("done", first.Latest);
    }

    [Fact]
    public async Task Other_key_or_no_key_replaces_and_cancels_the_running_job()
    {
        var slot = new JobSlot<string>();
        using var gate = new ManualResetEventSlim();
        var first = slot.Start("start", Blocking(gate), "a");
        var second = slot.Start("start", Blocking(gate), "b");
        Assert.NotSame(first, second);
        Assert.True(first.Cancel.IsCancellationRequested);
        var third = slot.Start("start", Blocking(gate));
        Assert.NotSame(second, third);
        Assert.True(second.Cancel.IsCancellationRequested);
        gate.Set();
        await Task.WhenAll(first.Task!, second.Task!, third.Task!).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Cancelled.", first.Error);
        Assert.Equal("Cancelled.", second.Error);
        Assert.Equal("done", third.Latest);
        Assert.Null(third.Error);
    }

    [Fact]
    public async Task Cancellation_before_work_returns_keeps_the_last_progress_report()
    {
        var slot = new JobSlot<string>();
        var job = slot.Start("start", (running, _, report) =>
        {
            report("working");
            slot.Cancel(running.Id);
            return "stale result";
        });
        await job.Task!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(job.Finished);
        Assert.Equal("Cancelled.", job.Error);
        Assert.Equal("working", job.Latest);
    }

    [Fact]
    public async Task Same_key_after_finishing_starts_a_new_job()
    {
        var slot = new JobSlot<string>();
        var first = slot.Start("start", (_, _, _) => "done", "k");
        await first.Task!.WaitAsync(TimeSpan.FromSeconds(10));
        SpinWait.SpinUntil(() => first.Finished, TimeSpan.FromSeconds(10));
        Assert.NotSame(first, slot.Start("start", (_, _, _) => "done", "k"));
    }
}
