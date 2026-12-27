using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scheduler.Core.Model;
using Scheduler.Core.Services;
using Scheduler.Data;

namespace Scheduler.Web.Tests;

/// <summary>
/// The profile time-zone POST app.js makes: signed in with the page's antiforgery token, never by a
/// stranger. The first-sign-in default (mode=default) saves the browser zone only when nothing is saved.
/// </summary>
[TestClass]
public sealed partial class TimeZoneEndpointTests
{
    private SchedulerApp _app = null!;

    [TestInitialize]
    public void Start() => _app = new SchedulerApp();

    [TestCleanup]
    public async Task StopAsync() => await _app.DisposeAsync();

    [TestMethod]
    public async Task TheTimeZonePostRequiresSignIn()
    {
        // An antiforgery token and cookie from nobody signed in, as a stranger's page would carry them: the
        // token is well-formed, but there is no sign-in cookie behind it.
        var stranger = new DefaultHttpContext();
        stranger.Response.Body = new MemoryStream();
        var tokens = _app.Services.GetRequiredService<IAntiforgery>().GetAndStoreTokens(stranger);
        var cookie = stranger.Response.Headers["Set-Cookie"].ToString().Split(';')[0];
        StringAssert.StartsWith(cookie, ".AspNetCore.Antiforgery", "the token arrives with its cookie");

        var anonymous = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var request = new HttpRequestMessage(HttpMethod.Post, TimeZoneEndpoints.Path)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["zone"] = "America/Chicago",
                ["mode"] = "set",
                [tokens.FormFieldName] = tokens.RequestToken!,
            }),
        };
        request.Headers.Add("Cookie", cookie);

        var response = await anonymous.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, "a stranger is sent to sign in, not served the change");
        StringAssert.StartsWith(SchedulerApp.Browser.RedirectOf(response).PathAndQuery, "/signin");
    }

    [TestMethod]
    public async Task TheDefaultModeSavesTheBrowserZoneOnTheFirstSignIn()
    {
        // A first sign-in: no account row yet, which the default creates.
        var browser = _app.CreateBrowser();
        await browser.Http.PostAsync("/dev/signin", new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = "carol@example.com" }));
        Assert.IsFalse(await HasAccountAsync("carol@example.com"), "signing in alone creates no account");

        var response = await PostZoneAsync(browser, "Europe/London", "default");

        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "\"changed\":true");
        Assert.AreEqual("Europe/London", await ZoneOfAsync("carol@example.com"));
    }

    [TestMethod]
    public async Task TheTimeZonePostNeedsTheAntiforgeryToken()
    {
        var browser = _app.CreateBrowser();
        await browser.Http.PostAsync("/dev/signin", new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = "carol@example.com" }));

        // Signed in, but posted from somewhere that never had the page's token (a cross-site form).
        var response = await browser.Http.PostAsync(TimeZoneEndpoints.Path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["zone"] = "Europe/London",
            ["mode"] = "set",
        }));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsNull(await ZoneOfAsync("carol@example.com"));
    }

    [TestMethod]
    public async Task TheDefaultModeNeverOverwritesASavedZone()
    {
        var browser = _app.CreateBrowser();
        await browser.Http.PostAsync("/dev/signin", new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = "carol@example.com" }));

        // Saving a zone explicitly (which also creates the account) sticks; the page's marker then shows it.
        var response = await PostZoneAsync(browser, "Europe/London", "set");
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "\"changed\":true");
        Assert.AreEqual("Europe/London", await ZoneOfAsync("carol@example.com"));
        StringAssert.Contains(await browser.Http.GetStringAsync("/account"), "data-saved-zone=\"Europe/London\"");

        // The first-sign-in default refuses to overwrite it.
        response = await PostZoneAsync(browser, "America/New_York", "default");
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "\"changed\":false");
        Assert.AreEqual("Europe/London", await ZoneOfAsync("carol@example.com"));
    }

    /// <summary>Posts the zone as app.js does, with the antiforgery token the signed-in page carries.</summary>
    private async Task<HttpResponseMessage> PostZoneAsync(SchedulerApp.Browser browser, string zone, string mode)
    {
        var page = await browser.Http.GetAsync("/account");
        var (_, tokenField, tokenValue) = TzState(await page.Content.ReadAsStringAsync());
        return await browser.Http.PostAsync(TimeZoneEndpoints.Path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["zone"] = zone,
            ["mode"] = mode,
            [tokenField] = tokenValue,
        }));
    }

    private async Task<string?> ZoneOfAsync(string email)
    {
        using var scope = _app.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAccountService>();
        return await accounts.GetTimeZoneAsync(new CallerIdentity(null, [email], Channel.Web), CancellationToken.None);
    }

    private async Task<bool> HasAccountAsync(string email)
    {
        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<SchedulerDbContext>>().CreateDbContextAsync();
        return await db.UserEmails.AnyAsync(e => e.Email == email);
    }

    /// <summary>The layout's marker: the saved zone (or none) and the antiforgery token the POST needs.</summary>
    private static (string SavedZone, string TokenField, string TokenValue) TzState(string html)
    {
        var match = TzStateMarker().Match(html);
        Assert.IsTrue(match.Success, $"expected the time-zone marker on the page: {html}");
        return (match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
    }

    [GeneratedRegex("<div id=\"tz-state\"[^>]*data-saved-zone=\"([^\"]*)\"[^>]*data-antiforgery-field=\"([^\"]*)\"[^>]*data-antiforgery=\"([^\"]*)\"")]
    private static partial Regex TzStateMarker();
}
