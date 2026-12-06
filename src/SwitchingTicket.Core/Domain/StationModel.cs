namespace SwitchingTicket.Core.Domain;

/// <summary>节点类型（电气连接点）。</summary>
public enum NodeKind
{
    /// <summary>母线。</summary>
    Busbar,

    /// <summary>间隔内部连接节点（断路器与刀闸之间）。</summary>
    BayNode,

    /// <summary>线路/主变引出端节点（接地刀闸、验电位置所在）。</summary>
    Terminal,

    /// <summary>变压器中性点。</summary>
    Neutral,

    /// <summary>接地网。</summary>
    Ground
}

/// <summary>电气节点（主接线图中的连接点）。</summary>
public sealed class NodeInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public NodeKind Kind { get; set; } = NodeKind.BayNode;
}

/// <summary>
/// 变电站主接线定义：节点 + 间隔 + 设备。
/// 设备是图的边（两端节点 + 当前快照位置），接地刀闸的 NodeB 固定为 GROUND。
/// </summary>
public sealed class StationDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string VoltageLevel { get; set; } = "110kV";

    /// <summary>全部电气节点（用于验电地点命名与带电分析）。</summary>
    public List<NodeInfo> Nodes { get; set; } = new();

    /// <summary>间隔（线路、主变、母联、PT）。</summary>
    public List<Bay> Bays { get; set; } = new();

    /// <summary>全部一次设备（断路器/刀闸/接地刀闸）。</summary>
    public List<Device> Devices { get; set; } = new();

    /// <summary>
    /// 带电分析的电源节点（如运行母线）。建模边界以本站为界；
    /// 对端电源是否已断开由现场验电环节确认。
    /// </summary>
    public List<string> SourceNodes { get; set; } = new();

    public NodeInfo? FindNode(string id) => Nodes.FirstOrDefault(n => n.Id == id);
    public Bay? FindBay(string id) => Bays.FirstOrDefault(b => b.Id == id);
    public Device? FindDevice(string id) => Devices.FirstOrDefault(d => d.Id == id);

    /// <summary>所有母线节点。</summary>
    public IEnumerable<NodeInfo> BusNodes => Nodes.Where(n => n.Kind == NodeKind.Busbar);
}

/// <summary>间隔。</summary>
public sealed class Bay
{
    public string Id { get; set; } = string.Empty;

    /// <summary>间隔名称，如“河滨线间隔”。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>间隔编号前缀，如 101。</summary>
    public string? Code { get; set; }

    public BayKind Kind { get; set; }

    /// <summary>正常运行时所接母线节点 Id（倒母线前的默认母线）。</summary>
    public string? PrimaryBusId { get; set; }

    public List<string> DeviceIds { get; set; } = new();
}

/// <summary>
/// 一次设备。每个设备连接 <see cref="NodeA"/> 与 <see cref="NodeB"/> 两个节点；
/// 闭合时两节点等电位连通，断开时隔离。
/// </summary>
public sealed class Device
{
    /// <summary>稳定标识，如 L1-CB。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>现场调度编号，如 101、1011、1017。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>设备双重名称（电压等级+间隔+编号+类型+侧别），票面上的操作对象。</summary>
    public string Name { get; set; } = string.Empty;

    public DeviceKind Kind { get; set; }

    /// <summary>所属间隔 Id。</summary>
    public string? BayId { get; set; }

    /// <summary>一端节点 Id。</summary>
    public string NodeA { get; set; } = string.Empty;

    /// <summary>另一端节点 Id（接地刀闸为 GROUND）。</summary>
    public string NodeB { get; set; } = string.Empty;

    /// <summary>刀闸在间隔中的角色（仅隔离开关使用）。</summary>
    public DisconnectorRole? Role { get; set; }

    /// <summary>所属母线节点 Id（母线侧刀闸、母线接地刀闸使用）。</summary>
    public string? BusId { get; set; }

    /// <summary>
    /// 是否允许无断路器配合直接拉合（PT/避雷器刀闸、母线接地刀闸以外的空载设备）。
    /// 安规允许隔离开关拉合电压互感器、避雷器。
    /// </summary>
    public bool NoLoadOperationAllowed { get; set; }

    /// <summary>接地刀闸所接地的设备侧节点 Id（合闸后该节点被接地）。</summary>
    public string? GroundedNodeId { get; set; }

    /// <summary>
    /// 是否属于“间隔转检修”时应合上的接地刀闸（线路侧/主变侧）。
    /// 主变中性点接地刀闸等特殊接地措施由专门规则处理，样例中不纳入自动链。
    /// </summary>
    public bool IncludeInBayMaintenance { get; set; } = true;
    /// <summary>断路器操作电源熔断器编号（母联/断路器控制电源）。</summary>
    public string? ControlFuseCode { get; set; }

    public bool IsGroundSwitch => Kind == DeviceKind.GroundingSwitch;

    public bool IsBreaker => Kind == DeviceKind.CircuitBreaker;

    public bool IsDisconnector => Kind == DeviceKind.Disconnector;
}
