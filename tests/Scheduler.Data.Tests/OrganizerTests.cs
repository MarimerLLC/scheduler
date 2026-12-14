using Microsoft.EntityFrameworkCore;
using NodaTime;
using Scheduler.Core;
using Scheduler.Core.Model;
using Scheduler.Core.Services;

namespace Scheduler.Data.Tests;

[TestClass]
public sealed class OrganizerTests
{
    private Harness _h = null!;

    [TestInitialize]
    public async Task InitializeAsync() => _h = await Harness.CreateAsync();

    private static readonly SlotInput[] Friday = [new("2026-11-06T14:00", "America/Chicago")];

    [TestMethod]
    public async Task ProposingMoreSlotsAddsARoundAndEmailsEveryone()
    {
        var ev = await _h.CreateAsync();
        await _h.VoteAsync(Harness.Bob, ev, (0, VoteValue.Preferred), (1, VoteValue.Preferred), (2, VoteValue.Preferred));
        var before = (await _h.OutboxAsync()).Count;

        var view = await _h.Service.ProposeMoreSlotsAsync(Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, null, ev.Version, CancellationToken.None);

        Assert.HasCount(4, view.Slots);
        Assert.AreNotEqual(ev.Version, view.Version);
        Assert.IsFalse(view.Participants.Single(p => p.Email == "bob@example.com").Responded, "Bob hasn't answered the new slot");

        var newTimes = (await _h.OutboxAsync()).Skip(before).ToList();
        Assert.HasCount(3, newTimes);
        Assert.IsTrue(newTimes.All(o => o.Subject.Contains("New times for: Planning", StringComparison.Ordinal)));
        Assert.IsTrue(newTimes.All(o => o.TextBody.Contains("Fri Nov 6, 2:00 PM CST", StringComparison.Ordinal)));

        await using var db = await _h.Db.CreateDbContextAsync();
        Assert.AreEqual(2, await db.Slots.Where(s => s.EventId == ev.Id).MaxAsync(s => s.Round));
    }

    [TestMethod]
    public async Task AStaleVersionIsRejected()
    {
        var ev = await _h.CreateAsync();
        await _h.Service.ProposeMoreSlotsAsync(Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, null, ev.Version, CancellationToken.None);

        var ex = await Assert.ThrowsExactlyAsync<SchedulingConflictException>(
            () => _h.Service.WithdrawSlotsAsync(Harness.Rocky, ev.ShortCode, [ev.Slots[0].SlotId], ev.Version, CancellationToken.None));

        StringAssert.Contains(ex.Message, "changed since you last read it");
    }

    [TestMethod]
    public async Task ParticipantsCantDoOrganizerThings()
    {
        var ev = await _h.CreateAsync();

        await Assert.ThrowsExactlyAsync<SchedulingForbiddenException>(
            () => _h.Service.FinalizeAsync(Harness.Bob, ev.ShortCode, ev.Slots[0].SlotId, ev.Version, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<SchedulingForbiddenException>(
            () => _h.Service.CancelAsync(Harness.Bob, ev.ShortCode, null, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<SchedulingAccessException>(
            () => _h.Service.CancelAsync(Harness.Mallory, ev.ShortCode, null, CancellationToken.None));
    }

    [TestMethod]
    public async Task WithdrawingASlotDeletesItsVotesAndCanCompleteAResponse()
    {
        var ev = await _h.CreateAsync();
        await _h.VoteAsync(Harness.Bob, ev, (0, VoteValue.Preferred), (1, VoteValue.Preferred), (2, VoteValue.No));
        await _h.VoteAsync(Harness.Carol, ev, (1, VoteValue.Preferred), (2, VoteValue.Preferred));

        var view = await _h.Service.WithdrawSlotsAsync(Harness.Rocky, ev.ShortCode, [ev.Slots[0].SlotId], ev.Version, CancellationToken.None);

        Assert.HasCount(2, view.Slots);
        Assert.IsTrue(view.Participants.Single(p => p.Email == "bob@example.com").Responded);
        Assert.IsTrue(view.Participants.Single(p => p.Email == "carol@example.com").Responded, "Carol had answered every remaining slot");
        await using var db = await _h.Db.CreateDbContextAsync();
        Assert.IsFalse(await db.Votes.AnyAsync(v => v.SlotId == ev.Slots[0].SlotId));
    }

    [TestMethod]
    public async Task TheLastSlotCantBeWithdrawn()
    {
        var ev = await _h.CreateAsync(Harness.Request(slots: [new("2026-11-03T10:00", "America/Chicago")], respondBy: null));

        await Assert.ThrowsExactlyAsync<SchedulingValidationException>(
            () => _h.Service.WithdrawSlotsAsync(Harness.Rocky, ev.ShortCode, [ev.Slots[0].SlotId], ev.Version, CancellationToken.None));
    }

    [TestMethod]
    public async Task SeveralSlotsAreWithdrawnInOneChange()
    {
        var ev = await _h.CreateAsync();
        await _h.VoteAsync(Harness.Bob, ev, (0, VoteValue.Preferred), (1, VoteValue.Yes), (2, VoteValue.No));
        var emailsBefore = (await _h.OutboxAsync()).Count;
        var auditBefore = (await _h.AuditAsync()).Count;

        var view = await _h.Service.WithdrawSlotsAsync(
            Harness.Rocky, ev.ShortCode, [ev.Slots[0].SlotId, ev.Slots[1].SlotId, ev.Slots[0].SlotId], ev.Version, CancellationToken.None);

        Assert.HasCount(1, view.Slots);
        Assert.AreEqual(ev.Slots[2].SlotId, view.Slots[0].SlotId);
        Assert.AreNotEqual(ev.Version, view.Version);
        Assert.HasCount(emailsBefore, await _h.OutboxAsync(), "withdrawing times emails no one");
        var audit = (await _h.AuditAsync()).Skip(auditBefore).ToList();
        Assert.HasCount(1, audit);
        Assert.AreEqual("slot.withdrawn", audit[0].Action);

        await using var db = await _h.Db.CreateDbContextAsync();
        Assert.IsFalse(await db.Votes.AnyAsync(v => v.SlotId == ev.Slots[0].SlotId || v.SlotId == ev.Slots[1].SlotId));
        Assert.IsTrue(await db.Votes.AnyAsync(v => v.SlotId == ev.Slots[2].SlotId));
    }

    [TestMethod]
    public async Task WithdrawingEveryRemainingSlotIsRefusedAndChangesNothing()
    {
        var ev = await _h.CreateAsync();

        var ex = await Assert.ThrowsExactlyAsync<SchedulingValidationException>(
            () => _h.Service.WithdrawSlotsAsync(Harness.Rocky, ev.ShortCode, ev.Slots.Select(s => s.SlotId).ToList(), ev.Version, CancellationToken.None));

        StringAssert.Contains(ex.Message, "same change");
        var view = await _h.Service.GetEventAsync(Harness.Rocky, ev.ShortCode, viewerTimeZone: null, CancellationToken.None);
        Assert.HasCount(3, view.Slots);
        Assert.AreEqual(ev.Version, view.Version);
    }

    [TestMethod]
    public async Task ReplacingTimesIsOneChangeAndOneEmailEach()
    {
        var ev = await _h.CreateAsync();
        await _h.VoteAsync(Harness.Bob, ev, (0, VoteValue.Preferred), (1, VoteValue.Yes), (2, VoteValue.No));
        var emailsBefore = (await _h.OutboxAsync()).Count;
        var auditBefore = (await _h.AuditAsync()).Count;

        // Every current time goes, and one comes back as a new slot: the event is never left empty.
        var view = await _h.Service.ProposeMoreSlotsAsync(
            Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, null, ev.Version, CancellationToken.None,
            withdrawSlotIds: ev.Slots.Select(s => s.SlotId).ToList());

        Assert.HasCount(1, view.Slots);
        Assert.IsFalse(ev.Slots.Any(s => s.SlotId == view.Slots[0].SlotId));
        var emails = (await _h.OutboxAsync()).Skip(emailsBefore).ToList();
        Assert.HasCount(3, emails, "one new-times email per participant, nothing for the withdrawals");
        Assert.IsTrue(emails.All(o => o.Subject.Contains("New times for: Planning", StringComparison.Ordinal)));
        var audit = (await _h.AuditAsync()).Skip(auditBefore).ToList();
        Assert.HasCount(1, audit);
        Assert.AreEqual("slots.proposed", audit[0].Action);

        await using var db = await _h.Db.CreateDbContextAsync();
        var old = ev.Slots.Select(s => s.SlotId).ToList();
        Assert.IsFalse(await db.Votes.AnyAsync(v => old.Contains(v.SlotId)));
    }

    [TestMethod]
    public async Task ReplacingWithAnUnknownSlotChangesNothing()
    {
        var ev = await _h.CreateAsync();
        var emailsBefore = (await _h.OutboxAsync()).Count;

        await Assert.ThrowsExactlyAsync<SchedulingValidationException>(
            () => _h.Service.ProposeMoreSlotsAsync(
                Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, null, ev.Version, CancellationToken.None,
                withdrawSlotIds: [ev.Slots[0].SlotId, Guid.NewGuid()]));

        var view = await _h.Service.GetEventAsync(Harness.Rocky, ev.ShortCode, viewerTimeZone: null, CancellationToken.None);
        Assert.HasCount(3, view.Slots);
        Assert.HasCount(emailsBefore, await _h.OutboxAsync());
    }

    [TestMethod]
    public async Task AnUnknownSlotAmongSeveralWithdrawsNothing()
    {
        var ev = await _h.CreateAsync();

        var ex = await Assert.ThrowsExactlyAsync<SchedulingValidationException>(
            () => _h.Service.WithdrawSlotsAsync(Harness.Rocky, ev.ShortCode, [ev.Slots[0].SlotId, Guid.NewGuid()], ev.Version, CancellationToken.None));

        StringAssert.Contains(ex.Message, "nothing was withdrawn");
        var view = await _h.Service.GetEventAsync(Harness.Rocky, ev.ShortCode, viewerTimeZone: null, CancellationToken.None);
        Assert.HasCount(3, view.Slots);
    }

    [TestMethod]
    public async Task WithdrawingNoSlotsIsRefused()
    {
        var ev = await _h.CreateAsync();

        await Assert.ThrowsExactlyAsync<SchedulingValidationException>(
            () => _h.Service.WithdrawSlotsAsync(Harness.Rocky, ev.ShortCode, [], ev.Version, CancellationToken.None));
    }

    [TestMethod]
    public async Task FinalizingReturnsWhatTheCalendarNeedsAndEmailsEveryone()
    {
        var ev = await _h.CreateAsync();
        var before = (await _h.OutboxAsync()).Count;

        var result = await _h.Service.FinalizeAsync(Harness.Rocky, ev.ShortCode, ev.Slots[1].SlotId, ev.Version, CancellationToken.None);

        Assert.AreEqual("2026-11-04T10:00", result.LocalStart);
        Assert.AreEqual("America/Chicago", result.TimeZone);
        Assert.AreEqual(30, result.DurationMinutes);
        CollectionAssert.AreEqual(new[] { "bob@example.com", "carol@example.com", "dave@example.com" }, result.AttendeeEmails.ToArray());
        Assert.AreEqual(ev.Slots[1].SlotId, result.Event.FinalizedSlotId);

        var set = (await _h.OutboxAsync()).Skip(before).ToList();
        Assert.HasCount(3, set);
        Assert.IsTrue(set.All(o => o.Subject.EndsWith("Set: Planning", StringComparison.Ordinal)));
        Assert.IsTrue(set.All(o => o.TextBody.Contains("Wed Nov 4, 10:00 AM CST (UTC-06:00), 30 minutes", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AFinalizedEventTakesNoVotesButRecordsTheCalendarEvent()
    {
        var ev = await _h.CreateAsync();
        await Assert.ThrowsExactlyAsync<SchedulingConflictException>(
            () => _h.Service.RecordCalendarEventAsync(Harness.Rocky, ev.ShortCode, "uid-1", CancellationToken.None));

        await _h.Service.FinalizeAsync(Harness.Rocky, ev.ShortCode, ev.Slots[0].SlotId, ev.Version, CancellationToken.None);

        await Assert.ThrowsExactlyAsync<SchedulingConflictException>(() => _h.VoteAsync(Harness.Bob, ev, (0, VoteValue.Preferred)));
        await _h.Service.RecordCalendarEventAsync(Harness.Rocky, ev.ShortCode, "uid-1@calendar.example", CancellationToken.None);

        await using var db = await _h.Db.CreateDbContextAsync();
        Assert.AreEqual("uid-1@calendar.example", (await db.Events.SingleAsync()).CalendarEventUid);
    }

    [TestMethod]
    public async Task ProposingMoreSlotsAfterFinalizingReschedules()
    {
        var ev = await _h.CreateAsync();
        var finalized = await _h.Service.FinalizeAsync(Harness.Rocky, ev.ShortCode, ev.Slots[0].SlotId, ev.Version, CancellationToken.None);

        var view = await _h.Service.ProposeMoreSlotsAsync(Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, null, finalized.Event.Version, CancellationToken.None);

        Assert.AreEqual(EventState.Open, view.State);
        Assert.IsNull(view.FinalizedSlotId);
        var last = (await _h.OutboxAsync()).Last();
        StringAssert.Contains(last.TextBody, "needs to reschedule");
        Assert.AreEqual("event.rescheduling", (await _h.AuditAsync()).Last().Action);
    }

    [TestMethod]
    public async Task ReopeningAnExpiredEventClearsAPassedDeadline()
    {
        var ev = await _h.CreateAsync();
        _h.Clock.AdvanceDays(15); // past the Oct 30 deadline: now Oct 31
        await _h.WithDbAsync(async db =>
        {
            var stored = await db.Events.SingleAsync();
            stored.Expire(_h.Clock.GetCurrentInstant());
        });
        var expired = await _h.GetAsync(Harness.Rocky, ev);

        var view = await _h.Service.ProposeMoreSlotsAsync(Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, null, expired.Version, CancellationToken.None);

        Assert.AreEqual(EventState.Open, view.State);
        Assert.IsNull(view.RespondBy);
        StringAssert.Contains(view.Notices!.Single(), "deadline had passed");
    }

    [TestMethod]
    public async Task ANewDeadlineCanBeSetWhenProposingMore()
    {
        var ev = await _h.CreateAsync();

        var view = await _h.Service.ProposeMoreSlotsAsync(Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, "2026-11-02T12:00", ev.Version, CancellationToken.None);

        Assert.AreEqual("Mon Nov 2, 12:00 PM CST (UTC-06:00)", view.RespondBy);
    }

    [TestMethod]
    public async Task CancellingEmailsEveryoneWithTheReasonAndIsFinal()
    {
        var ev = await _h.CreateAsync();
        var before = (await _h.OutboxAsync()).Count;

        var view = await _h.Service.CancelAsync(Harness.Rocky, ev.ShortCode, "Project shelved", CancellationToken.None);

        Assert.AreEqual(EventState.Cancelled, view.State);
        var cancelled = (await _h.OutboxAsync()).Skip(before).ToList();
        Assert.HasCount(3, cancelled);
        CollectionAssert.AreEquivalent(new[] { "bob@example.com", "carol@example.com", "dave@example.com" }, cancelled.Select(o => o.To).ToArray());
        Assert.IsTrue(cancelled.All(o => o.TextBody.Contains("\"Project shelved\"", StringComparison.Ordinal)));
        Assert.IsTrue(cancelled.All(o => o.Subject.EndsWith("Invitation withdrawn: Planning", StringComparison.Ordinal)));
        Assert.IsTrue(cancelled.All(o => o.ReplyTo == "rocky@example.com"));

        await Assert.ThrowsExactlyAsync<SchedulingConflictException>(
            () => _h.Service.FinalizeAsync(Harness.Rocky, ev.ShortCode, ev.Slots[0].SlotId, view.Version, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<SchedulingConflictException>(
            () => _h.Service.ProposeMoreSlotsAsync(Harness.Rocky, ev.ShortCode, Friday, suggestionIds: null, null, view.Version, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<SchedulingConflictException>(
            () => _h.Service.CancelAsync(Harness.Rocky, ev.ShortCode, "Again", CancellationToken.None));
    }

    [TestMethod]
    public async Task CancellingNeedsAReason()
    {
        var ev = await _h.CreateAsync();
        var before = (await _h.OutboxAsync()).Count;

        foreach (var reason in new[] { null, "", "   " })
        {
            var ex = await Assert.ThrowsExactlyAsync<SchedulingValidationException>(
                () => _h.Service.CancelAsync(Harness.Rocky, ev.ShortCode, reason, CancellationToken.None));
            StringAssert.Contains(ex.Message, "reason is required");
        }

        Assert.AreEqual(EventState.Open, (await _h.GetAsync(Harness.Rocky, ev)).State);
        Assert.HasCount(before, await _h.OutboxAsync());
    }

    [TestMethod]
    public async Task CancellingASetMeetingSaysItIsCancelled()
    {
        var ev = await _h.CreateAsync();
        await _h.Service.FinalizeAsync(Harness.Rocky, ev.ShortCode, ev.Slots[0].SlotId, ev.Version, CancellationToken.None);
        var before = (await _h.OutboxAsync()).Count;

        await _h.Service.CancelAsync(Harness.Rocky, ev.ShortCode, "Budget cut", CancellationToken.None);

        var cancelled = (await _h.OutboxAsync()).Skip(before).ToList();
        Assert.HasCount(3, cancelled);
        Assert.IsTrue(cancelled.All(o => o.Subject.EndsWith("Cancelled: Planning", StringComparison.Ordinal)));
        Assert.IsTrue(cancelled.All(o => o.TextBody.Contains("\"Budget cut\"", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TheAuditLogTellsTheStory()
    {
        var ev = await _h.CreateAsync();
        await _h.VoteAsync(Harness.Bob, ev, (0, VoteValue.Preferred));
        var withdrawn = await _h.Service.WithdrawSlotsAsync(Harness.Rocky, ev.ShortCode, [ev.Slots[2].SlotId], ev.Version, CancellationToken.None);
        await _h.Service.FinalizeAsync(Harness.Rocky, ev.ShortCode, ev.Slots[0].SlotId, withdrawn.Version, CancellationToken.None);

        CollectionAssert.AreEqual(
            new[] { "event.created", "vote.cast", "slot.withdrawn", "event.finalized" },
            (await _h.AuditAsync()).Select(a => a.Action).ToArray());
    }

    [TestMethod]
    public async Task SlotTimesRoundTripThroughTheDatabase()
    {
        var ev = await _h.CreateAsync();

        await using var db = await _h.Db.CreateDbContextAsync();
        var slot = await db.Slots.OrderBy(s => s.Start).FirstAsync(s => s.EventId == ev.Id);
        var stored = await db.Events.SingleAsync();

        Assert.AreEqual(new LocalDateTime(2026, 11, 3, 10, 0), slot.LocalStart);
        Assert.AreEqual("America/Chicago", slot.TimeZoneId);
        Assert.AreEqual(Instant.FromUtc(2026, 11, 3, 16, 0), slot.Start);
        Assert.AreEqual(Duration.FromMinutes(30), stored.Duration);
    }
}
