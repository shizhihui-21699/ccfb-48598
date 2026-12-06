using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Engine;

/// <summary>
/// 操作票校验器：按步骤顺序回放设备位置，独立于规划器检查防误规则：
/// <list type="bullet">
/// <item>合接地刀闸前，同一节点必须有“验明无电”步骤（逐点验电闸门）；</item>
/// <item>拉合隔离开关时，其间隔断路器必须已分闸，或处于双母线倒母线等电位旁路状态；</item>
/// <item>倒母线的刀闸操作必须在母联操作电源取下之后、装回之前；</item>
/// <item>禁止向仍有合位接地刀闸的回路合闸（带接地线/接地刀闸送电）；</item>
/// <item>检查步携带的状态断言必须与回放位置一致；票末终态必须与请求目标一致。</item>
/// </list>
/// </summary>
public sealed class TicketValidator
{
    public const string CodeEsWithoutVoltageTest = "ES_CLOSE_WITHOUT_VOLTAGE_TEST";
    public const string CodeDisconnectorLoad = "DISCONNECTOR_LOAD_OPERATION";
    public const string CodeTransferFuse = "TRANSFER_WITHOUT_CONTROL_POWER_REMOVED";
    public const string CodeCloseOntoGround = "CLOSE_ONTO_GROUND";
    public const string CodeCheckMismatch = "CHECK_ASSERTION_MISMATCH";
    public const string CodeFinalMismatch = "FINAL_STATE_MISMATCH";
    public const string CodeUnknownDevice = "UNKNOWN_DEVICE";

    public List<ValidationIssue> Validate(
        OperationTicket ticket,
        StationDefinition station,
        StationSnapshot snapshot)
    {
        var issues = new List<ValidationIssue>();
        var topo = new Topology(station);
        var positions = snapshot.Positions.ToDictionary(kv => kv.Key, kv => kv.Value);
        var fuseRemoved = new HashSet<string>(snapshot.ControlPowerRemoved);
        var verifiedDeadNodes = new HashSet<string>(StringComparer.Ordinal);

        var steps = ticket.Steps.OrderBy(s => s.Order).ToList();
        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case StepKind.Check:
                    EvaluateCheck(step, positions, issues);
                    break;

                case StepKind.VoltageTest:
                    if (!string.IsNullOrEmpty(step.NodeId))
                        verifiedDeadNodes.Add(step.NodeId);
                    break;

                case StepKind.FuseOperation:
                    ApplyFuse(step, topo, fuseRemoved, issues);
                    break;

                case StepKind.OperateDevice:
                    EvaluateOperate(step, topo, positions, fuseRemoved, verifiedDeadNodes, issues);
                    break;

                case StepKind.Prepare:
                case StepKind.Notice:
                default:
                    break;
            }
        }

        // 票末终态核对
        foreach (var (deviceId, expected) in ticket.ExpectedFinalPositions)
        {
            var actual = positions.GetValueOrDefault(deviceId);
            if (actual != expected)
            {
                issues.Add(ValidationIssue.Error(CodeFinalMismatch,
                    $"票末设备 {deviceId} 位置为 {PositionWord(actual)}，目标要求 {PositionWord(expected)}",
                    ticket.Steps.Count));
            }
        }

        return issues;
    }

    private static void EvaluateCheck(TicketStep step,
        Dictionary<string, SwitchPosition> positions, List<ValidationIssue> issues)
    {
        foreach (var a in step.Assertions)
        {
            var actual = positions.GetValueOrDefault(a.DeviceId);
            if (actual != a.Expected)
            {
                issues.Add(ValidationIssue.Error(CodeCheckMismatch,
                    $"第{step.Order}步检查断言 {a.DeviceId} 应为 {PositionWord(a.Expected)}，" +
                    $"回放实际为 {PositionWord(actual)}：{step.Title}", step.Order));
            }
        }
    }

    private static void ApplyFuse(TicketStep step, Topology topo,
        HashSet<string> fuseRemoved, List<ValidationIssue> issues)
    {
        if (string.IsNullOrEmpty(step.DeviceId) || topo.Device(step.DeviceId) is not { } breaker)
        {
            issues.Add(ValidationIssue.Error(CodeUnknownDevice,
                $"第{step.Order}步熔断器操作缺少有效设备关联：{step.Title}", step.Order));
            return;
        }
        if (step.FuseAction == FuseAction.Remove) fuseRemoved.Add(breaker.Id);
        else fuseRemoved.Remove(breaker.Id);
    }

    private static void EvaluateOperate(
        TicketStep step,
        Topology topo,
        Dictionary<string, SwitchPosition> positions,
        HashSet<string> fuseRemoved,
        HashSet<string> verifiedDeadNodes,
        List<ValidationIssue> issues)
    {
        if (string.IsNullOrEmpty(step.DeviceId) || topo.Device(step.DeviceId) is not { } device)
        {
            issues.Add(ValidationIssue.Error(CodeUnknownDevice,
                $"第{step.Order}步操作的设备不存在：{step.DeviceId}（{step.Title}）", step.Order));
            return;
        }
        if (step.Action is not { } action)
        {
            issues.Add(ValidationIssue.Error(CodeUnknownDevice,
                $"第{step.Order}步操作缺少动作方向：{step.Title}", step.Order));
            return;
        }

        var target = action == DeviceAction.Close ? SwitchPosition.Closed : SwitchPosition.Open;

        if (device.Kind == DeviceKind.GroundingSwitch)
        {
            if (target == SwitchPosition.Closed)
            {
                var guardNode = device.GroundedNodeId ?? device.NodeA;
                if (!verifiedDeadNodes.Contains(guardNode))
                {
                    issues.Add(ValidationIssue.Error(CodeEsWithoutVoltageTest,
                        $"合接地刀闸“{device.Name}”前未在 {guardNode} 处执行验明无电步骤：{step.Title}",
                        step.Order));
                }
            }
            positions[device.Id] = target;
            return;
        }

        if (device.Kind == DeviceKind.Disconnector)
        {
            EvaluateDisconnector(step, device, topo, positions, fuseRemoved, issues);
        }

        // 先应用动作，再做“合闸到接地回路”的短路检测（针对断路器/刀闸合闸）。
        positions[device.Id] = target;
        if (target == SwitchPosition.Closed && device.Kind != DeviceKind.GroundingSwitch)
        {
            DetectCloseOntoGround(step, device, topo, positions, issues);
        }
    }

    /// <summary>刀闸操作的核心防误判据。</summary>
    private static void EvaluateDisconnector(
        TicketStep step, Device device, Topology topo,
        Dictionary<string, SwitchPosition> positions,
        HashSet<string> fuseRemoved, List<ValidationIssue> issues)
    {
        if (device.NoLoadOperationAllowed)
        {
            // PT/避雷器刀闸：安规允许直接拉合空载互感器。
            return;
        }

        var bayId = device.BayId;
        var breaker = bayId is null ? null : topo.PrimaryBreaker(bayId);
        var breakerOpen = breaker is not null
                          && positions.GetValueOrDefault(breaker.Id) == SwitchPosition.Open;

        var equipotential = topo.HasEquipotentialBypass(device, positions);

        if (!breakerOpen && !equipotential)
        {
            issues.Add(ValidationIssue.Error(CodeDisconnectorLoad,
                $"带负荷拉合隔离开关嫌疑：第{step.Order}步“{step.Title}”时，" +
                $"间隔断路器 {(breaker is null ? "缺失" : $"{breaker.Name} 确在合闸位置")}，" +
                $"且刀闸两侧无等电位旁路通路。停电必须先拉断路器，送电必须最后合断路器。",
                step.Order));
            return;
        }

        // 双母线倒母线的母线侧刀闸操作：母联操作电源必须已取下。
        if (step.HasTag("transfer-ds") && breaker is not null)
        {
            var (_, coupler) = topo.BusCoupler();
            var couplerId = coupler?.Id ?? breaker.Id;
            if (!fuseRemoved.Contains(couplerId))
            {
                issues.Add(ValidationIssue.Error(CodeTransferFuse,
                    $"倒母线刀闸操作“{step.Title}”前未取下母联断路器操作电源熔断器，" +
                    "倒母线全过程母联不得跳闸失去等电位并列。", step.Order));
            }
        }
    }

    /// <summary>合闸后若新接通的连通分量内存在合位接地刀闸，判定为带接地合闸。</summary>
    private static void DetectCloseOntoGround(
        TicketStep step, Device operated, Topology topo,
        Dictionary<string, SwitchPosition> positions, List<ValidationIssue> issues)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { operated.NodeA, operated.NodeB };
        var queue = new Queue<string>();
        queue.Enqueue(operated.NodeA);
        queue.Enqueue(operated.NodeB);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var d in topo.Station.Devices)
            {
                if (d.Id == operated.Id) continue;
                if (positions.GetValueOrDefault(d.Id) != SwitchPosition.Closed) continue;
                string? next = null;
                if (d.NodeA == node) next = d.NodeB;
                else if (d.NodeB == node) next = d.NodeA;
                if (next is null) continue;

                if (d.Kind == DeviceKind.GroundingSwitch)
                {
                    issues.Add(ValidationIssue.Error(CodeCloseOntoGround,
                        $"第{step.Order}步“{step.Title}”合闸后，回路中存在合位接地刀闸" +
                        $"“{d.Name}”，疑似带接地刀闸/接地线送电，严禁操作。", step.Order));
                    return;
                }
                if (visited.Add(next)) queue.Enqueue(next);
            }
        }
    }

    private static string PositionWord(SwitchPosition p)
        => p == SwitchPosition.Closed ? "合闸" : "分闸";
}
