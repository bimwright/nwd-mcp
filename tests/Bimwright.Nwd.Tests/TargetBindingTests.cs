using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>Family contract FC-TGT-01..06 / BW-TARGET-001 §6 against a fake process table.</summary>
public sealed class TargetBindingTests
{
    private static readonly DateTime T0 = new(2026, 11, 16, 8, 0, 0, DateTimeKind.Utc);
    private readonly List<TargetDescriptor> _live = new();
    private readonly Dictionary<int, ProcessProbe> _processes = new();

    private TargetDescriptor Host(int pid, int year = 2025, string? title = null, DateTime? start = null)
    {
        var started = start ?? T0.AddMinutes(pid);
        _processes[pid] = new ProcessProbe(ProcessState.Alive, started);
        var d = new TargetDescriptor
        {
            TargetId = $"navis-{year}-{pid}", HostYear = year, NavisworksYear = year, Pid = pid, ProcessId = pid,
            ProcessStartUtc = started, ObservedStartUtc = started, IdentityVerified = true,
            HostApp = "navisworks", Port = 1000 + pid, AuthToken = "t" + pid, DocumentTitle = title
        };
        _live.Add(d);
        return d;
    }

    private void Kill(int pid)
    {
        _processes[pid] = new ProcessProbe(ProcessState.Gone, null);
        _live.RemoveAll(d => d.ProcessIdNormalized == pid);
    }

    private TargetBinding Binding(string? selector = null)
    {
        Assert.True(TargetSelector.TryParse(selector, out var parsed, out _));
        return new TargetBinding(parsed, () => _live.ToList(),
            pid => _processes.TryGetValue(pid, out var p) ? p : new ProcessProbe(ProcessState.Gone, null),
            pid => "Navisworks " + pid);
    }

    /// <summary>One wire command that reaches the instance: capture, validate, write (commit).</summary>
    private static TargetCall Send(TargetBinding binding, long? pinned = null)
    {
        var call = binding.Capture(pinned);
        binding.Validate(call);
        binding.Commit(call);
        return call;
    }

    private static NwdGatewayException Refused(Action action, string code)
    {
        var ex = Assert.Throws<NwdGatewayException>(action);
        Assert.Equal(code, ex.Code);
        Assert.Equal(code, (string?)ex.Target!["code"]);
        return ex;
    }

    [Fact]
    public void NoLiveInstanceIsNoTarget()
        => Refused(() => Binding().Capture(null), "NO_TARGET");

    [Fact]
    public void SingleInstanceIsSelectedOnFirstCommand()
    {
        Host(10);
        var binding = Binding();
        var call = binding.Capture(null);
        Assert.Equal("navis-2025-10", call.Descriptor.TargetId);
        Assert.Equal(1, call.Generation);
    }

    [Fact]
    public void TwoMatchingInstancesWithNoChoiceAreAmbiguous() // FC-TGT-02
    {
        Host(10, 2025); Host(11, 2026);
        var binding = Binding();
        var ex = Refused(() => binding.Capture(null), "AMBIGUOUS_TARGET");
        Assert.False((bool)ex.Target!["sent"]!);
        Assert.Equal(2, ((JArray)ex.Target["candidates"]!).Count);
        Assert.Equal("none", (string?)binding.Snapshot()["binding_state"]);
    }

    [Fact]
    public void YearSelectorChoosesOnlyThatYear()
    {
        Host(10, 2025); Host(11, 2026);
        Assert.Equal("navis-2025-10", Binding("2025").Capture(null).Descriptor.TargetId);
    }

    [Fact]
    public void LostImplicitInstanceNeverFallsThroughToAnother() // FC-TGT-01, §6.5
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        Host(11);
        Kill(10);

        var ex = Refused(() => binding.Capture(null), "TARGET_CHANGED");
        Assert.Equal("not_started", (string?)ex.Target!["outcome"]);
        Assert.Equal("navis-2025-11", (string?)ex.Target["current"]!["target_id"]);
        Refused(() => binding.Capture(null), "TARGET_CHANGED"); // stays lost until confirmed
        var state = binding.Snapshot();
        Assert.Equal("lost", (string?)state["binding_state"]);
        Assert.True((bool)state["confirmation_required"]!);
        Assert.Equal("navis-2025-11", (string?)state["next_target_id"]);

        binding.Switch("pid:11", rebind: false);
        var call = binding.Capture(null);
        Assert.Equal("navis-2025-11", call.Descriptor.TargetId);
        Assert.Equal(2, call.Generation);
    }

    [Fact]
    public void LostImplicitInstanceWithTwoOthersIsAmbiguous()
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        Host(11); Host(12);
        Kill(10);
        Refused(() => binding.Capture(null), "AMBIGUOUS_TARGET");
    }

    [Fact]
    public void LostExplicitInstanceIsTargetLost()
    {
        Host(10); Host(11);
        var binding = Binding("pid:10");
        Send(binding);
        Kill(10);
        var ex = Refused(() => binding.Capture(null), "TARGET_LOST");
        Assert.Single((JArray)ex.Target!["candidates"]!);
    }

    [Fact]
    public void ReusedPidIsDetectedByProcessStartTime() // FC-TGT-04
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        _processes[10] = new ProcessProbe(ProcessState.Alive, T0.AddHours(5)); // same PID, new process
        _live.Clear();
        Refused(() => binding.Capture(null), "NO_TARGET");
        Assert.Equal("lost", (string?)binding.Snapshot()["binding_state"]);
    }

    [Fact]
    public void RunningInstanceWithoutDescriptorIsUnavailableAndKeepsBinding()
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        _live.Clear(); // listener stopped, process alive
        Refused(() => binding.Capture(null), "TARGET_UNAVAILABLE");
        Assert.Equal("bound", (string?)binding.Snapshot()["binding_state"]);
    }

    [Fact]
    public void ListenerRestartRefreshesEndpointForTheSameInstance()
    {
        var host = Host(10);
        var binding = Binding();
        Send(binding);
        host.Port = 4242; host.AuthToken = "fresh";
        var call = binding.Capture(null);
        Assert.Equal(4242, call.Descriptor.Port);
        Assert.Equal(1, call.Generation);
    }

    [Fact]
    public void ImplicitSelectorCannotMoveAnExistingBinding() // FC-TGT-03
    {
        Host(10, 2025);
        var binding = Binding();
        Send(binding);
        Host(11, 2026);
        Refused(() => binding.Switch("2026", rebind: false), "TARGET_REBIND_REQUIRED");
        Refused(() => binding.Switch("auto", rebind: false), "AMBIGUOUS_TARGET");
        Assert.Equal("navis-2025-10", (string?)binding.Snapshot()["bound_target_id"]);

        binding.Switch("pid:11", rebind: false); // first choice was implicit, so no rebind needed
        Assert.Equal("navis-2026-11", (string?)binding.Snapshot()["bound_target_id"]);
    }

    // T-25e: an instance confirmed with a year selector was described as "selected explicitly".
    [Fact]
    public void Rebind_refusal_says_the_instance_was_confirmed_with_switch_target() // FC-TGT-03
    {
        Host(10, 2025); Host(11, 2026);
        var binding = Binding();
        binding.Switch("2025", rebind: false);

        var ex = Refused(() => binding.Switch("pid:11", rebind: false), "TARGET_REBIND_REQUIRED");

        Assert.Contains("was confirmed with nwd_switch_target", ex.Message);
        Assert.DoesNotContain("selected explicitly", ex.Message);
    }

    [Fact]
    public void LeavingALiveExplicitChoiceNeedsRebind() // FC-TGT-03
    {
        Host(10); Host(11);
        var binding = Binding();
        binding.Switch("pid:10", rebind: false);
        Refused(() => binding.Switch("pid:11", rebind: false), "TARGET_REBIND_REQUIRED");
        Assert.Equal(1, binding.Generation);

        var result = binding.Switch("id:navis-2025-11", rebind: true);
        Assert.True((bool)result["ok"]!);
        Assert.Equal("navis-2025-10", (string?)result["previous"]!["target_id"]);
        Assert.Equal(2, binding.Generation);
        Assert.Equal("navis-2025-11", (string?)binding.Snapshot()["last_switch"]!["to"]);
    }

    [Fact]
    public void SwitchingToTheSameInstanceKeepsTheGeneration()
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        binding.Switch("navis-2025-10", rebind: false);
        Assert.Equal(1, binding.Generation);
        Assert.Equal("explicit", (string?)binding.Snapshot()["binding"]);
    }

    // FC-SRV-08 / D10, T-28: under --read-only, or without the meta toolset, nwd_switch_target is not registered, so
    // guidance names the start-up option instead of a tool the agent cannot call.
    private TargetBinding BindingWithoutSwitch(string? selector = null, bool canList = true)
    {
        Assert.True(TargetSelector.TryParse(selector, out var parsed, out _));
        return new TargetBinding(parsed, () => _live.ToList(),
            pid => _processes.TryGetValue(pid, out var p) ? p : new ProcessProbe(ProcessState.Gone, null),
            pid => "Navisworks " + pid, canSwitch: false, canList: canList);
    }

    private static void AssertStartupGuidance(NwdGatewayException ex, string pid, string? recommended)
    {
        Assert.Contains($"restart the gateway with --target pid:{pid}", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nwd_switch_target(", ex.Message);
        Assert.Equal(recommended, (string?)ex.Target!["recommended_next_tool"]);
    }

    [Fact]
    public void Without_switch_tool_ambiguous_guidance_names_the_startup_target()
    {
        Host(10);
        Host(11);
        var ex = Refused(() => BindingWithoutSwitch().Capture(null), "AMBIGUOUS_TARGET");
        AssertStartupGuidance(ex, "<n>", "nwd_list_available_targets");
    }

    [Fact]
    public void Without_switch_tool_lost_explicit_target_names_the_startup_target()
    {
        Host(10);
        Host(11);
        var binding = BindingWithoutSwitch("pid:10");
        Send(binding);
        Kill(10);
        var ex = Refused(() => binding.Capture(null), "TARGET_LOST");
        AssertStartupGuidance(ex, "<n>", "nwd_list_available_targets");
    }

    [Fact]
    public void Without_switch_tool_changed_target_names_the_startup_target()
    {
        Host(10);
        var binding = BindingWithoutSwitch("2025");
        Send(binding);
        Kill(10);
        Host(11);
        var ex = Refused(() => binding.Capture(null), "TARGET_CHANGED");
        AssertStartupGuidance(ex, "11", "nwd_list_available_targets");
    }

    [Fact]
    public void Without_switch_tool_lost_ambiguous_target_names_the_startup_target()
    {
        Host(10);
        var binding = BindingWithoutSwitch("2025");
        Send(binding);
        Kill(10);
        Host(11);
        Host(12);
        var ex = Refused(() => binding.Capture(null), "AMBIGUOUS_TARGET");
        AssertStartupGuidance(ex, "<n>", "nwd_list_available_targets");
    }

    [Fact]
    public void Without_meta_tools_no_tool_is_recommended()
    {
        Host(10);
        Host(11);
        var ex = Refused(() => BindingWithoutSwitch(canList: false).Capture(null), "AMBIGUOUS_TARGET");
        AssertStartupGuidance(ex, "<n>", null);
        Assert.DoesNotContain("nwd_list_available_targets", ex.Message);
    }

    [Theory] // FC-TGT-06, T-15: the §6.1 grammar has no empty form; "" used to switch as auto
    [InlineData("")]
    [InlineData("   ")]
    public void EmptySelectorIsRefusedAndKeepsTheBinding(string selector)
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        var ex = Refused(() => binding.Switch(selector, rebind: false), "INVALID_TARGET_SELECTOR");
        Assert.Contains("an empty target selector is not valid", ex.Message);
        Assert.Equal("navis-2025-10", (string?)binding.Snapshot()["bound_target_id"]);
    }

    [Fact] // FC-TGT-06, R2-03: null means "no selector configured" only at start-up; nwd_switch_target refuses it
    public void NullSelectorIsAutoAtStartupButRefusedBySwitch()
    {
        Host(10);
        Assert.True(TargetSelector.TryParse(null, out var startup, out _));
        Assert.Equal(SelectorKind.Auto, startup.Kind);
        var binding = Binding();

        var ex = Refused(() => binding.Switch(null, rebind: false), "INVALID_TARGET_SELECTOR");
        Refused(() => binding.PrepareSwitch(null, rebind: false), "INVALID_TARGET_SELECTOR");

        Assert.Contains("an empty target selector is not valid", ex.Message);
        Assert.Equal("none", (string?)binding.Snapshot()["binding_state"]);
        Assert.Equal(0, binding.Generation);
        Assert.Equal("navis-2025-10", Send(binding).Descriptor.TargetId);   // the start-up auto selector still applies
        Assert.Equal("implicit", (string?)binding.Snapshot()["binding"]);
    }

    [Theory] // FC-TGT-06
    [InlineData("R24")]
    [InlineData("2030")]
    [InlineData("pid:abc")]
    [InlineData("pid:0")]
    [InlineData("id:")]
    [InlineData("revit-2025-1")]
    public void InvalidSelectorIsRefusedAndKeepsTheBinding(string selector)
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        Refused(() => binding.Switch(selector, rebind: false), "INVALID_TARGET_SELECTOR");
        Assert.Equal("navis-2025-10", (string?)binding.Snapshot()["bound_target_id"]);
    }

    // ---- nwd_switch_target(verify=true): the binding moves only once the document is confirmed (FC-TGT-01) ----

    private static void Verified(TargetBinding binding, string selector, string documentId, bool rebind = false)
    {
        var probe = binding.PrepareSwitch(selector, rebind);
        binding.CompleteSwitch(selector, rebind, probe, documentId, documentId + ".nwd");
    }

    [Fact]
    public void FC_TGT_01_PreparingAVerifiedSwitchChangesNothingAndItsProbeCarriesNoConfirmedDocument()
    {
        Host(10); Host(11);
        var binding = Binding();
        Verified(binding, "pid:10", "doc-a");
        var before = binding.Snapshot();

        var probe = binding.PrepareSwitch("pid:11", rebind: true);

        Assert.True(probe.Probe);
        Assert.Equal("navis-2025-11", probe.Descriptor.TargetId);
        Assert.Null(binding.PinnedDocument(probe));
        Assert.True(JToken.DeepEquals(before, binding.Snapshot()));
        Assert.Equal("doc-a", binding.PinnedDocument(binding.Capture(1))?.Id);
    }

    [Fact]
    public void FC_TGT_03_AVerifiedSwitchFollowsTheRebindRule()
    {
        Host(10); Host(11);
        var binding = Binding();
        Verified(binding, "pid:10", "doc-a");

        Refused(() => binding.PrepareSwitch("pid:11", rebind: false), "TARGET_REBIND_REQUIRED");

        Assert.Equal("navis-2025-10", (string?)binding.Snapshot()["bound_target_id"]);
        Assert.Equal("doc-a", (string?)binding.Snapshot()["confirmed_document_id"]);
    }

    [Fact]
    public void FC_TGT_01_ABindingThatMovedWhileVerifyingIsNotReplaced()
    {
        Host(10); Host(11); Host(12);
        var binding = Binding();
        Verified(binding, "pid:10", "doc-a");
        var probe = binding.PrepareSwitch("pid:11", rebind: true);
        binding.Switch("pid:12", rebind: true);   // the agent moved the binding meanwhile
        var moved = binding.Snapshot();

        var ex = Refused(() => binding.CompleteSwitch("pid:11", true, probe, "doc-b", "doc-b.nwd"), "TARGET_CHANGED");

        Assert.Contains("The binding was not changed by this call", ex.Message);
        Assert.True(JToken.DeepEquals(moved, binding.Snapshot()));
    }

    [Fact]
    public void SwitchToUnknownInstanceIsNoTargetAndKeepsTheBinding()
    {
        Host(10);
        var binding = Binding();
        Send(binding);
        Refused(() => binding.Switch("pid:99", rebind: false), "NO_TARGET");
        Assert.Equal(1, binding.Generation);
    }

    [Fact]
    public void ListAndGetNeverSelect() // FC-TGT-05
    {
        Host(10);
        var binding = Binding();
        var rows = binding.ListRows();
        var state = binding.Snapshot();
        Assert.False((bool)rows[0]["is_current"]!);
        Assert.Equal("Navisworks 10", (string?)rows[0]["window_title"]);
        Assert.Equal("none", (string?)state["binding_state"]);
        Assert.Equal(0, (long)state["generation"]!);
        Assert.Equal("navis-2025-10", (string?)state["next_target_id"]);
        Assert.Equal(0, binding.Generation);
    }

    [Fact]
    public void CallPinnedToAnOldGenerationIsNotSent() // §6.6
    {
        Host(10);
        var binding = Binding();
        var first = Send(binding, binding.Generation); // pinned at none (0): may make the first choice
        Assert.Equal(1, first.Generation);
        Host(11);
        binding.Switch("pid:11", rebind: false);

        Refused(() => binding.Capture(1), "TARGET_CHANGED");
        Refused(() => binding.Validate(first), "TARGET_CHANGED");
        Assert.Equal("navis-2025-11", binding.Capture(2).Descriptor.TargetId);
    }

    [Fact]
    public void CallPinnedBeforeAnyBindingIsNotSentAfterTheBindingMoved() // review P1, §6.6
    {
        Host(10);
        var binding = Binding();
        const long arrivedAtNone = 0;           // e.g. delayed by a SQLite read before its first wire command
        Send(binding, arrivedAtNone);           // another call makes the first binding: A, generation 1
        Assert.Equal("navis-2025-10", binding.Capture(arrivedAtNone).Descriptor.TargetId); // still the first binding
        Host(11);
        binding.Switch("pid:11", rebind: true); // A -> B, generation 2

        Refused(() => binding.Capture(arrivedAtNone), "TARGET_CHANGED");
    }

    [Fact]
    public void FirstSelectionIsNotBoundUntilTheRequestIsWritten() // review P2, §6.3-6.4
    {
        Host(10);
        var binding = Binding();
        var call = binding.Capture(null);       // connect to A fails after this: nothing written
        Assert.True(call.Tentative);
        Assert.Equal("none", (string?)binding.Snapshot()["binding_state"]);

        Kill(10); Host(11);                     // A goes away, B appears
        var next = Send(binding);
        Assert.Equal("navis-2025-11", next.Descriptor.TargetId); // first selection, not TARGET_LOST
        Assert.Equal("bound", (string?)binding.Snapshot()["binding_state"]);
        Assert.Equal(1, binding.Generation);
    }

    [Fact]
    public void ConcurrentFirstCallsToTheSameInstanceBothGoOut()
    {
        Host(10);
        var binding = Binding();
        var a = binding.Capture(0);
        var b = binding.Capture(0);
        binding.Validate(a); binding.Commit(a);
        binding.Validate(b); binding.Commit(b);  // same instance, nothing changed since the first binding
        Assert.Equal(1, binding.Generation);
    }

    [Fact]
    public void TentativeCallIsRefusedWhenASwitchBoundAnotherInstanceFirst()
    {
        Host(10); Host(11, 2026);
        var binding = Binding("2025");
        var call = binding.Capture(0);           // tentative: A
        binding.Switch("pid:11", rebind: false); // the agent pins B before the call is written
        Refused(() => binding.Validate(call), "TARGET_CHANGED");
    }

    private TargetBinding SandboxedBinding(string? selector = null)
    {
        Assert.True(TargetSelector.TryParse(selector, out var parsed, out _));
        return new TargetBinding(parsed, () => _live.ToList(),
            pid => _processes.TryGetValue(pid, out var p) ? p : new ProcessProbe(ProcessState.Gone, null),
            pid => "Navisworks " + pid,
            () => new JObject { ["detected"] = true, ["kind"] = "appcontainer" });
    }

    [Fact]
    public void FC_TGT_07_SandboxedLostBindingWithNoLiveInstanceIsClientSandboxed()
    {
        Host(10);
        var binding = SandboxedBinding();
        Send(binding);
        Kill(10);
        var ex = Refused(() => binding.Capture(null), "CLIENT_SANDBOXED");
        Assert.Equal(ClientSandbox.Message, ex.Message);
        Assert.Equal("appcontainer", (string?)ex.Target!["sandbox"]?["kind"]);
    }

    [Fact]
    public void FC_TGT_07_SandboxedButOtherInstancesLiveKeepsNoTarget()
    {
        Host(10, year: 2025);
        Refused(() => SandboxedBinding("2027").Capture(null), "NO_TARGET");
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData(" AUTO ", "auto")]
    [InlineData("2027", "2027")]
    [InlineData("PID:42", "pid:42")]
    [InlineData("id:navis-2025-7", "id:navis-2025-7")]
    [InlineData("navis-2025-7", "id:navis-2025-7")]
    public void SelectorsNormalize(string? raw, string expected)
    {
        Assert.True(TargetSelector.TryParse(raw, out var selector, out var error), error);
        Assert.Equal(expected, selector.Text);
    }
}
