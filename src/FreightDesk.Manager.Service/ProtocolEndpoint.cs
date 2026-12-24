using System.Text.Json;
using FreightDesk.Manager.Core.Printing;
using FreightDesk.Manager.Core.Scales;
using FreightDesk.Manager.Printing;
using FreightDesk.Manager.Protocol;
using Microsoft.Extensions.Options;

namespace FreightDesk.Manager.Service;

/// <summary>
/// The single HTTP endpoint on <c>localhost:24444</c> (plan §3.1, §3.7): a WebSocket upgrade on any
/// path, <c>GET /health</c>, and <c>GET</c> anything else → 200 text.
/// </summary>
internal sealed class ProtocolEndpoint(
    V0Dispatcher dispatcher,
    OriginPolicy originPolicy,
    SessionRegistry registry,
    IOptionsMonitor<ServerOptions> serverOptions,
    IScaleService scales,
    PrintQueue? printQueue,
    TimeProvider time,
    ILoggerFactory loggerFactory)
{
    private static readonly DateTimeOffset StartedAt = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
    private readonly ILogger _logger = loggerFactory.CreateLogger<ProtocolEndpoint>();

    public async Task HandleAsync(HttpContext ctx, CancellationToken stopping)
    {
        if (ctx.WebSockets.IsWebSocketRequest)
        {
            await AcceptAsync(ctx, stopping).ConfigureAwait(false);
            return;
        }

        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method))
        {
            ctx.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        if (ctx.Request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase))
        {
            await HealthAsync(ctx).ConfigureAwait(false);
            return;
        }

        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync("FreightDesk Manager active\n", ctx.RequestAborted).ConfigureAwait(false);
    }

    private async Task AcceptAsync(HttpContext ctx, CancellationToken stopping)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (originPolicy.Evaluate(origin.Length == 0 ? null : origin) == OriginDecision.Rejected)
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (registry.Count >= serverOptions.CurrentValue.MaxConnections)
        {
            _logger.LogWarning("Connection limit {Max} reached; refusing a WebSocket", serverOptions.CurrentValue.MaxConnections);
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        using var socket = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var context = new RequestContext(registry.NextConnectionId(), origin.Length == 0 ? null : origin);
        var session = new ProtocolSession(socket, context, ctx.Request.Path.Value ?? "/", dispatcher, serverOptions.CurrentValue,
            originPolicy, time, loggerFactory.CreateLogger<ProtocolSession>());

        registry.Add(session);
        _logger.LogDebug("Connection {ConnId} opened (path {Path}, origin {Origin}); {Count} open",
            context.ConnectionId, session.Path, context.Origin ?? "none", registry.Count);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, ctx.RequestAborted);
            await session.RunAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            registry.Remove(session);
            _logger.LogDebug("Connection {ConnId} closed; {Count} open", context.ConnectionId, registry.Count);
        }
    }

    private async Task HealthAsync(HttpContext ctx)
    {
        // DNS-rebinding guard: only answer requests addressed to the loopback by name or address.
        var host = ctx.Request.Host.Host;
        if (host is not ("localhost" or "127.0.0.1" or "[::1]" or "::1"))
        {
            ctx.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
            return;
        }
        var origin = ctx.Request.Headers.Origin.ToString();
        if (originPolicy.Evaluate(origin.Length == 0 ? null : origin) == OriginDecision.Rejected)
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var body = new
        {
            version = V1Handler.AgentVersion,
            uptimeSeconds = (long)(DateTimeOffset.UtcNow - StartedAt).TotalSeconds,
            connections = registry.Count,
            queueDepth = printQueue?.QueueDepth ?? 0,
            printsToday = printQueue?.PrintsToday ?? 0,
            originMode = originPolicy.Mode.ToString().ToLowerInvariant(),
            scales = scales.ListScales().Select(s => new { s.Port, s.Description, s.IsDefault }),
        };
        ctx.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(ctx.Response.Body, body, JsonOptions, ctx.RequestAborted).ConfigureAwait(false);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
