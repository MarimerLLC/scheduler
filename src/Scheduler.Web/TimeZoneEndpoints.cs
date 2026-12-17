using Microsoft.AspNetCore.Antiforgery;
using Scheduler.Core;
using Scheduler.Core.Model;
using Scheduler.Core.Services;
using Scheduler.Web.Identity;

namespace Scheduler.Web;

/// <summary>
/// Saves the signed-in person's profile time zone from the browser. app.js posts it with the browser's zone:
/// <c>mode=default</c> on the first sign-in (saved only when nothing is saved yet), and <c>mode=set</c> from
/// the travel notice's Switch button. Cookie sign-in and the antiforgery token are required, like the app's
/// other form posts; every rule is in <see cref="IAccountService"/>, so this stays a thin wrapper.
/// </summary>
internal static class TimeZoneEndpoints
{
    public const string Path = "/account/time-zone";

    public static void MapTimeZoneEndpoints(this WebApplication app)
    {
        // Antiforgery is checked by hand: the antiforgery middleware only validates endpoints that bind form
        // parameters, and this one reads the form itself.
        app.MapPost(Path, async (HttpContext http, IAccountService accounts, IAntiforgery antiforgery, CancellationToken cancellationToken) =>
        {
            var caller = CallerResolver.FromHttpContext(http, Channel.Web);
            if (caller is null)
                return Results.Unauthorized();
            if (!await antiforgery.IsRequestValidAsync(http))
                return Results.BadRequest("The page expired. Reload it and try again.");

            var form = await http.Request.ReadFormAsync(cancellationToken);
            var zone = form["zone"].ToString();
            try
            {
                return form["mode"].ToString() switch
                {
                    "default" => Results.Json(new { changed = await accounts.SetDefaultTimeZoneAsync(caller, zone, cancellationToken) }),
                    "set" => await SetAsync(accounts, caller, zone, cancellationToken),
                    _ => Results.BadRequest("Unknown mode; use default or set."),
                };
            }
            catch (SchedulingException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        }).RequireAuthorization(IdentitySetup.WebPolicy);
    }

    private static async Task<IResult> SetAsync(IAccountService accounts, CallerIdentity caller, string zone, CancellationToken cancellationToken)
    {
        await accounts.SetTimeZoneAsync(caller, zone, cancellationToken);
        return Results.Json(new { changed = true });
    }
}
