using SwitchingTicket.Core.Domain;
using SwitchingTicket.Core.Engine;
using SwitchingTicket.Tests.Infrastructure;
using Xunit;

namespace SwitchingTicket.Tests;

/// <summary>
/// 六个样例场景的端到端测试：全部必须通过校验，且关键顺序/闸门/终态满足领域规则。
/// </summary>
public class ScenarioTicketTests
{
    [Fact]
    public void AllSampleScenarios_GenerateValidTickets()
    {
        var ids = SampleFixture.Catalog.Document.Scenarios.Select(s => s.Id).ToList();
        Assert.Equal(6, ids.Count);

        foreach (var id in ids)
        {
            var ticket = SampleFixture.Generate(id);
            Assert.True(ticket.IsValid,
                $"场景 {id} 校验失败：{string.Join(" | ", ticket.Errors.Select(e => $"{e.Code}:{e.Message}"))}");
            Assert.Equal(ticket.Steps.Count, ticket.Stats.TotalSteps);
            Assert.All(ticket.Steps, s => Assert.InRange(s.Order, 1, ticket.Steps.Count));
        }
    }

    [Fact]
    public void S1_LineOutage_MandatesBreaker_LoadDs_BusDs_VoltageTest_EsOrder()
    {
        var t = SampleFixture.Generate("S1-L1-OUT-MAINT");

        var cbOpen = SampleFixture.OpOrder(t, "L1-CB", DeviceAction.Open);
        var loadOpen = SampleFixture.OpOrder(t, "L1-DS-L", DeviceAction.Open);
        var busOpen = SampleFixture.OpOrder(t, "L1-DS-I", DeviceAction.Open);
        var vt = SampleFixture.VoltageTestOrderAt(t, "L1-LINE");
        var esClose = SampleFixture.OpOrder(t, "L1-ES-LINE", DeviceAction.Close);

        Assert.NotNull(cbOpen);
        Assert.NotNull(loadOpen);
        Assert.NotNull(busOpen);
        Assert.NotNull(vt);
        Assert.NotNull(esClose);

        // 停电：断路器 → 负荷侧刀闸 → 母线侧刀闸
        Assert.True(cbOpen!.Value < loadOpen!.Value, "断路器必须先于线路侧刀闸拉开");
        Assert.True(loadOpen.Value < busOpen!.Value, "负荷侧刀闸必须先于母线侧刀闸拉开");
        // 合接地刀闸前必须在该处验明无电
        Assert.True(vt!.Value < esClose!.Value, "合 1017 接地刀闸前必须先在 L1-LINE 验电");

        // 终态：间隔检修
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["L1-CB"]);
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["L1-DS-L"]);
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["L1-DS-I"]);
        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["L1-ES-LINE"]);
        Assert.Equal(1, t.Stats.VoltageTestSteps);
    }

    [Fact]
    public void S2_LineRestore_ReversesOutageOrder_AndOpensGroundFirst()
    {
        var t = SampleFixture.Generate("S2-L1-RESTORE");

        var esOpen = SampleFixture.OpOrder(t, "L1-ES-LINE", DeviceAction.Open);
        var busClose = SampleFixture.OpOrder(t, "L1-DS-I", DeviceAction.Close);
        var loadClose = SampleFixture.OpOrder(t, "L1-DS-L", DeviceAction.Close);
        var cbClose = SampleFixture.OpOrder(t, "L1-CB", DeviceAction.Close);

        Assert.NotNull(esOpen);
        Assert.NotNull(busClose);
        Assert.NotNull(loadClose);
        Assert.NotNull(cbClose);

        // 送电逆序：接地刀闸拉开 → 母线侧刀闸合 → 负荷侧刀闸合 → 断路器合
        Assert.True(esOpen!.Value < busClose!.Value, "送电前必须先拉开接地刀闸");
        Assert.True(busClose.Value < loadClose!.Value, "送电先合母线侧刀闸");
        Assert.True(loadClose.Value < cbClose!.Value, "断路器最后合");

        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["L1-CB"]);
        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["L1-DS-I"]);
        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["L1-DS-L"]);
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["L1-ES-LINE"]);
        Assert.Equal(0, t.Stats.VoltageTestSteps);
    }

    [Fact]
    public void S3_DoubleBusTransfer_RemovesFuse_MakeBeforeBreak_RestoresFuse()
    {
        var t = SampleFixture.Generate("S3-L2-TRANSFER");

        var fuseRemove = SampleFixture.FuseOrder(t, FuseAction.Remove);
        var fuseRestore = SampleFixture.FuseOrder(t, FuseAction.Restore);
        var targetClose = SampleFixture.OpOrder(t, "L2-DS-I", DeviceAction.Close); // 目标 I 母侧 1021
        var sourceOpen = SampleFixture.OpOrder(t, "L2-DS-II", DeviceAction.Open); // 原 II 母侧 1022
        var couplerCheck = t.Steps.First(s => s.DeviceId == "BC-CB" && s.Kind == StepKind.Check)?.Order;

        Assert.NotNull(fuseRemove);
        Assert.NotNull(fuseRestore);
        Assert.NotNull(targetClose);
        Assert.NotNull(sourceOpen);
        Assert.NotNull(couplerCheck);

        // 先确认母联合位，再取操作电源
        Assert.True(couplerCheck!.Value < fuseRemove!.Value);
        // 取电源 → 先合目标母线侧 → 后拉原母线侧 → 装回电源
        Assert.True(fuseRemove.Value < targetClose!.Value, "倒母线前必须取下母联操作电源");
        Assert.True(targetClose.Value < sourceOpen!.Value, "倒母线刀闸必须先合后拉");
        Assert.True(sourceOpen.Value < fuseRestore!.Value, "全部刀闸倒换完成后才能装回操作电源");

        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["L2-DS-I"]);
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["L2-DS-II"]);
        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["L2-CB"]);
        Assert.All(t.Steps.Where(s => s.HasTag("transfer-ds")),
            s => Assert.InRange(s.Order, fuseRemove.Value + 1, fuseRestore.Value - 1));
    }

    [Fact]
    public void S4_MultiBayTransfer_SharedPrologue_AndFewerStepsThanSeparateTickets()
    {
        var t = SampleFixture.Generate("S4-MULTI-TRANSFER");

        // 每个间隔内部仍是先合目标、后拉原母线侧
        foreach (var bay in new[] { ("L1", "L1-DS-II", "L1-DS-I"), ("L3", "L3-DS-II", "L3-DS-I") })
        {
            var make = SampleFixture.OpOrder(t, bay.Item2, DeviceAction.Close);
            var brk = SampleFixture.OpOrder(t, bay.Item3, DeviceAction.Open);
            Assert.NotNull(make);
            Assert.NotNull(brk);
            Assert.True(make!.Value < brk!.Value, $"{bay.Item1} 倒母线必须先合目标侧后拉原侧");
        }

        // 母联熔断器只做一次取下、一次装回（多间隔共享同一准备阶段）
        Assert.Equal(2, t.Steps.Count(s => s.Kind == StepKind.FuseOperation));

        Assert.NotNull(t.Stats.SeparateTicketsTotalSteps);
        Assert.NotNull(t.Stats.SavedSteps);
        Assert.True(t.Stats.SeparateTicketsTotalSteps!.Value > t.Stats.TotalSteps,
            $"分别开票 {t.Stats.SeparateTicketsTotalSteps} 步应多于合并票 {t.Stats.TotalSteps} 步");
        Assert.True(t.Stats.SavedSteps!.Value > 0);

        // 紧凑策略存在多层设备汇总检查（断言数 >= 2 的检查步）
        Assert.Contains(t.Steps, s => s.Kind == StepKind.Check && s.Assertions.Count >= 2);
    }

    [Fact]
    public void S5_MultiBayOutage_SlicedOrder_PerPointVoltageTest_MinimizedSteps()
    {
        var t = SampleFixture.Generate("S5-MULTI-OUTAGE");

        foreach (var prefix in new[] { "L1", "L3" })
        {
            var cb = SampleFixture.OpOrder(t, $"{prefix}-CB", DeviceAction.Open);
            var load = SampleFixture.OpOrder(t, $"{prefix}-DS-L", DeviceAction.Open);
            var bus = SampleFixture.OpOrder(t, $"{prefix}-DS-I", DeviceAction.Open);
            var vt = SampleFixture.VoltageTestOrderAt(t, $"{prefix}-LINE");
            var es = SampleFixture.OpOrder(t, $"{prefix}-ES-LINE", DeviceAction.Close);

            Assert.True(cb!.Value < load!.Value && load.Value < bus!.Value,
                $"{prefix} 停电层级顺序被破坏");
            Assert.True(vt!.Value < es!.Value, $"{prefix} 接地前缺验电");
        }

        Assert.Equal(2, t.Stats.VoltageTestSteps);
        Assert.Equal(17, t.Stats.TotalSteps);
        Assert.Equal(32, t.Stats.SeparateTicketsTotalSteps);
        Assert.Equal(15, t.Stats.SavedSteps);
    }

    [Fact]
    public void S6_BusMaintenance_TransfersAllBays_ThenIsolatesBus_AndGroundsAfterTest()
    {
        var t = SampleFixture.Generate("S6-BUSI-MAINT");

        // 三个原 I 母间隔都先倒到 II 母（先合 II 母侧、后拉 I 母侧）
        foreach (var (bay, targetDs, sourceDs) in new[]
                 {
                     ("L1", "L1-DS-II", "L1-DS-I"),
                     ("L3", "L3-DS-II", "L3-DS-I"),
                     ("T1", "T1-DS-II", "T1-DS-I")
                 })
        {
            var make = SampleFixture.OpOrder(t, targetDs, DeviceAction.Close);
            var brk = SampleFixture.OpOrder(t, sourceDs, DeviceAction.Open);
            Assert.True(make!.Value < brk!.Value, $"{bay} 倒母线先合后拉顺序错误");
        }

        // 母线隔离：拉母联断路器 → 拉母联 I 母侧刀闸 → 拉 PT 刀闸
        var couplerOpen = SampleFixture.OpOrder(t, "BC-CB", DeviceAction.Open);
        var couplerDsOpen = SampleFixture.OpOrder(t, "BC-DS-I", DeviceAction.Open);
        var ptOpen = SampleFixture.OpOrder(t, "PTI-DS", DeviceAction.Open);
        var busVt = SampleFixture.VoltageTestOrderAt(t, "BUS-I");
        var busEsClose = SampleFixture.OpOrder(t, "BUSI-ES", DeviceAction.Close);

        Assert.True(couplerOpen!.Value < couplerDsOpen!.Value, "母线隔离应先拉母联断路器");
        Assert.True(couplerDsOpen.Value < ptOpen!.Value);
        Assert.True(ptOpen.Value < busVt!.Value);
        Assert.True(busVt!.Value < busEsClose!.Value, "合母线接地刀闸前必须验明 I 母无电");

        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["BUSI-ES"]);
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["BC-DS-I"]);
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["PTI-DS"]);
        Assert.Equal(SwitchPosition.Closed, t.ExpectedFinalPositions["L1-DS-II"]);
        Assert.Equal(SwitchPosition.Open, t.ExpectedFinalPositions["L1-DS-I"]);
    }
}
