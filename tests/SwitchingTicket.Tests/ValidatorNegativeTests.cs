using SwitchingTicket.Core.Domain;
using SwitchingTicket.Core.Engine;
using SwitchingTicket.Tests.Infrastructure;
using Xunit;

namespace SwitchingTicket.Tests;

/// <summary>
/// 校验器必须能拦住手写票中最危险的四类错误：
/// 合接地刀闸不验电、带负荷拉刀闸、倒母线不取操作电源、带接地刀闸合闸送电。
/// </summary>
public class ValidatorNegativeTests
{
    private readonly TicketValidator _validator = new();

    private static OperationTicket TicketWith(params TicketStep[] steps)
    {
        for (var i = 0; i < steps.Length; i++) steps[i].Order = i + 1;
        return new OperationTicket { Steps = steps.ToList() };
    }

    [Fact]
    public void Close_GroundSwitch_WithoutVoltageTest_IsRejected()
    {
        var ticket = TicketWith(new TicketStep
        {
            Kind = StepKind.OperateDevice, DeviceId = "L1-ES-LINE", Action = DeviceAction.Close,
            Title = "合上1017接地刀闸"
        });

        var issues = _validator.Validate(ticket, SampleFixture.Station, SampleFixture.DefaultSnapshot());

        Assert.Contains(issues, i => i.Code == TicketValidator.CodeEsWithoutVoltageTest && i.Severity == "Error");
    }

    [Fact]
    public void Open_LoadDisconnector_WhileBreakerClosed_IsRejected()
    {
        // 默认运行方式：101 断路器合、1013 线路侧刀闸合，且无等电位旁路。
        var ticket = TicketWith(new TicketStep
        {
            Kind = StepKind.OperateDevice, DeviceId = "L1-DS-L", Action = DeviceAction.Open,
            Title = "拉开1013线路侧刀闸"
        });

        var issues = _validator.Validate(ticket, SampleFixture.Station, SampleFixture.DefaultSnapshot());

        Assert.Contains(issues, i => i.Code == TicketValidator.CodeDisconnectorLoad);
    }

    [Fact]
    public void TransferDisconnector_WithoutFuseRemoval_IsRejected()
    {
        // 物理等电位通路存在（1022+母联），但票里没有“取下母联操作电源”步骤。
        var ticket = TicketWith(new TicketStep
        {
            Kind = StepKind.OperateDevice, DeviceId = "L2-DS-I", Action = DeviceAction.Close,
            Title = "合上1021 I母侧刀闸", Tags = { "transfer-ds" }
        });

        var issues = _validator.Validate(ticket, SampleFixture.Station, SampleFixture.DefaultSnapshot());

        Assert.Contains(issues, i => i.Code == TicketValidator.CodeTransferFuse);
        // 不应误报带负荷拉刀闸（等电位条件成立）
        Assert.DoesNotContain(issues, i => i.Code == TicketValidator.CodeDisconnectorLoad);
    }

    [Fact]
    public void Close_Disconnector_OntoClosedGroundSwitch_IsRejected()
    {
        // 场景：1017 接地刀闸误在合位，1013 被合闸 → 把带电侧合到接地回路。
        var snapshot = StationSnapshot.FromOverrides(
            SampleFixture.Station,
            SampleFixture.Catalog.Document.DefaultPositions,
            new Dictionary<string, SwitchPosition>
            {
                ["L1-CB"] = SwitchPosition.Open,
                ["L1-DS-L"] = SwitchPosition.Open,
                ["L1-ES-LINE"] = SwitchPosition.Closed
            }, null, "bad");

        var ticket = TicketWith(new TicketStep
        {
            Kind = StepKind.OperateDevice, DeviceId = "L1-DS-L", Action = DeviceAction.Close,
            Title = "合上1013线路侧刀闸"
        });

        var issues = _validator.Validate(ticket, SampleFixture.Station, snapshot);

        Assert.Contains(issues, i => i.Code == TicketValidator.CodeCloseOntoGround);
    }

    [Fact]
    public void Check_AssertionMismatch_IsRejected()
    {
        var snapshot = SampleFixture.DefaultSnapshot(); // L1-CB 合位
        var ticket = TicketWith(new TicketStep
        {
            Kind = StepKind.Check,
            Title = "检查101断路器确在分闸位置",
            Assertions = { new StateAssertion("L1-CB", SwitchPosition.Open) }
        });

        var issues = _validator.Validate(ticket, SampleFixture.Station, snapshot);

        Assert.Contains(issues, i => i.Code == TicketValidator.CodeCheckMismatch);
    }

    [Fact]
    public void GeneratedTickets_PassValidator_WithNoErrors()
    {
        foreach (var id in SampleFixture.Catalog.Document.Scenarios.Select(s => s.Id))
        {
            var sc = SampleFixture.Scenario(id);
            var ticket = new TicketGenerationService().Generate(
                SampleFixture.Station, SampleFixture.Snapshot(sc), SampleFixture.Request(sc));
            var issues = _validator.Validate(ticket, SampleFixture.Station, SampleFixture.Snapshot(sc));
            Assert.DoesNotContain(issues, i => i.Severity == "Error");
        }
    }
}
