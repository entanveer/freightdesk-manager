namespace FreightDesk.Manager.Protocol;

/// <summary>The <c>server</c> block of settings.json (plan §3.2, §3.4, §9.2).</summary>
public sealed class ServerOptions
{
    public const string Section = "server";

    /// <summary>Fixed by the FDO pages (<c>ws://localhost:24444</c>); configurable for tests only.</summary>
    public int Port { get; set; } = 24444;

    /// <summary>Also listen on <c>[::1]</c>. Skipped automatically when IPv6 is disabled.</summary>
    public bool ListenIPv6 { get; set; } = true;

    /// <summary><c>off</c> | <c>log</c> | <c>enforce</c>. Default <c>log</c> never blocks (D3).</summary>
    public string OriginMode { get; set; } = "log";

    /// <summary>
    /// FDO production, sandbox/staging (*.freightdesk.online), Eniture dev servers (freightdesk.eniture-devN.com)
    /// and local development. <c>*</c> wildcards allowed (<see cref="FreightDesk.Manager.Core.WildcardList"/>).
    /// </summary>
    public List<string> AllowedOrigins { get; set; } = ["https://freightdesk.online", "https://www.freightdesk.online", "https://*.freightdesk.online", "https://freightdesk.eniture-dev*.com", "https://*.eniture-dev*.com", "http://localhost", "http://localhost:*", "http://127.0.0.1", "http://127.0.0.1:*"];

    public int MaxConnections { get; set; } = 64;
    public int MaxFrameBytes { get; set; } = 64 * 1024;
    public int MaxMessagesPerSecond { get; set; } = 50;

    /// <summary>Concurrent in-flight requests per connection (prints wait for completion).</summary>
    public int MaxInFlightPerConnection { get; set; } = 32;

    public int KeepAliveSeconds { get; set; } = 30;
}
