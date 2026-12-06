using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Engine;

/// <summary>
/// 主接线拓扑：以设备为边、节点为顶点的无向图，
/// 提供连通性/等电位分析，是“刀闸能否操作”的物理判据基础。
/// </summary>
public sealed class Topology
{
    public StationDefinition Station { get; }

    private readonly Dictionary<string, Device> _deviceById;
    private readonly Dictionary<string, List<Device>> _devicesByBay;
    private readonly Dictionary<string, List<Device>> _devicesByNode;

    public Topology(StationDefinition station)
    {
        Station = station;
        _deviceById = station.Devices.ToDictionary(d => d.Id);
        _devicesByBay = station.Devices
            .Where(d => d.BayId is not null)
            .GroupBy(d => d.BayId!)
            .ToDictionary(g => g.Key, g => g.ToList());
        _devicesByNode = new Dictionary<string, List<Device>>(StringComparer.Ordinal);
        foreach (var d in station.Devices)
        {
            AddToNode(d.NodeA, d);
            AddToNode(d.NodeB, d);
        }
    }

    private void AddToNode(string node, Device device)
    {
        if (!_devicesByNode.TryGetValue(node, out var list))
        {
            list = new List<Device>();
            _devicesByNode[node] = list;
        }
        list.Add(device);
    }

    public Device? Device(string id) => _deviceById.TryGetValue(id, out var d) ? d : null;

    public IReadOnlyList<Device> DevicesInBay(string bayId)
        => _devicesByBay.TryGetValue(bayId, out var list) ? list : Array.Empty<Device>();

    /// <summary>间隔内的主断路器（线路/主变间隔唯一；母联间隔即母联断路器）。</summary>
    public Device? PrimaryBreaker(string bayId)
        => DevicesInBay(bayId).FirstOrDefault(d => d.Kind == DeviceKind.CircuitBreaker);

    /// <summary>母联间隔及其断路器（双母线倒母线的并列通道）。</summary>
    public (Bay? Bay, Device? Breaker) BusCoupler()
    {
        var bay = Station.Bays.FirstOrDefault(b => b.Kind == BayKind.BusCoupler);
        return bay is null ? (null, null) : (bay, PrimaryBreaker(bay.Id));
    }

    /// <summary>某母线在母联间隔侧的母线侧刀闸。</summary>
    public Device? CouplerBusDisconnector(string busId)
    {
        var (bay, _) = BusCoupler();
        if (bay is null) return null;
        return DevicesInBay(bay.Id)
            .FirstOrDefault(d => d.IsDisconnector && d.BusId == busId);
    }

    /// <summary>某间隔接指定母线的母线侧刀闸。</summary>
    public Device? BusDisconnector(string bayId, string busId)
        => DevicesInBay(bayId)
            .FirstOrDefault(d => d.IsDisconnector && d.Role is DisconnectorRole.BusI or DisconnectorRole.BusII
                                && d.BusId == busId);

    /// <summary>某间隔当前合着的母线侧刀闸（即当前所接母线）。</summary>
    public Device? ClosedBusDisconnector(string bayId, IReadOnlyDictionary<string, SwitchPosition> positions)
        => DevicesInBay(bayId)
            .Where(d => d.IsDisconnector && d.Role is DisconnectorRole.BusI or DisconnectorRole.BusII)
            .FirstOrDefault(d => positions.GetValueOrDefault(d.Id) == SwitchPosition.Closed);

    /// <summary>间隔的负荷侧（线路侧/主变侧）刀闸。</summary>
    public Device? LoadDisconnector(string bayId)
        => DevicesInBay(bayId).FirstOrDefault(d => d.IsDisconnector && d.Role == DisconnectorRole.Load);

    /// <summary>间隔内的接地刀闸（可多个）。</summary>
    public IReadOnlyList<Device> GroundSwitches(string bayId)
        => DevicesInBay(bayId).Where(d => d.IsGroundSwitch).ToList();

    /// <summary>母线上直接挂的接地刀闸。</summary>
    public Device? BusGroundSwitch(string busId)
        => Station.Devices.FirstOrDefault(d => d.IsGroundSwitch && d.BusId == busId);

    /// <summary>母线上挂的 PT/避雷器刀闸（允许无断路器直接操作）。</summary>
    public IReadOnlyList<Device> NoLoadDisconnectorsOnBus(string busId)
        => Station.Devices
            .Where(d => d.IsDisconnector && d.BusId == busId && d.NoLoadOperationAllowed)
            .ToList();

    /// <summary>
    /// 在给定位置下，两个节点是否经由“合闸设备”连通。
    /// 可排除某台设备（用于判断刀闸自身两侧是否已存在旁路等电位通路）。
    /// </summary>
    public bool AreConnected(
        string startNode,
        string targetNode,
        IReadOnlyDictionary<string, SwitchPosition> positions,
        string? excludeDeviceId = null)
    {
        if (startNode == targetNode) return true;
        var visited = new HashSet<string>(StringComparer.Ordinal) { startNode };
        var queue = new Queue<string>();
        queue.Enqueue(startNode);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (!_devicesByNode.TryGetValue(node, out var devices)) continue;
            foreach (var d in devices)
            {
                if (d.Id == excludeDeviceId) continue;
                if (positions.GetValueOrDefault(d.Id) != SwitchPosition.Closed) continue;
                var next = d.NodeA == node ? d.NodeB : d.NodeA;
                if (!visited.Add(next)) continue;
                if (next == targetNode) return true;
                queue.Enqueue(next);
            }
        }
        return false;
    }

    /// <summary>
    /// 刀闸操作前的等电位条件：排除该刀闸后，其两端仍经合闸通路连通
    /// （双母线倒母线时由“另一母线侧刀闸 + 合位母联”构成等电位旁路）。
    /// </summary>
    public bool HasEquipotentialBypass(Device disconnector, IReadOnlyDictionary<string, SwitchPosition> positions)
        => AreConnected(disconnector.NodeA, disconnector.NodeB, positions, disconnector.Id);
}

/// <summary>根据快照推断间隔当前运行状态。</summary>
public static class BayStateInference
{
    public static BayMode Infer(Topology topo, Bay bay, IReadOnlyDictionary<string, SwitchPosition> positions)
    {
        var devices = topo.DevicesInBay(bay.Id);
        var grounds = devices.Where(d => d.IsGroundSwitch).ToList();
        if (grounds.Any(g => positions.GetValueOrDefault(g.Id) == SwitchPosition.Closed))
            return BayMode.Maintenance;

        var breaker = topo.PrimaryBreaker(bay.Id);
        var busDs = devices.Where(d => d.IsDisconnector
            && d.Role is DisconnectorRole.BusI or DisconnectorRole.BusII).ToList();
        var loadDs = devices.FirstOrDefault(d => d.IsDisconnector && d.Role == DisconnectorRole.Load);
        var busClosed = busDs.Any(d => positions.GetValueOrDefault(d.Id) == SwitchPosition.Closed);
        var loadClosed = loadDs is not null && positions.GetValueOrDefault(loadDs.Id) == SwitchPosition.Closed;
        var breakerClosed = breaker is not null && positions.GetValueOrDefault(breaker.Id) == SwitchPosition.Closed;

        if (breakerClosed) return BayMode.Running;
        if (busClosed && loadClosed) return BayMode.HotStandby;
        return BayMode.ColdStandby;
    }

    /// <summary>推断间隔当前所接母线（合着的母线侧刀闸对应母线；否则取默认母线）。</summary>
    public static string? ActiveBusId(Topology topo, Bay bay, IReadOnlyDictionary<string, SwitchPosition> positions)
        => topo.ClosedBusDisconnector(bay.Id, positions)?.BusId ?? bay.PrimaryBusId;
}

/// <summary>
/// 带电分析：从电源节点出发，沿合闸设备 BFS，得到带电节点集合。
/// 用于拓扑自检与“验电点在本站操作后是否已与本站电源隔离”的辅助判断。
/// </summary>
public static class EnergizationAnalyzer
{
    public static HashSet<string> LiveNodes(
        StationDefinition station,
        IReadOnlyDictionary<string, SwitchPosition> positions,
        IEnumerable<string> sourceNodes)
    {
        var topo = new Topology(station);
        var live = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var s in sourceNodes)
        {
            if (live.Add(s)) queue.Enqueue(s);
        }
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            // 通过拓扑索引找邻接设备：直接用站设备扫描量小，保持简单。
            foreach (var d in station.Devices)
            {
                if (positions.GetValueOrDefault(d.Id) != SwitchPosition.Closed) continue;
                string? other = null;
                if (d.NodeA == node) other = d.NodeB;
                else if (d.NodeB == node) other = d.NodeA;
                if (other is not null && live.Add(other)) queue.Enqueue(other);
            }
        }
        return live;
    }
}
