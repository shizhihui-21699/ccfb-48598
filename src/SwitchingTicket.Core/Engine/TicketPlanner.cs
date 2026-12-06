using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Engine;

/// <summary>
/// 操作票生成服务的核心规划器。
/// 输入站拓扑 + 当前位置快照 + 目标方式，输出满足全部防误顺序的操作票。
///
/// 顺序规则（电力安全工作规程 / 倒闸操作惯例）：
/// * 停电：断路器 → 负荷侧（线路/主变侧）刀闸 → 母线侧刀闸 → 逐点验电 → 合接地刀闸；
/// * 送电：合接地刀闸全部拉开 → 母线侧刀闸 → 负荷侧刀闸 → 断路器（逆序）；
/// * 双母线倒母线：确认/合上母联断路器 → 取下母联操作电源熔断器 →
///   各间隔“先合目标母线侧刀闸、后拉原母线侧刀闸”（等电位先合后拉）→ 装回熔断器；
/// * 多间隔合并票：按操作层级切片调度，同层设备批量操作、层末一条汇总检查，
///   每个间隔内部的先后约束仍严格成立；验电逐点单列，不合并。
/// </summary>
public sealed class TicketPlanner
{
    private readonly TicketValidator _validator = new();

    public OperationTicket Plan(
        StationDefinition station,
        StationSnapshot snapshot,
        TicketRequest request,
        string? ticketId = null)
    {
        var topo = new Topology(station);
        var policy = request.Policy ?? StepPolicy.Standard;
        var sb = new StepBuilder();
        var planned = new Dictionary<string, SwitchPosition>(snapshot.Positions);
        var expectedFinal = new Dictionary<string, SwitchPosition>();
        var notes = new List<string>();

        var task = !string.IsNullOrWhiteSpace(request.Task)
            ? request.Task!
            : DeriveTask(station, topo, snapshot, request);

        if (policy.EmitOpeningCheck)
            sb.Prepare(StepText.OpeningCheck(task));

        // ---- 分类间隔任务 ----
        var transfers = new List<TransferJob>();
        var transitions = new List<BayTransitionJob>();
        foreach (var target in request.Bays)
        {
            var bay = station.FindBay(target.BayId)
                ?? throw new InvalidOperationException($"请求引用了不存在的间隔：{target.BayId}");
            var modeNow = BayStateInference.Infer(topo, bay, snapshot.Positions);
            var activeBus = BayStateInference.ActiveBusId(topo, bay, snapshot.Positions);

            if (target.TargetMode == BayMode.Running && !string.IsNullOrEmpty(target.TargetBusId)
                && modeNow == BayMode.Running && activeBus != target.TargetBusId)
            {
                var sourceBus = activeBus!;
                var sourceDs = topo.BusDisconnector(bay.Id, sourceBus)
                    ?? throw new InvalidOperationException($"间隔 {bay.Id} 缺少母线 {sourceBus} 侧刀闸");
                var targetDs = topo.BusDisconnector(bay.Id, target.TargetBusId)
                    ?? throw new InvalidOperationException($"间隔 {bay.Id} 缺少母线 {target.TargetBusId} 侧刀闸");
                transfers.Add(new TransferJob(target, bay, modeNow, sourceBus, target.TargetBusId, sourceDs, targetDs));
            }
            else
            {
                transitions.Add(new BayTransitionJob(target, bay, modeNow, activeBus ?? bay.PrimaryBusId));
            }
        }

        // ---- 阶段一：双母线倒母线（共享母联准备，多间隔只做一次）----
        if (transfers.Count > 0)
            BuildTransferPhase(station, topo, sb, planned, expectedFinal, snapshot, policy, transfers, notes);

        // ---- 阶段二/三：间隔停送电（按策略选择逐间隔链或分层切片）----
        var rank = (BayMode m) => (int)m; // Running=0 < Hot=1 < Cold=2 < Maintenance=3
        var outages = transitions
            .Where(j => rank(j.Target.TargetMode) > rank(j.ModeNow))
            .ToList();
        var restores = transitions
            .Where(j => rank(j.Target.TargetMode) < rank(j.ModeNow))
            .ToList();
        var noOps = transitions
            .Where(j => rank(j.Target.TargetMode) == rank(j.ModeNow))
            .ToList();

        if (policy.Granularity == CheckGranularity.PerDevice)
        {
            foreach (var j in outages) BuildOutageChainStandard(topo, sb, planned, expectedFinal, j);
            foreach (var j in restores) BuildRestoreChainStandard(topo, sb, planned, expectedFinal, j);
            foreach (var j in noOps) RecordDesired(topo, expectedFinal, j);
        }
        else
        {
            BuildOutageSliced(topo, sb, planned, expectedFinal, outages);
            BuildRestoreSliced(topo, sb, planned, expectedFinal, restores);
            foreach (var j in noOps) RecordDesired(topo, expectedFinal, j);
        }

        // ---- 阶段四：母线转检修（隔离 + 验电 + 母线接地刀闸）----
        foreach (var busTarget in request.Buses)
        {
            if (busTarget.Target == BusTargetMode.MaintenanceGrounded)
                BuildBusMaintenance(station, topo, sb, planned, expectedFinal, busTarget.BusId, policy);
        }

        // ---- 收尾 ----
        if (policy.EmitFinalVerification && expectedFinal.Count > 0)
        {
            sb.Check(StepText.FinalCheck(task),
                expectedFinal.Select(kv => new StateAssertion(kv.Key, kv.Value)).ToList(),
                tags: "final-verification");
        }
        if (policy.EmitClosingReport)
            sb.Notice(StepText.ClosingReport);

        sb.Renumber();

        var ticket = new OperationTicket
        {
            Id = ticketId ?? $"TKT-{station.Id}-{DateTimeOffset.Now:yyyyMMddHHmmss}",
            StationId = station.Id,
            StationName = station.Name,
            Task = task,
            CommandNo = request.CommandNo,
            PolicyName = policy.Granularity.ToString(),
            Steps = sb.Steps.ToList(),
            ExpectedFinalPositions = expectedFinal,
            Notes = notes
        };

        ticket.Issues.AddRange(_validator.Validate(ticket, station, snapshot));
        ticket.Stats = ComputeStats(ticket);

        if (request.ComputeBaseline && request.Bays.Count > 1)
        {
            var separate = BaselineComparison.ComputeSeparateTicketsTotalSteps(station, snapshot, request);
            ticket.Stats.SeparateTicketsTotalSteps = separate;
            ticket.Stats.SavedSteps = separate - ticket.Stats.TotalSteps;
        }

        return ticket;
    }

    // ======================================================================
    // 倒母线
    // ======================================================================

    private static void BuildTransferPhase(
        StationDefinition station, Topology topo, StepBuilder sb,
        Dictionary<string, SwitchPosition> planned,
        Dictionary<string, SwitchPosition> expectedFinal,
        StationSnapshot snapshot,
        StepPolicy policy, List<TransferJob> transfers, List<string> notes)
    {
        var (couplerBay, coupler) = topo.BusCoupler();
        if (coupler is null)
            throw new InvalidOperationException("双母线倒母线需要母联间隔（BayKind=BusCoupler）及其断路器");

        // 倒母线后各间隔终态：运行于目标母线（断路器、负荷侧刀闸仍合，目标母线侧刀闸合、原母线侧刀闸分）。
        foreach (var j in transfers)
            RecordMap(expectedFinal, DesiredPositions(topo, j.Bay, BayMode.Running, j.TargetBusId));
        expectedFinal[coupler.Id] = SwitchPosition.Closed;
        foreach (var d in topo.DevicesInBay(couplerBay!.Id).Where(d => d.IsDisconnector))
            expectedFinal[d.Id] = SwitchPosition.Closed;

        // 1) 确认母联断路器在合闸位置（两母线等电位并列的前提）；不在则先合上。
        if (planned.GetValueOrDefault(coupler.Id) != SwitchPosition.Closed)
        {
            EmitStandardOp(sb, coupler, DeviceAction.Close, planned, "transfer-prologue");
        }
        else
        {
            sb.PositionCheck(coupler, SwitchPosition.Closed, "transfer-prologue");
        }

        // 2) 取下母联操作电源熔断器，防止倒闸过程中母联跳闸破坏等电位。
        bool alreadyRemoved = snapshot.ControlPowerRemoved.Contains(coupler.Id);
        if (alreadyRemoved)
        {
            sb.Check($"检查{coupler.Name}操作电源熔断器确已取下（倒母线等电位期间保持）",
                null, null, "transfer-prologue", "fuse-removed");
        }
        else
        {
            sb.Fuse(coupler, FuseAction.Remove, "transfer-prologue");
        }

        notes.Add("倒母线期间母联断路器保持合闸且其操作电源被取下，保证两段母线等电位；" +
                  "各母线侧刀闸按“先合后拉”操作，属等电位操作，不带负荷拉合。");

        // 3) 各间隔刀闸先合后拉。
        if (policy.Granularity == CheckGranularity.PerDevice)
        {
            foreach (var j in transfers)
            {
                EmitStandardOp(sb, j.TargetDs, DeviceAction.Close, planned, "transfer-ds");
                EmitStandardOp(sb, j.SourceDs, DeviceAction.Open, planned, "transfer-ds");
            }
        }
        else
        {
            var targetDs = transfers.Select(j => j.TargetDs).ToList();
            var sourceDs = transfers.Select(j => j.SourceDs).ToList();
            foreach (var d in targetDs)
                sb.Operate(d, DeviceAction.Close, "transfer-ds");
            sb.AggregateCheck(targetDs, SwitchPosition.Closed, "transfer-gate");
            foreach (var d in sourceDs)
                sb.Operate(d, DeviceAction.Open, "transfer-ds");
            sb.AggregateCheck(sourceDs, SwitchPosition.Open, "transfer-gate");
        }

        // 4) 收尾：核对母联断路器及两侧刀闸位置，装回操作电源熔断器。
        var couplerDs = topo.DevicesInBay(couplerBay!.Id)
            .Where(d => d.IsDisconnector).ToList();
        sb.PositionCheck(coupler, SwitchPosition.Closed, "transfer-epilogue");
        sb.AggregateCheck(couplerDs, SwitchPosition.Closed, "transfer-epilogue");

        if (!alreadyRemoved)
            sb.Fuse(coupler, FuseAction.Restore, "transfer-epilogue");
    }

    // ======================================================================
    // 停电链（逐间隔、逐设备检查的标准策略）
    // ======================================================================

    private static void BuildOutageChainStandard(
        Topology topo, StepBuilder sb,
        Dictionary<string, SwitchPosition> planned,
        Dictionary<string, SwitchPosition> expectedFinal,
        BayTransitionJob job)
    {
        var desired = DesiredPositions(topo, job.Bay, job.Target.TargetMode, job.EffectiveBusId);
        RecordMap(expectedFinal, desired);

        var breaker = topo.PrimaryBreaker(job.Bay.Id);
        if (breaker is not null && desired[breaker.Id] == SwitchPosition.Open
            && planned.GetValueOrDefault(breaker.Id) == SwitchPosition.Closed)
        {
            EmitStandardOp(sb, breaker, DeviceAction.Open, planned, "outage");
        }

        var loadDs = topo.LoadDisconnector(job.Bay.Id);
        if (loadDs is not null && desired[loadDs.Id] == SwitchPosition.Open
            && planned.GetValueOrDefault(loadDs.Id) == SwitchPosition.Closed)
        {
            EmitStandardOp(sb, loadDs, DeviceAction.Open, planned, "outage");
        }

        foreach (var busDs in BusDisconnectorsOrdered(topo, job.Bay.Id))
        {
            if (desired[busDs.Id] == SwitchPosition.Open
                && planned.GetValueOrDefault(busDs.Id) == SwitchPosition.Closed)
            {
                EmitStandardOp(sb, busDs, DeviceAction.Open, planned, "outage");
            }
        }

        foreach (var es in topo.GroundSwitches(job.Bay.Id).Where(g => g.IncludeInBayMaintenance))
        {
            if (job.Target.TargetMode == BayMode.Maintenance
                && planned.GetValueOrDefault(es.Id) == SwitchPosition.Open)
            {
                EmitGroundCloseStandard(sb, topo, es, planned);
            }
        }
    }

    // ======================================================================
    // 送电链（逐间隔、逐设备检查的标准策略，顺序为停电逆序）
    // ======================================================================

    private static void BuildRestoreChainStandard(
        Topology topo, StepBuilder sb,
        Dictionary<string, SwitchPosition> planned,
        Dictionary<string, SwitchPosition> expectedFinal,
        BayTransitionJob job)
    {
        var effectiveBus = job.Target.TargetBusId ?? job.EffectiveBusId;
        var desired = DesiredPositions(topo, job.Bay, job.Target.TargetMode, effectiveBus);
        RecordMap(expectedFinal, desired);

        // R0 先拉开所有合着的接地刀闸（送电前必须拆除接地措施）。
        foreach (var es in topo.GroundSwitches(job.Bay.Id).Where(g => g.IncludeInBayMaintenance))
        {
            if (desired[es.Id] == SwitchPosition.Open
                && planned.GetValueOrDefault(es.Id) == SwitchPosition.Closed)
            {
                EmitStandardOp(sb, es, DeviceAction.Open, planned, "restore-ground");
            }
        }

        // R1 合母线侧刀闸（先合）。
        foreach (var busDs in BusDisconnectorsOrdered(topo, job.Bay.Id))
        {
            if (desired[busDs.Id] == SwitchPosition.Closed
                && planned.GetValueOrDefault(busDs.Id) == SwitchPosition.Open)
            {
                EmitStandardOp(sb, busDs, DeviceAction.Close, planned, "restore");
            }
        }

        // R2 合负荷侧刀闸（后合）。
        var loadDs = topo.LoadDisconnector(job.Bay.Id);
        if (loadDs is not null && desired[loadDs.Id] == SwitchPosition.Closed
            && planned.GetValueOrDefault(loadDs.Id) == SwitchPosition.Open)
        {
            EmitStandardOp(sb, loadDs, DeviceAction.Close, planned, "restore");
        }

        // R3 最后合断路器。
        var breaker = topo.PrimaryBreaker(job.Bay.Id);
        if (breaker is not null && desired[breaker.Id] == SwitchPosition.Closed
            && planned.GetValueOrDefault(breaker.Id) == SwitchPosition.Open)
        {
            EmitStandardOp(sb, breaker, DeviceAction.Close, planned, "restore");
        }
    }

    // ======================================================================
    // 多间隔分层切片（紧凑策略：同层批量操作 + 层末汇总检查，步数最少）
    // ======================================================================

    private static void BuildOutageSliced(
        Topology topo, StepBuilder sb,
        Dictionary<string, SwitchPosition> planned,
        Dictionary<string, SwitchPosition> expectedFinal,
        List<BayTransitionJob> jobs)
    {
        if (jobs.Count == 0) return;

        var cbOps = new List<Device>();
        var loadOps = new List<Device>();
        var busOps = new List<Device>();
        var groundCloses = new List<Device>();

        foreach (var job in jobs)
        {
            var desired = DesiredPositions(topo, job.Bay, job.Target.TargetMode, job.EffectiveBusId);
            RecordMap(expectedFinal, desired);

            var breaker = topo.PrimaryBreaker(job.Bay.Id);
            if (breaker is not null && desired[breaker.Id] == SwitchPosition.Open
                && planned.GetValueOrDefault(breaker.Id) == SwitchPosition.Closed)
                cbOps.Add(breaker);

            var loadDs = topo.LoadDisconnector(job.Bay.Id);
            if (loadDs is not null && desired[loadDs.Id] == SwitchPosition.Open
                && planned.GetValueOrDefault(loadDs.Id) == SwitchPosition.Closed)
                loadOps.Add(loadDs);

            foreach (var busDs in BusDisconnectorsOrdered(topo, job.Bay.Id))
            {
                if (desired[busDs.Id] == SwitchPosition.Open
                    && planned.GetValueOrDefault(busDs.Id) == SwitchPosition.Closed)
                    busOps.Add(busDs);
            }

            if (job.Target.TargetMode == BayMode.Maintenance)
            {
                foreach (var es in topo.GroundSwitches(job.Bay.Id).Where(g => g.IncludeInBayMaintenance))
                {
                    if (planned.GetValueOrDefault(es.Id) == SwitchPosition.Open)
                        groundCloses.Add(es);
                }
            }
        }

        EmitSlice(sb, planned, cbOps, DeviceAction.Open);
        EmitSlice(sb, planned, loadOps, DeviceAction.Open);
        EmitSlice(sb, planned, busOps, DeviceAction.Open);

        // 验电逐点单列（安全闸门不可汇总），随后逐相合接地刀闸。
        foreach (var es in groundCloses)
            EmitGroundCloseCompact(sb, topo, es, planned);
        if (groundCloses.Count > 0)
            sb.AggregateCheck(groundCloses, SwitchPosition.Closed, "ground-gate");
    }

    private static void BuildRestoreSliced(
        Topology topo, StepBuilder sb,
        Dictionary<string, SwitchPosition> planned,
        Dictionary<string, SwitchPosition> expectedFinal,
        List<BayTransitionJob> jobs)
    {
        if (jobs.Count == 0) return;

        var groundOpens = new List<Device>();
        var busCloses = new List<Device>();
        var loadCloses = new List<Device>();
        var cbCloses = new List<Device>();

        foreach (var job in jobs)
        {
            var effectiveBus = job.Target.TargetBusId ?? job.EffectiveBusId;
            var desired = DesiredPositions(topo, job.Bay, job.Target.TargetMode, effectiveBus);
            RecordMap(expectedFinal, desired);

            foreach (var es in topo.GroundSwitches(job.Bay.Id).Where(g => g.IncludeInBayMaintenance))
            {
                if (desired[es.Id] == SwitchPosition.Open
                    && planned.GetValueOrDefault(es.Id) == SwitchPosition.Closed)
                    groundOpens.Add(es);
            }
            foreach (var busDs in BusDisconnectorsOrdered(topo, job.Bay.Id))
            {
                if (desired[busDs.Id] == SwitchPosition.Closed
                    && planned.GetValueOrDefault(busDs.Id) == SwitchPosition.Open)
                    busCloses.Add(busDs);
            }
            var loadDs = topo.LoadDisconnector(job.Bay.Id);
            if (loadDs is not null && desired[loadDs.Id] == SwitchPosition.Closed
                && planned.GetValueOrDefault(loadDs.Id) == SwitchPosition.Open)
                loadCloses.Add(loadDs);
            var breaker = topo.PrimaryBreaker(job.Bay.Id);
            if (breaker is not null && desired[breaker.Id] == SwitchPosition.Closed
                && planned.GetValueOrDefault(breaker.Id) == SwitchPosition.Open)
                cbCloses.Add(breaker);
        }

        EmitSlice(sb, planned, groundOpens, DeviceAction.Open);
        EmitSlice(sb, planned, busCloses, DeviceAction.Close);
        EmitSlice(sb, planned, loadCloses, DeviceAction.Close);
        EmitSlice(sb, planned, cbCloses, DeviceAction.Close);
    }

    // ======================================================================
    // 母线转检修
    // ======================================================================

    private static void BuildBusMaintenance(
        StationDefinition station, Topology topo, StepBuilder sb,
        Dictionary<string, SwitchPosition> planned,
        Dictionary<string, SwitchPosition> expectedFinal,
        string busId, StepPolicy policy)
    {
        var busNode = station.FindNode(busId)
            ?? throw new InvalidOperationException($"请求引用了不存在的母线节点：{busId}");
        var (couplerBay, coupler) = topo.BusCoupler();
        if (coupler is null || couplerBay is null)
            throw new InvalidOperationException("母线转检修需要母联间隔");

        // 母联断路器应为合位（倒母线结束后的正常并列态）；若不在合位先合上。
        if (planned.GetValueOrDefault(coupler.Id) != SwitchPosition.Closed)
            EmitStandardOp(sb, coupler, DeviceAction.Close, planned, "bus-maintenance");

        // 拉开母联断路器（EmitStandardOp 自带操作前位置核对与操作后确认），
        // 再拉开该母线侧母联刀闸（断路器→母线侧刀闸）。
        EmitStandardOp(sb, coupler, DeviceAction.Open, planned, "bus-maintenance");
        expectedFinal[coupler.Id] = SwitchPosition.Open;

        var couplerBusDs = topo.CouplerBusDisconnector(busId);
        if (couplerBusDs is not null && planned.GetValueOrDefault(couplerBusDs.Id) == SwitchPosition.Closed)
        {
            EmitStandardOp(sb, couplerBusDs, DeviceAction.Open, planned, "bus-maintenance");
            expectedFinal[couplerBusDs.Id] = SwitchPosition.Open;
        }

        // 拉开该母线上的 PT/避雷器刀闸（安规允许隔离开关直接拉合空载 PT）。
        foreach (var ptDs in topo.NoLoadDisconnectorsOnBus(busId))
        {
            if (planned.GetValueOrDefault(ptDs.Id) == SwitchPosition.Closed)
            {
                EmitStandardOp(sb, ptDs, DeviceAction.Open, planned, "bus-maintenance", "no-load-ds");
                expectedFinal[ptDs.Id] = SwitchPosition.Open;
            }
        }

        // 母线验电（逐点），然后合母线接地刀闸。
        sb.VoltageTest(busNode, "bus-ground-gate");
        var busEs = topo.BusGroundSwitch(busId);
        if (busEs is not null)
        {
            sb.Operate(busEs, DeviceAction.Close, "bus-ground");
            planned[busEs.Id] = SwitchPosition.Closed;
            if (policy.Granularity == CheckGranularity.PerDevice)
                sb.PositionCheck(busEs, SwitchPosition.Closed, "bus-ground");
            else
                sb.Check(StepText.PositionCheck(busEs, SwitchPosition.Closed),
                    new[] { new StateAssertion(busEs.Id, SwitchPosition.Closed) }, tags: "bus-ground");
            expectedFinal[busEs.Id] = SwitchPosition.Closed;
        }
    }

    // ======================================================================
    // 通用辅助
    // ======================================================================

    /// <summary>标准策略的“操作前位置核对 → 操作 → 操作后位置确认”三连步。</summary>
    private static void EmitStandardOp(
        StepBuilder sb, Device device, DeviceAction action,
        Dictionary<string, SwitchPosition> planned, params string[] tags)
    {
        var pre = planned.GetValueOrDefault(device.Id);
        sb.PositionCheck(device, pre, "pre-op");
        sb.Operate(device, action, tags);
        var target = action == DeviceAction.Close ? SwitchPosition.Closed : SwitchPosition.Open;
        planned[device.Id] = target;
        sb.PositionCheck(device, target, "post-op");
    }

    /// <summary>标准策略下的接地刀闸合闸：位置核对 → 验电 → 合闸 → 位置确认。</summary>
    private static void EmitGroundCloseStandard(
        StepBuilder sb, Topology topo, Device es, Dictionary<string, SwitchPosition> planned)
    {
        sb.PositionCheck(es, SwitchPosition.Open, "ground-pre");
        var node = GroundNode(topo.Station, es);
        sb.VoltageTest(node, "ground-gate");
        sb.Operate(es, DeviceAction.Close, "ground");
        planned[es.Id] = SwitchPosition.Closed;
        sb.PositionCheck(es, SwitchPosition.Closed, "ground-post");
    }

    /// <summary>紧凑策略下的接地合闸：验电（逐点）→ 合闸；位置由层末汇总检查覆盖。</summary>
    private static void EmitGroundCloseCompact(
        StepBuilder sb, Topology topo, Device es, Dictionary<string, SwitchPosition> planned)
    {
        var node = GroundNode(topo.Station, es);
        sb.VoltageTest(node, "ground-gate");
        sb.Operate(es, DeviceAction.Close, "ground");
        planned[es.Id] = SwitchPosition.Closed;
    }

    private static NodeInfo GroundNode(StationDefinition station, Device es)
    {
        var nodeId = es.GroundedNodeId ?? es.NodeA;
        return station.FindNode(nodeId) ?? new NodeInfo { Id = nodeId, Name = nodeId };
    }

    /// <summary>紧凑切片：同层设备逐个操作（每设备仍是独立票步），层末一条汇总检查。</summary>
    private static void EmitSlice(
        StepBuilder sb, Dictionary<string, SwitchPosition> planned,
        List<Device> devices, DeviceAction action)
    {
        if (devices.Count == 0) return;
        var target = action == DeviceAction.Close ? SwitchPosition.Closed : SwitchPosition.Open;
        foreach (var d in devices)
        {
            sb.Operate(d, action);
            planned[d.Id] = target;
        }
        sb.AggregateCheck(devices, target, "gate");
    }

    private static IEnumerable<Device> BusDisconnectorsOrdered(Topology topo, string bayId)
        => topo.DevicesInBay(bayId)
            .Where(d => d.IsDisconnector && d.Role is DisconnectorRole.BusI or DisconnectorRole.BusII)
            .OrderBy(d => d.Role); // BusI 先于 BusII（仅在异常双合场景下决定次序）

    /// <summary>推导间隔目标方式下各设备的应有位置。</summary>
    private static Dictionary<string, SwitchPosition> DesiredPositions(
        Topology topo, Bay bay, BayMode mode, string? effectiveBusId)
    {
        var map = new Dictionary<string, SwitchPosition>();
        var devices = topo.DevicesInBay(bay.Id);
        var breaker = devices.FirstOrDefault(d => d.IsBreaker);
        if (breaker is not null)
            map[breaker.Id] = mode == BayMode.Running ? SwitchPosition.Closed : SwitchPosition.Open;

        var loadDs = devices.FirstOrDefault(d => d.IsDisconnector && d.Role == DisconnectorRole.Load);
        if (loadDs is not null)
            map[loadDs.Id] = mode is BayMode.Running or BayMode.HotStandby
                ? SwitchPosition.Closed : SwitchPosition.Open;

        foreach (var busDs in devices.Where(d => d.IsDisconnector
                     && d.Role is DisconnectorRole.BusI or DisconnectorRole.BusII))
        {
            bool closed = mode is BayMode.Running or BayMode.HotStandby
                           && busDs.BusId == effectiveBusId;
            map[busDs.Id] = closed ? SwitchPosition.Closed : SwitchPosition.Open;
        }

        foreach (var es in devices.Where(d => d.IsGroundSwitch && d.IncludeInBayMaintenance))
            map[es.Id] = mode == BayMode.Maintenance ? SwitchPosition.Closed : SwitchPosition.Open;

        return map;
    }

    private static void RecordMap(Dictionary<string, SwitchPosition> target,
        IReadOnlyDictionary<string, SwitchPosition> map)
    {
        foreach (var kv in map) target[kv.Key] = kv.Value;
    }

    private static void RecordDesired(Topology topo, Dictionary<string, SwitchPosition> expectedFinal,
        BayTransitionJob job)
    {
        RecordMap(expectedFinal, DesiredPositions(topo, job.Bay, job.Target.TargetMode, job.EffectiveBusId));
    }

    private static TicketStats ComputeStats(OperationTicket ticket)
    {
        var steps = ticket.Steps;
        var operated = steps.Where(s => s.Kind == StepKind.OperateDevice && s.DeviceId is not null)
            .Select(s => s.DeviceId!).Distinct().Count();
        return new TicketStats
        {
            TotalSteps = steps.Count,
            DeviceOperationSteps = steps.Count(s => s.Kind == StepKind.OperateDevice),
            FuseSteps = steps.Count(s => s.Kind == StepKind.FuseOperation),
            CheckSteps = steps.Count(s => s.Kind == StepKind.Check),
            VoltageTestSteps = steps.Count(s => s.Kind == StepKind.VoltageTest),
            PrepareOrNoticeSteps = steps.Count(s => s.Kind is StepKind.Prepare or StepKind.Notice),
            DistinctOperatedDevices = operated
        };
    }

    private static string DeriveTask(StationDefinition station, Topology topo,
        StationSnapshot snapshot, TicketRequest request)
    {
        if (request.Bays.Count == 1)
        {
            var t = request.Bays[0];
            var bay = station.FindBay(t.BayId);
            if (bay is not null)
            {
                var breaker = topo.PrimaryBreaker(bay.Id);
                var subject = breaker is not null ? breaker.Name.Replace("断路器", "") : bay.Name;
                var now = BayStateInference.Infer(topo, bay, snapshot.Positions);
                if (t.TargetMode == BayMode.Running && !string.IsNullOrEmpty(t.TargetBusId))
                {
                    var targetBus = station.FindNode(t.TargetBusId);
                    return $"{subject}间隔倒至{targetBus?.Name ?? t.TargetBusId}运行";
                }
                return $"{subject}间隔由{ModeWord(now)}转{ModeWord(t.TargetMode)}";
            }
        }
        return $"{station.Name}倒闸操作（{request.Bays.Count}个间隔、{request.Buses.Count}段母线）";
    }

    public static string ModeWord(BayMode mode) => mode switch
    {
        BayMode.Running => "运行",
        BayMode.HotStandby => "热备用",
        BayMode.ColdStandby => "冷备用",
        BayMode.Maintenance => "检修",
        _ => mode.ToString()
    };

    // ---- 任务中间类型 ----
    private sealed record TransferJob(
        BayTarget Target, Bay Bay, BayMode ModeNow,
        string SourceBusId, string TargetBusId, Device SourceDs, Device TargetDs);

    private sealed record BayTransitionJob(
        BayTarget Target, Bay Bay, BayMode ModeNow, string? EffectiveBusId);
}
