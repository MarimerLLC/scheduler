using Scheduler.Core.Model;

namespace Scheduler.Core.Services;

/// <summary>
/// Who is calling. Passed explicitly to every service method rather than read from ambient state,
/// because the MCP endpoint (an HTTP request) and Blazor (a long-lived circuit) learn identity differently.
/// </summary>
/// <param name="UserId">The signed-in account, if the identity layer resolved one.</param>
/// <param name="VerifiedEmails">Normalized addresses the caller has proven they own.</param>
/// <param name="Channel">How the request arrived.</param>
/// <param name="MagicLinkEventId">
/// Set when the caller arrived by a voting link instead of signing in. Such a caller is a participant of
/// that one event and nothing else: never an organizer, never resolved to an account.
/// </param>
public sealed record CallerIdentity(
    Guid? UserId,
    IReadOnlyList<string> VerifiedEmails,
    Channel Channel,
    Guid? MagicLinkEventId = null);

/// <summary>A candidate start: local wall time (e.g. <c>2026-11-03T10:00</c>) plus an IANA zone.</summary>
public sealed record SlotInput(string Start, string TimeZone);

public sealed record ParticipantInput(string Email, string? DisplayName = null, AttendeeRole Role = AttendeeRole.Required);

public sealed record CreateEventRequest(
    string Title,
    string? Description,
    int DurationMinutes,
    string OrganizerTimeZone,
    IReadOnlyList<ParticipantInput> Participants,
    IReadOnlyList<SlotInput> Slots,
    string? RespondBy,
    string? OrganizerName = null);

public sealed record VoteInput(Guid SlotId, VoteValue Value);

public enum EventListFilter
{
    /// <summary>Open events where the caller is a participant who hasn't voted on every slot.</summary>
    NeedsMyVote,
    /// <summary>Events the caller organized (past ones only when asked for).</summary>
    Organizing,
    /// <summary>Everything visible to the caller (past events only when asked for).</summary>
    All
}

/// <summary>
/// One event in a list. <see cref="Responded"/>, <see cref="Invited"/> and <see cref="PendingSuggestions"/> are for the
/// organizer only: how many participants have answered every proposed time, out of how many were invited, and how many
/// times participants suggested that are waiting for the organizer to add or dismiss.
/// </summary>
public sealed record EventSummary(
    Guid Id,
    string ShortCode,
    string Title,
    EventState State,
    bool IsOrganizer,
    bool NeedsMyVote,
    /// <summary>The deadline in the viewer's saved time zone when they have one, else the organizer's.</summary>
    string? RespondBy,
    /// <summary>The same deadline in the event's organizer zone; set only when it differs from <see cref="RespondBy"/>.</summary>
    string? RespondByOrganizer = null,
    /// <summary>The event's organizer zone, for labelling the deadline.</summary>
    string OrganizerTimeZone = "",
    int? Responded = null,
    int? Invited = null,
    int? PendingSuggestions = null);

/// <summary>Per-slot totals. Shown to every participant; who voted what is shown only to the organizer.</summary>
public sealed record SlotTally(int Preferred, int Yes, int IfNecessary, int No, int Pending);

public sealed record SlotView(
    Guid SlotId,
    string StartUtc,
    string OrganizerLocal,
    string? ViewerLocal,
    SlotTally Tally,
    VoteValue? MyVote,
    // Organizer only: position in the ranked recommendation (1 = best) and whether no required person said no.
    int? Rank,
    bool? Viable);

/// <summary>
/// A participant as the caller may see them. Participants see each other's names and addresses (as with a
/// normal invite) but not each other's votes, response status or notes; those fields are null for them.
/// </summary>
public sealed record ParticipantView(
    string Email,
    string? DisplayName,
    AttendeeRole Role,
    bool? Responded,
    string? Note,
    IReadOnlyDictionary<Guid, VoteValue>? Votes);

/// <summary>
/// A time a participant suggested adding to the poll. The organizer sees everyone's, with who suggested each; a
/// participant sees only their own. <see cref="SuggestedLocal"/> is the time in the zone it was suggested in.
/// </summary>
public sealed record SuggestionView(
    Guid SuggestionId,
    string StartUtc,
    string OrganizerLocal,
    string SuggestedLocal,
    SuggestionStatus Status,
    string SuggestedBy,
    string? SuggestedByName,
    /// <summary>The time in the viewer's saved time zone, when they have one.</summary>
    string? ViewerLocal = null);

public sealed record EventView(
    Guid Id,
    string ShortCode,
    string Title,
    string? Description,
    int DurationMinutes,
    EventState State,
    string OrganizerEmail,
    string? OrganizerName,
    string OrganizerTimeZone,
    string? RespondBy,
    Guid? FinalizedSlotId,
    uint Version,
    bool IsOrganizer,
    IReadOnlyList<SlotView> Slots,
    IReadOnlyList<ParticipantView> Participants,
    // Things the caller should know about how the request was applied, e.g. a dropped duplicate address.
    IReadOnlyList<string>? Notices = null,
    // Times participants suggested, earliest first: all of them for the organizer, the caller's own for a participant.
    IReadOnlyList<SuggestionView>? Suggestions = null,
    // The zone slot and deadline times are shown in: the caller's saved time zone, or the zone they passed. Null
    // when the caller has neither, so times are in the organizer's zone only.
    string? ViewerTimeZone = null);

/// <summary>
/// An event's milestones: what the organizer emails mark, for agents that watch an event instead of reading
/// every vote. <see cref="Marker"/> changes exactly when one of the other fields does, so comparing it with the
/// last one seen says whether anything happened, also across reconnects.
/// </summary>
/// <param name="EveryoneResponded">
/// Organizer only: every required participant (every participant, if none is required) has answered every
/// current time. Null for participants, who never see others' response status.
/// </param>
/// <param name="RulesOutEveryTime">
/// Organizer only: the required participants whose answers are no on every current time, sorted. Null for
/// participants, who never see others' votes.
/// </param>
/// <param name="Milestones">
/// The milestones reached, by name (<see cref="EventMilestones.Reached"/>): what is true now, derived from the fields
/// above, so it never moves <see cref="Marker"/> on its own.
/// </param>
/// <param name="Marker">A short hash of the other milestone fields.</param>
public sealed record EventStatusView(
    Guid Id,
    string ShortCode,
    EventState State,
    string? RespondBy,
    Guid? FinalizedSlotId,
    bool IsOrganizer,
    bool? EveryoneResponded,
    IReadOnlyList<string>? RulesOutEveryTime,
    IReadOnlyList<EventMilestone> Milestones,
    string Marker);

/// <summary>
/// The result of resending invitations: the event, and the addresses the invitation was queued for. Anyone
/// asked for but skipped (unsubscribed, bounced, or sent it too recently) is explained in the event's notices.
/// </summary>
public sealed record ResendResult(EventView Event, IReadOnlyList<string> Resent);

/// <summary>
/// What the organizer's agent needs to create the real meeting in the organizer's own calendar.
/// Uses local time plus zone, not UTC, so the calendar event stays anchored to the zone.
/// </summary>
public sealed record FinalizeResult(
    EventView Event,
    string LocalStart,
    string TimeZone,
    int DurationMinutes,
    IReadOnlyList<string> AttendeeEmails);
