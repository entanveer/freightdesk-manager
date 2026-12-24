using FreightDesk.Manager.Core;
using FreightDesk.Manager.Core.Logging;
using Xunit;

namespace FreightDesk.Manager.Core.Tests;

public class WildcardAndEventIdTests
{
    private static readonly string[] Origins =
        ["https://freightdesk.online", "https://*.freightdesk.online", "https://freightdesk.eniture-dev*.com", "http://localhost:*"];

    [Theory]
    [InlineData("https://freightdesk.online", true)]
    [InlineData("https://FreightDesk.Online/", true)]
    [InlineData("https://sandbox.freightdesk.online", true)]
    [InlineData("https://freightdesk.eniture-dev3.com", true)]
    [InlineData("http://localhost:8000", true)]
    [InlineData("https://freightdesk.online.evil.com", false)]
    [InlineData("https://evil.com/https://freightdesk.online", false)]
    [InlineData("https://a.b.freightdesk.online", true)]
    [InlineData("https://freightdesk.eniture-dev.evil.com", false)]
    [InlineData("https://freightdesk.eniture-dev-x.evil.com", false)]
    [InlineData("http://freightdesk.online", false)]
    [InlineData("https://user@x.freightdesk.online", false)]
    public void Origin_patterns(string origin, bool expected) => Assert.Equal(expected, WildcardList.Matches(Origins, origin));

    [Theory]
    [InlineData("FreightDesk.Manager.Printing.PrintQueue", 3, 3300)]
    [InlineData("FreightDesk.Manager.Protocol.OriginPolicy", 3, 2300)]
    [InlineData("FreightDesk.Manager.Scales.ScaleManager", 4, 4400)]
    [InlineData(null, 5, 1500)]
    public void Event_ids_are_stable(string? source, int level, int expected) => Assert.Equal(expected, EventIds.For(source, level));
}
