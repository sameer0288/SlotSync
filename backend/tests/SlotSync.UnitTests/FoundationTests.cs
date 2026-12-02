using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Rules;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.UnitTests;

public enum DemoStatus { Draft, Submitted, Approved, Cancelled }

public class StateMachineTests
{
    private static readonly StateMachine<DemoStatus> Machine = new(new()
    {
        [DemoStatus.Draft] = [DemoStatus.Submitted, DemoStatus.Cancelled],
        [DemoStatus.Submitted] = [DemoStatus.Approved, DemoStatus.Cancelled],
    });

    [Fact]
    public void Allowed_transition_passes() => Machine.EnsureCanTransition(DemoStatus.Draft, DemoStatus.Submitted);

    [Fact] // Skipping approval, or reopening a terminal state, must be rejected.
    public void Disallowed_transitions_throw()
    {
        Assert.Throws<DomainException>(() => Machine.EnsureCanTransition(DemoStatus.Draft, DemoStatus.Approved));
        Assert.Throws<DomainException>(() => Machine.EnsureCanTransition(DemoStatus.Cancelled, DemoStatus.Draft));
    }

    [Fact]
    public void Terminal_state_has_no_next_states() => Assert.Empty(Machine.NextStates(DemoStatus.Approved));
}

public sealed class TransactionAndNumberingTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;

    public TransactionAndNumberingTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    [Fact]
    public async Task Numbers_are_sequential_per_prefix_and_year()
    {
        Assert.Equal("PO-2026-000001", await DocumentNumbers.NextAsync(_db, "PO", 2026, default));
        Assert.Equal("PO-2026-000002", await DocumentNumbers.NextAsync(_db, "PO", 2026, default));
        Assert.Equal("SO-2026-000001", await DocumentNumbers.NextAsync(_db, "SO", 2026, default));
        Assert.Equal("PO-2027-000001", await DocumentNumbers.NextAsync(_db, "PO", 2027, default));
    }

    [Fact] // A failure anywhere in the unit rolls back everything, including the consumed document number.
    public async Task Failed_transaction_rolls_back_all_writes()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.ExecuteInTransactionAsync<int>(async ct =>
        {
            await DocumentNumbers.NextAsync(_db, "PO", 2026, ct);
            _db.ResourceCategories.Add(new ResourceCategory { Name = "Should vanish" });
            await _db.SaveChangesAsync(ct);
            throw new InvalidOperationException("boom");
        }, default));

        _db.ChangeTracker.Clear();
        Assert.False(await _db.ResourceCategories.AnyAsync(c => c.Name == "Should vanish"));
        Assert.Equal("PO-2026-000001", await DocumentNumbers.NextAsync(_db, "PO", 2026, default));
    }

    [Fact]
    public async Task Successful_transaction_commits()
    {
        var number = await _db.ExecuteInTransactionAsync(async ct =>
        {
            _db.ResourceCategories.Add(new ResourceCategory { Name = "Kept" });
            return await DocumentNumbers.NextAsync(_db, "GRN", 2026, ct);
        }, default);

        Assert.Equal("GRN-2026-000001", number);
        Assert.True(await _db.ResourceCategories.AnyAsync(c => c.Name == "Kept"));
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }
}
