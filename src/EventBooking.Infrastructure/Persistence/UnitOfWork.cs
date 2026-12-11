using EventBooking.Application.Abstractions;
using EventBooking.Application.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EventBooking.Infrastructure.Persistence;

/// <summary>Saves changes and translates database errors into Application exceptions.</summary>
internal sealed class UnitOfWork(AppDbContext db) : IUnitOfWork
{
    public async Task CommitAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DuplicateKeyException(ex);
        }
    }

    public async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        // Already inside a transaction (a service calling another)? Just join it.
        if (db.Database.CurrentTransaction is not null)
        {
            var inner = await work();
            await CommitAsync(ct);
            return inner;
        }

        // "await using": if anything below throws, disposing the transaction ROLLS IT BACK,
        // undoing the atomic inventory statements that already ran.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var result = await work();
            await CommitAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DuplicateKeyException(ex); // from a raw statement rather than SaveChanges
        }
    }

    public void Clear() => db.ChangeTracker.Clear();
}
