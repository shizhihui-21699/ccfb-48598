using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Engine;

/// <summary>
/// 操作票生成服务门面：CLI / API / 未来的调度系统集成都通过它调用。
/// 无状态、线程安全（规划器与校验器均为无状态实例）。
/// </summary>
public sealed class TicketGenerationService
{
    private readonly TicketPlanner _planner = new();

    /// <summary>生成操作票并完成规则校验。</summary>
    public OperationTicket Generate(
        StationDefinition station,
        StationSnapshot snapshot,
        TicketRequest request,
        string? ticketId = null)
        => _planner.Plan(station, snapshot, request, ticketId);

    /// <summary>异步版本，便于未来接入持久化/审批流时保持调用形态。</summary>
    public Task<OperationTicket> GenerateAsync(
        StationDefinition station,
        StationSnapshot snapshot,
        TicketRequest request,
        string? ticketId = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Generate(station, snapshot, request, ticketId));
}
