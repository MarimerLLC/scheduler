using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Scheduler.Web.Identity;

namespace Scheduler.Web.Tests;

/// <summary>
/// withdraw_slot through the real app: the original one-slotId call still works, and slotIds withdraws several
/// times in one call.
/// </summary>
[TestClass]
public sealed class McpWithdrawSlotTests
{
    private SchedulerApp _app = null!;

    [TestInitialize]
    public void Start() => _app = new SchedulerApp();

    [TestCleanup]
    public async Task StopAsync() => await _app.DisposeAsync();

    [TestMethod]
    public async Task One_slotId_still_withdraws_one_time()
    {
        await using var client = await ConnectAsync();
        var (shortCode, version, slotIds) = await CreateAsync(client, slots: 3);

        var result = await client.CallToolAsync("withdraw_slot", new Dictionary<string, object?>
        {
            ["eventId"] = shortCode,
            ["slotId"] = slotIds[0],
            ["version"] = version,
        });

        Assert.IsFalse(result.IsError ?? false, Text(result));
        CollectionAssert.AreEqual(slotIds[1..], SlotIds(Text(result)));
    }

    [TestMethod]
    public async Task SlotIds_withdraws_several_times_in_one_call()
    {
        await using var client = await ConnectAsync();
        var (shortCode, version, slotIds) = await CreateAsync(client, slots: 4);

        var result = await client.CallToolAsync("withdraw_slot", new Dictionary<string, object?>
        {
            ["eventId"] = shortCode,
            ["slotIds"] = new[] { slotIds[0], slotIds[2] },
            ["slotId"] = slotIds[3],
            ["version"] = version,
        });

        Assert.IsFalse(result.IsError ?? false, Text(result));
        CollectionAssert.AreEqual(new[] { slotIds[1] }, SlotIds(Text(result)));
    }

    [TestMethod]
    public async Task Propose_more_slots_replaces_times_in_one_call()
    {
        await using var client = await ConnectAsync();
        var (shortCode, version, slotIds) = await CreateAsync(client, slots: 2);
        var emailsBefore = (await _app.OutboxAsync()).Count;

        var result = await client.CallToolAsync("propose_more_slots", new Dictionary<string, object?>
        {
            ["eventId"] = shortCode,
            ["version"] = version,
            ["slots"] = new[] { new { start = Future(20, 10), timeZone = "America/Chicago" } },
            ["withdrawSlotIds"] = slotIds,
        });

        Assert.IsFalse(result.IsError ?? false, Text(result));
        var remaining = SlotIds(Text(result));
        Assert.HasCount(1, remaining);
        Assert.IsFalse(slotIds.Contains(remaining[0]));
        Assert.AreEqual(emailsBefore + 1, (await _app.OutboxAsync()).Count, "one new-times email for the one participant");
    }

    [TestMethod]
    public async Task No_slot_at_all_is_an_error()
    {
        await using var client = await ConnectAsync();
        var (shortCode, version, _) = await CreateAsync(client, slots: 2);

        var result = await client.CallToolAsync("withdraw_slot", new Dictionary<string, object?>
        {
            ["eventId"] = shortCode,
            ["version"] = version,
        });

        Assert.IsTrue(result.IsError ?? false);
        StringAssert.Contains(Text(result), "Pass slotId, or slotIds");
    }

    private async Task<McpClient> ConnectAsync()
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(SchedulerApp.Origin + "/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { [DevEmailHeader.HeaderName] = "rocky@example.com" },
            },
            _app.CreateClient());
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<(string ShortCode, uint Version, string[] SlotIds)> CreateAsync(McpClient client, int slots)
    {
        var result = await client.CallToolAsync("create_event", new Dictionary<string, object?>
        {
            ["title"] = "Quarterly planning with finance",
            ["durationMinutes"] = 30,
            ["organizerTimeZone"] = "America/Chicago",
            ["participants"] = new[] { new { email = "bob@example.com" } },
            ["slots"] = Enumerable.Range(0, slots).Select(i => new { start = Future(7 + i, 10), timeZone = "America/Chicago" }).ToArray(),
        });
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var json = Text(result);
        using var ev = JsonDocument.Parse(json);
        return (ev.RootElement.GetProperty("shortCode").GetString()!, ev.RootElement.GetProperty("version").GetUInt32(), SlotIds(json));
    }

    private static string[] SlotIds(string eventJson)
    {
        using var ev = JsonDocument.Parse(eventJson);
        return ev.RootElement.GetProperty("slots").EnumerateArray()
            .OrderBy(s => s.GetProperty("startUtc").GetString(), StringComparer.Ordinal)
            .Select(s => s.GetProperty("slotId").GetString()!)
            .ToArray();
    }

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    private static string Future(int days, int hour) =>
        DateTime.UtcNow.Date.AddDays(days).AddHours(hour).ToString("yyyy-MM-dd'T'HH:mm");
}
