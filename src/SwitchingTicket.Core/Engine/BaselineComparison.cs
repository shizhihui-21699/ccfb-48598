using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Engine;

/// <summary>
/// 步数优化基线：把多间隔请求拆成“每个间隔各开一张标准策略票”，
/// 累加步数，用于与合并票对比（分别开票时票头核对、收尾、汇报、母联准备等都会重复）。
/// </summary>
public static class BaselineComparison
{
    public static int ComputeSeparateTicketsTotalSteps(
        StationDefinition station,
        StationSnapshot snapshot,
        TicketRequest request)
    {
        var planner = new TicketPlanner();
        var total = 0;
        foreach (var bayTarget in request.Bays)
        {
            var single = new TicketRequest
            {
                CommandNo = request.CommandNo,
                Task = null,
                Policy = StepPolicy.Standard,
                Bays = new List<BayTarget> { bayTarget },
                Buses = new List<BusTarget>(),
                ComputeBaseline = false
            };
            var ticket = planner.Plan(station, snapshot, single, $"baseline-{bayTarget.BayId}");
            total += ticket.Stats.TotalSteps;
        }
        return total;
    }
}
