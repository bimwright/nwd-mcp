using Bimwright.Nwd.Shared.Handlers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

// D11 / ALIGN-05 (family contract, owner decision 2026-11-16): nwd_execute_search_set(select=true) selects
// under read-only like the other selection tools; only an older gateway's explicit read_only_enforced flag stops it.
public class SearchSetSelectPolicyTests
{
    [Fact]
    public void Select_is_kept_when_only_the_connection_is_read_only()
    {
        var (select, enforced) = SearchSetSelectPolicy.Decide(new JObject { ["select"] = true }, connectionReadOnly: true);

        Assert.True(select);
        Assert.True(enforced);
    }

    [Fact]
    public void An_older_gateways_read_only_enforced_flag_still_blocks_selecting()
    {
        var p = new JObject { ["select"] = true, ["read_only_enforced"] = true };

        var (select, enforced) = SearchSetSelectPolicy.Decide(p, connectionReadOnly: false);

        Assert.False(select);
        Assert.True(enforced);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nothing_is_selected_unless_select_is_true(bool connectionReadOnly)
    {
        var (select, _) = SearchSetSelectPolicy.Decide(new JObject(), connectionReadOnly);

        Assert.False(select);
    }

    [Fact]
    public void A_writable_connection_selects_and_does_not_report_read_only()
    {
        var (select, enforced) = SearchSetSelectPolicy.Decide(new JObject { ["select"] = true }, connectionReadOnly: false);

        Assert.True(select);
        Assert.False(enforced);
    }
}
