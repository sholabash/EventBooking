using EventBooking.Application.Abstractions;
using EventBooking.Domain.Events;
using Microsoft.EntityFrameworkCore;

namespace EventBooking.Infrastructure.Persistence.Repositories;

internal sealed class ScannerLinkRepository(AppDbContext db) : IScannerLinkRepository
{
    public void Add(ScannerLink link) => db.ScannerLinks.Add(link);

    public Task<ScannerLink?> GetAsync(Guid eventId, Guid linkId, CancellationToken ct) =>
        db.ScannerLinks.SingleOrDefaultAsync(l => l.Id == linkId && l.EventId == eventId, ct);

    public Task<ScannerLink?> GetByTokenHashAsync(string tokenHash, CancellationToken ct) =>
        db.ScannerLinks.AsNoTracking().SingleOrDefaultAsync(l => l.TokenHash == tokenHash, ct);

    public async Task<IReadOnlyList<ScannerLink>> ListForEventAsync(Guid eventId, CancellationToken ct) =>
        await db.ScannerLinks.AsNoTracking().Where(l => l.EventId == eventId)
            .OrderBy(l => l.RevokedAtUtc != null).ThenByDescending(l => l.CreatedAtUtc).ToListAsync(ct);

    public Task<int> CountActiveAsync(Guid eventId, CancellationToken ct) =>
        db.ScannerLinks.CountAsync(l => l.EventId == eventId && l.RevokedAtUtc == null, ct);

    // UPDATE scanner_links SET "ScanCount" = "ScanCount" + 1, "LastScanAtUtc" = @now WHERE "Id" = @id
    public Task RecordScanAsync(Guid linkId, DateTime nowUtc, CancellationToken ct) =>
        db.ScannerLinks.Where(l => l.Id == linkId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ScanCount, l => l.ScanCount + 1)
                                      .SetProperty(l => l.LastScanAtUtc, nowUtc), ct);
}
