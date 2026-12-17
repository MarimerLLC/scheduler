using Scheduler.Core.Model;
using Scheduler.Core.Services;

namespace Scheduler.Data.Tests;

/// <summary>
/// The profile time zone in what people see: the display zone of an event view, and the zone emails are
/// composed in. A caller's saved zone is the default viewer zone; an address with no account stays in the
/// organizer's zone.
/// </summary>
[TestClass]
public sealed class ProfileTimeZoneTests
{
    private Harness _h = null!;
    private static readonly CancellationToken None = CancellationToken.None;

    [TestInitialize]
    public async Task InitializeAsync() => _h = await Harness.CreateAsync();

    /// <summary>Gives an address an account with a saved time zone, as if the person had set one.</summary>
    private async Task GiveZoneAsync(string email, string zone)
    {
        await _h.WithDbAsync(db =>
        {
            var now = _h.Clock.GetCurrentInstant();
            var account = new UserAccount { CreatedAt = now, TimeZone = zone };
            account.Emails.Add(new UserEmail { Email = email, UserId = account.Id, VerifiedAt = now });
            db.Users.Add(account);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task AProfileZoneIsTheDefaultViewerZoneAndAnExplicitZoneWins()
    {
        var ev = await _h.CreateAsync();
        await GiveZoneAsync("bob@example.com", "Europe/London");

        var view = await _h.Service.GetEventAsync(Harness.Bob, ev.ShortCode, viewerTimeZone: null, None);
        Assert.AreEqual("Europe/London", view.ViewerTimeZone);
        Assert.AreEqual("Tue Nov 3, 4:00 PM GMT (UTC+00:00)", view.Slots[0].ViewerLocal);
        Assert.AreEqual("Tue Nov 3, 10:00 AM CST (UTC-06:00)", view.Slots[0].OrganizerLocal);

        var explicitZone = await _h.Service.GetEventAsync(Harness.Bob, ev.ShortCode, "America/New_York", None);
        Assert.AreEqual("America/New_York", explicitZone.ViewerTimeZone);
        Assert.AreEqual("Tue Nov 3, 11:00 AM EST (UTC-05:00)", explicitZone.Slots[0].ViewerLocal);
    }

    [TestMethod]
    public async Task WithoutAProfileZoneThereAreNoViewerLocalTimes()
    {
        var ev = await _h.CreateAsync();

        var view = await _h.GetAsync(Harness.Carol, ev);

        Assert.IsNull(view.ViewerTimeZone);
        Assert.IsNull(view.Slots[0].ViewerLocal);
        Assert.AreEqual("Tue Nov 3, 10:00 AM CST (UTC-06:00)", view.Slots[0].OrganizerLocal);
    }

    [TestMethod]
    public async Task TheDeadlineIsShownInTheProfilesZone()
    {
        var ev = await _h.CreateAsync();
        await GiveZoneAsync("bob@example.com", "Europe/London");

        var view = await _h.Service.GetEventAsync(Harness.Bob, ev.ShortCode, viewerTimeZone: null, None);

        Assert.AreEqual("Fri Oct 30, 10:00 PM GMT (UTC+00:00)", view.RespondBy);
    }

    [TestMethod]
    public async Task AnInvitationIsComposedInTheRecipientsZoneWithTheOrganizersTimeAlongside()
    {
        await GiveZoneAsync("bob@example.com", "Europe/London");
        var ev = await _h.CreateAsync();
        var outbox = await _h.OutboxAsync();

        var bobs = outbox.Single(o => o.To == "bob@example.com");
        StringAssert.Contains(bobs.TextBody, "Times are shown in Europe/London.");
        StringAssert.Contains(bobs.TextBody, "Tue Nov 3, 4:00 PM GMT (UTC+00:00)");
        StringAssert.Contains(bobs.TextBody, "organizer: Tue Nov 3, 10:00 AM CST (UTC-06:00)");

        // An address with no account stays in the organizer's zone, with no organizer line.
        var carol = outbox.Single(o => o.To == "carol@example.com");
        StringAssert.Contains(carol.TextBody, "Times are shown in America/Chicago.");
        Assert.DoesNotContain("    organizer:", carol.TextBody, "no organizer line beside the times in the organizer's own zone");
    }

    [TestMethod]
    public async Task NewTimesAndFinalizedEmailsFollowTheRecipientsZone()
    {
        await GiveZoneAsync("carol@example.com", "Europe/London");
        var ev = await _h.CreateAsync();

        var more = await _h.Service.ProposeMoreSlotsAsync(
            Harness.Rocky, ev.ShortCode,
            [new SlotInput("2026-11-06T15:00", "America/Chicago")],
            suggestionIds: null, respondBy: null, ev.Version, None);
        var newTimes = (await _h.OutboxAsync()).Single(o => o.To == "carol@example.com" && o.Subject.Contains("New times", StringComparison.Ordinal));
        StringAssert.Contains(newTimes.TextBody, "Times are shown in Europe/London.");
        StringAssert.Contains(newTimes.TextBody, "Fri Nov 6, 9:00 PM GMT (UTC+00:00)");
        StringAssert.Contains(newTimes.TextBody, "organizer: Fri Nov 6, 3:00 PM CST (UTC-06:00)");

        await _h.Service.FinalizeAsync(Harness.Rocky, ev.ShortCode, ev.Slots[1].SlotId, more.Version, None);
        var itIsSet = (await _h.OutboxAsync()).Single(o => o.To == "carol@example.com" && o.Subject.Contains("Set:", StringComparison.Ordinal));
        StringAssert.Contains(itIsSet.TextBody, "Times are shown in Europe/London.");
        StringAssert.Contains(itIsSet.TextBody, "organizer: Wed Nov 4, 10:00 AM CST (UTC-06:00)");
    }
}
