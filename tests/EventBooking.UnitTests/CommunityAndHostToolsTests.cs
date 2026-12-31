using EventBooking.Domain.Common;
using EventBooking.Domain.Community;
using EventBooking.Domain.Events;
using EventBooking.Domain.Orders;
using EventBooking.Domain.Partners;

namespace EventBooking.UnitTests;

/// <summary>Communities, photos, next editions, complimentary tickets and Partner API keys.</summary>
public class CommunityAndHostToolsTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Start = Now.AddDays(30);

    private static Event Published(out TicketTier regular, SeatingMode mode = SeatingMode.Tiered)
    {
        var ev = Event.Create(Guid.NewGuid(), "Afrobeats Night", "Live band", "Eko Hotel", "Lagos",
            Start, Start.AddHours(5), mode, Now);
        ev.SetCategory(EventCategory.Music);
        ev.SetWhatToExpect("Live band\nDress code: owambe");
        regular = ev.AddTier("Regular", 15_000m, mode == SeatingMode.Tiered ? 100 : 0);
        if (mode == SeatingMode.Tiered) ev.Publish(Now);
        return ev;
    }

    [Fact]
    public void NewEvent_StartsItsOwnSeries()
    {
        var ev = Published(out _);
        Assert.Equal(ev.Id, ev.SeriesId);
        Assert.Null(ev.PreviousEditionId);
    }

    [Fact]
    public void NextEdition_KeepsTheSeries_AndCopiesDetailsAndTiers()
    {
        var first = Published(out _);
        var next = Event.NextEditionOf(first, Start.AddDays(365), Start.AddDays(365).AddHours(5), Now);

        Assert.NotEqual(first.Id, next.Id);
        Assert.Equal(first.SeriesId, next.SeriesId);   // community carries over
        Assert.Equal(first.Id, next.PreviousEditionId);
        Assert.Equal(EventStatus.Draft, next.Status);
        Assert.Equal(EventCategory.Music, next.Category);
        Assert.Equal(first.WhatToExpect, next.WhatToExpect);
        Assert.Equal(15_000m, Assert.Single(next.Tiers).Price);
        Assert.Equal(100, next.Tiers[0].Capacity);
    }

    [Fact]
    public void WhatToExpect_HasALengthLimit()
    {
        var ev = Published(out _);
        Assert.Throws<DomainException>(() => ev.SetWhatToExpect(new string('x', Event.MaxWhatToExpectLength + 1)));
    }

    [Fact]
    public void ChatMessage_MustHaveText_AndALimit()
    {
        Assert.Throws<DomainException>(() => ChatMessage.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "   ", Now));
        Assert.Throws<DomainException>(() => ChatMessage.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('a', 1001), Now));

        var m = ChatMessage.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "  See you there!  ", Now);
        Assert.Equal("See you there!", m.Body);
        m.Delete(Now);
        Assert.NotNull(m.DeletedAtUtc);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 }, "image/png")]
    [InlineData(new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P' }, "image/webp")]
    public void Photo_TypeComesFromTheFileItself(byte[] data, string expected) =>
        Assert.Equal(expected, EventPhoto.Create(Guid.NewGuid(), data, 0, Now).ContentType);

    [Fact]
    public void Photo_RejectsNonImages_AndHugeFiles()
    {
        Assert.Throws<DomainException>(() => EventPhoto.Create(Guid.NewGuid(), "<script>alert(1)</script>"u8.ToArray(), 0, Now));
        var huge = new byte[EventPhoto.MaxBytes + 1];
        huge[0] = 0xFF; huge[1] = 0xD8; huge[2] = 0xFF;
        Assert.Throws<DomainException>(() => EventPhoto.Create(Guid.NewGuid(), huge, 0, Now));
    }

    [Fact]
    public void ApiKey_StoresOnlyAHash_AndCanBeRevoked()
    {
        var (key, secret) = ApiKey.Create(Guid.NewGuid(), "lagosnightlife.ng", Now);

        Assert.StartsWith(ApiKey.KeyStart, secret);
        Assert.Equal(ApiKey.KeyStart.Length + ApiKey.SecretLength, secret.Length);
        Assert.Equal(secret[..ApiKey.PrefixLength], key.Prefix);
        Assert.Equal(ApiKey.Hash(secret), key.KeyHash);
        Assert.DoesNotContain(secret, key.KeyHash);
        Assert.True(key.IsActive);

        key.Revoke(Now);
        Assert.False(key.IsActive);
    }

    [Fact]
    public void ApiKeys_AreUnique()
    {
        var secrets = Enumerable.Range(0, 100).Select(_ => ApiKey.Create(Guid.NewGuid(), "x", Now).Secret).ToList();
        Assert.Equal(secrets.Count, secrets.Distinct().Count());
    }

    [Fact]
    public void Complimentary_IsFree_AndTieredOnly()
    {
        var ev = Published(out var regular);
        var comp = Order.Complimentary(ev, Guid.NewGuid(), regular, 2, "comp-1", Now);

        Assert.True(comp.IsComplimentary);
        Assert.Equal(0m, comp.Total);
        Assert.Equal(2, comp.TicketCount);
        Assert.Throws<DomainException>(() => Order.Complimentary(ev, Guid.NewGuid(), regular, 11, "comp-2", Now));
    }

    [Fact]
    public void Referral_CantReferYourself_AndIsSetOnce()
    {
        var user = Domain.Users.User.Register("host@example.com", "Ada Host", "hash", Domain.Users.UserRole.Organizer, Now);
        user.SetReferredBy(user.Id);
        Assert.Null(user.ReferredByUserId);

        var first = Guid.NewGuid();
        user.SetReferredBy(first);
        user.SetReferredBy(Guid.NewGuid());
        Assert.Equal(first, user.ReferredByUserId);
    }
}
