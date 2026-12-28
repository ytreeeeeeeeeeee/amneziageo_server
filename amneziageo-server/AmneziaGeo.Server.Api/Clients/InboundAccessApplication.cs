using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Api.Clients;

public static class InboundAccessApplication
{
    public const string CreatedId = "inbound-access-created-id";
    public static async ValueTask<object?> CheckAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (ApplyFault ex)
        {
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("InboundAccess").LogError(ex, "the client access rules could not be applied");
            var id = context.HttpContext.Items.TryGetValue(CreatedId, out var created) && created is long made ? made
                : context.HttpContext.Request.RouteValues.TryGetValue("id", out var value) && long.TryParse(value?.ToString(), out var held) ? held : default(long?);
            return Results.Json(new
            {
                id,
                error = "inbound-access-not-applied",
                message = "the settings were saved but the client access rules were not applied",
                detail = ex.Message,
            }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    public static async Task RequireAsync(ConfigStore configs, ClientStore clients, EndpointHost host, CancellationToken ct)
    {
        var result = await host.FirewallAsync(
            await configs.ListAsync(ct).ConfigureAwait(false),
            await clients.ListAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        if (!result.IsDone)
        {
            throw new ApplyFault(result.Message);
        }
    }

    private sealed class ApplyFault : Exception
    {
        /// <summary>
        /// ctor
        /// </summary>
        public ApplyFault(string message) : base(message)
        {
        }
    }
}
