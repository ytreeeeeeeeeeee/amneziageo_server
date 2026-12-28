using System.Text.Json;
using AmneziaGeo.Server.Awg.Client;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

internal static class InboundAccessData
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static InboundAccessPolicy? Read(string? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            var policy = JsonSerializer.Deserialize<InboundAccessPolicy>(value, Json);
            return policy is not null && InboundAccessPolicy.Check(policy, inherited: true) is null
                ? policy : new InboundAccessPolicy();
        }
        catch (JsonException)
        {
            return new InboundAccessPolicy();
        }
    }

    public static string? Write(InboundAccessPolicy? policy) =>
        policy is null ? null : JsonSerializer.Serialize(policy, Json);

    public static async Task<bool> KnownAsync(AppDbContext db, InboundAccessPolicy? policy, CancellationToken ct) =>
        policy is null || policy.Clients.Count == 0
            || await db.Clients.CountAsync(one => policy.Clients.Contains(one.Id), ct).ConfigureAwait(false) == policy.Clients.Count;

    public static async Task ForgetAsync(AppDbContext db, IReadOnlyCollection<long> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return;
        }

        foreach (var one in await db.Clients.Where(one => one.InboundAccessJson != null).ToListAsync(ct).ConfigureAwait(false))
        {
            if (Read(one.InboundAccessJson) is { } policy && policy.Clients.Any(ids.Contains))
            {
                one.InboundAccessJson = Write(policy with { Clients = [.. policy.Clients.Except(ids)] });
            }
        }

        foreach (var one in await db.Configs.Where(one => one.InboundAccessJson != null).ToListAsync(ct).ConfigureAwait(false))
        {
            if (Read(one.InboundAccessJson) is { } policy && policy.Clients.Any(ids.Contains))
            {
                one.InboundAccessJson = Write(policy with { Clients = [.. policy.Clients.Except(ids)] });
            }
        }
    }
}
