// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class TaskQueueTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ConfirmationIsEvaluatedAtExecution(bool deferred, bool accepted)
    {
        int prompts = 0, calls = 0;
        var work = TaskQueue.WithConfirmation(() => { prompts++; return accepted; },
            () => { calls++; return Task.CompletedTask; });
        if (deferred)
        {
            var queue = new TaskQueue();
            queue.Enqueue("DISM", work);
            Assert.Equal(0, prompts);
            Assert.True(queue.TryDequeue(out _, out _, out work, out _));
        }
        await work();
        Assert.Equal(1, prompts);
        Assert.Equal(accepted ? 1 : 0, calls);
    }

    [Fact]
    public void EnqueueDequeue_PreservesFifoOrder()
    {
        var q = new TaskQueue();
        var order = new List<string>();

        var r1 = q.Enqueue("First", () => { order.Add("First"); return Task.CompletedTask; }, "k1");
        var r2 = q.Enqueue("Second", () => { order.Add("Second"); return Task.CompletedTask; }, "k2");

        Assert.True(r1.Added);
        Assert.Equal(1, r1.Position);
        Assert.True(r2.Added);
        Assert.Equal(2, r2.Position);
        Assert.Equal(2, q.Count);

        Assert.True(q.TryDequeue(out var t1, out _, out var w1, out _));
        Assert.Equal("First", t1);
        w1!().GetAwaiter().GetResult();

        Assert.True(q.TryDequeue(out var t2, out _, out var w2, out _));
        Assert.Equal("Second", t2);
        w2!().GetAwaiter().GetResult();

        Assert.False(q.TryDequeue(out _, out _, out _, out _));
        Assert.Equal(new[] { "First", "Second" }, order);
    }

    [Fact]
    public void Enqueue_DeduplicatesByKeyCaseInsensitive()
    {
        var q = new TaskQueue();

        var first = q.Enqueue("Очистка", () => Task.CompletedTask, "clean:run");
        var dup = q.Enqueue("Очистка (повтор)", () => Task.CompletedTask, "CLEAN:RUN");

        Assert.True(first.Added);
        Assert.False(first.Duplicate);
        Assert.False(dup.Added);
        Assert.True(dup.Duplicate);
        Assert.Equal(1, dup.Position);
        Assert.Equal(first.Id, dup.Id);
        Assert.Equal(1, q.Count);

        Assert.True(q.TryDequeue(out _, out _, out _, out _));
        var again = q.Enqueue("Очистка", () => Task.CompletedTask, "clean:run");
        Assert.True(again.Added);
        Assert.Equal(1, q.Count);
    }

    [Fact]
    public void Remove_DeletesSpecificEntryAndInvokesOnCancel()
    {
        var q = new TaskQueue();
        bool cancelledA = false;
        bool cancelledB = false;

        var a = q.Enqueue("A", () => Task.CompletedTask, "a", () => cancelledA = true);
        var b = q.Enqueue("B", () => Task.CompletedTask, "b", () => cancelledB = true);

        Assert.True(q.Remove(a.Id, out var removedTitle));
        Assert.Equal("A", removedTitle);
        Assert.True(cancelledA);
        Assert.False(cancelledB);
        Assert.Equal(1, q.Count);

        Assert.False(q.Remove(a.Id, out _));
        Assert.True(q.ContainsKey("b"));
        Assert.Equal(b.Id, q.Snapshot()[0].Id);
    }

    [Fact]
    public void Clear_RemovesAllEntriesAndInvokesCallbacks()
    {
        var q = new TaskQueue();
        int cancels = 0;

        q.Enqueue("One", () => Task.CompletedTask, "1", () => cancels++);
        q.Enqueue("Two", () => Task.CompletedTask, "2", () => cancels++);

        int cleared = q.Clear();
        Assert.Equal(2, cleared);
        Assert.Equal(2, cancels);
        Assert.Equal(0, q.Count);
        Assert.Empty(q.Snapshot());
    }

    [Fact]
    public void SnapshotSignature_ChangesOnlyWhenQueueMembershipChanges()
    {
        var q = new TaskQueue();
        Assert.Equal("", q.SnapshotSignature());

        var r1 = q.Enqueue("Clean temp", () => Task.CompletedTask, "clean");
        string sig1 = q.SnapshotSignature();
        Assert.NotEmpty(sig1);
        Assert.Equal(sig1, q.SnapshotSignature());

        // Duplicate enqueue does not alter signature
        q.Enqueue("Clean temp dup", () => Task.CompletedTask, "CLEAN");
        Assert.Equal(sig1, q.SnapshotSignature());

        var r2 = q.Enqueue("Apply tweaks", () => Task.CompletedTask, "tweaks");
        string sig2 = q.SnapshotSignature();
        Assert.NotEqual(sig1, sig2);
        Assert.Contains($"{r1.Id}\tClean temp", sig2);
        Assert.Contains($"{r2.Id}\tApply tweaks", sig2);

        Assert.True(q.Remove(r1.Id, out _));
        string sig3 = q.SnapshotSignature();
        Assert.NotEqual(sig2, sig3);
        Assert.DoesNotContain("Clean temp", sig3);
        Assert.Contains($"{r2.Id}\tApply tweaks", sig3);

        q.Clear();
        Assert.Equal("", q.SnapshotSignature());
    }
}
