using AmneziaGeo.Server.Dal;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Tests;

internal static class FederationLegacyData
{
    internal static async Task<Guid> PeerAsync(AppDbContext db, string roles, string link, CancellationToken ct)
    {
        var peer = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO FederationPeers (Id, HttpsAddress, RolesJson, PairedUtc, LinkId, PeerKey)
            VALUES ({peer}, 'https://peer.example.net/', {roles}, CURRENT_TIMESTAMP, {link}, X'01')
            """, ct).ConfigureAwait(false);
        return peer;
    }
}
