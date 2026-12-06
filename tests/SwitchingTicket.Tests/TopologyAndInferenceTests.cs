using SwitchingTicket.Core.Domain;
using SwitchingTicket.Core.Engine;
using SwitchingTicket.Tests.Infrastructure;
using Xunit;

namespace SwitchingTicket.Tests;

/// <summary>拓扑连通性、等电位旁路与间隔状态推断的单元测试。</summary>
public class TopologyAndInferenceTests
{
    private readonly Topology _topo = new(SampleFixture.Station);

    [Fact]
    public void DefaultNormalState_TwoBuses_AreParallel_ThroughBusCoupler()
    {
        var pos = SampleFixture.DefaultSnapshot().Positions;
        Assert.True(_topo.AreConnected("BUS-I", "BUS-II", pos));
    }

    [Fact]
    public void OpenBusCouplerBreaker_Disconnects_TwoBuses()
    {
        var pos = SampleFixture.DefaultSnapshot().Positions;
        pos["BC-CB"] = SwitchPosition.Open;
        Assert.False(_topo.AreConnected("BUS-I", "BUS-II", pos));
    }

    [Fact]
    public void TransferDisconnector_HasEquipotentialBypass_WhenCouplerClosed()
    {
        var pos = SampleFixture.DefaultSnapshot().Positions;
        var targetDs = _topo.Device("L2-DS-I")!; // 1021：BUS-I ↔ L2-M
        // L2 当前运行在 II 母：1022 合、母联 100/1001/1002 合 → 存在绕开 1021 的等电位通路
        Assert.True(_topo.HasEquipotentialBypass(targetDs, pos));
    }

    [Fact]
    public void LoadDisconnector_HasNoBypass_WhenBreakerClosed()
    {
        var pos = SampleFixture.DefaultSnapshot().Positions;
        var loadDs = _topo.Device("L1-DS-L")!;
        Assert.False(_topo.HasEquipotentialBypass(loadDs, pos));
    }

    [Theory]
    [InlineData(null, BayMode.Running)]                 // 默认：101 合、刀闸合
    [InlineData("CB-open", BayMode.HotStandby)]        // 只跳断路器
    [InlineData("CB-and-load-open", BayMode.ColdStandby)]
    [InlineData("ground-closed", BayMode.Maintenance)]
    public void BayMode_Inference_MatchesPositionCombinations(string? variant, BayMode expected)
    {
        var overrides = new Dictionary<string, SwitchPosition>();
        switch (variant)
        {
            case "CB-open":
                overrides["L1-CB"] = SwitchPosition.Open;
                break;
            case "CB-and-load-open":
                overrides["L1-CB"] = SwitchPosition.Open;
                overrides["L1-DS-L"] = SwitchPosition.Open;
                overrides["L1-DS-I"] = SwitchPosition.Open;
                break;
            case "ground-closed":
                overrides["L1-CB"] = SwitchPosition.Open;
                overrides["L1-DS-L"] = SwitchPosition.Open;
                overrides["L1-DS-I"] = SwitchPosition.Open;
                overrides["L1-ES-LINE"] = SwitchPosition.Closed;
                break;
        }
        var snapshot = StationSnapshot.FromOverrides(
            SampleFixture.Station, SampleFixture.Catalog.Document.DefaultPositions, overrides, null, "t");
        var bay = SampleFixture.Station.FindBay("BAY-L1")!;

        Assert.Equal(expected, BayStateInference.Infer(_topo, bay, snapshot.Positions));
    }

    [Fact]
    public void Energization_Analyzer_Traces_ThroughClosedBay()
    {
        var pos = SampleFixture.DefaultSnapshot().Positions;
        var live = EnergizationAnalyzer.LiveNodes(
            SampleFixture.Station, pos, new[] { "BUS-I", "BUS-II" });

        // 河滨线运行：BUS-I→1011→L1-M→101→L1-L→1013→L1-LINE 全部导通
        Assert.Contains("L1-LINE", live);
        Assert.Contains("BUS-II", live);
    }

    [Fact]
    public void Energization_Analyzer_SeesLineNodeDead_AfterOutageChain()
    {
        var pos = SampleFixture.DefaultSnapshot().Positions;
        pos["L1-CB"] = SwitchPosition.Open;
        pos["L1-DS-L"] = SwitchPosition.Open;
        pos["L1-DS-I"] = SwitchPosition.Open;

        var live = EnergizationAnalyzer.LiveNodes(
            SampleFixture.Station, pos, new[] { "BUS-I", "BUS-II" });

        Assert.DoesNotContain("L1-LINE", live);
        Assert.DoesNotContain("L1-L", live);
        // 母线本身仍是电源节点（本站其他间隔仍运行）
        Assert.Contains("BUS-I", live);
    }

    [Fact]
    public void SampleCatalog_ContainsSixScenarios_WithRequiredTargets()
    {
        var doc = SampleFixture.Catalog.Document;
        Assert.Equal(28, doc.Station.Devices.Count);
        Assert.Equal(6, doc.Scenarios.Count);
        Assert.Contains(doc.Scenarios, s => s.Id == "S6-BUSI-MAINT" && s.Request.Buses.Count == 1);
    }
}
