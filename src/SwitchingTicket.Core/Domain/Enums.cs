namespace SwitchingTicket.Core.Domain;

/// <summary>
/// 一次设备类型。
/// </summary>
public enum DeviceKind
{
    /// <summary>断路器（开关），有灭弧能力，可切负荷电流。</summary>
    CircuitBreaker,

    /// <summary>隔离开关（刀闸），无灭弧能力，只能在等电位或断路器断开后操作。</summary>
    Disconnector,

    /// <summary>接地刀闸，合闸把设备节点接到地；合闸前必须验明无电。</summary>
    GroundingSwitch
}

/// <summary>开关/刀闸位置。</summary>
public enum SwitchPosition
{
    /// <summary>分闸（断开）。</summary>
    Open = 0,

    /// <summary>合闸（导通）。</summary>
    Closed = 1
}

/// <summary>间隔类型。</summary>
public enum BayKind
{
    /// <summary>线路间隔（出线/进线）。</summary>
    Line,

    /// <summary>主变压器间隔。</summary>
    Transformer,

    /// <summary>母联（分段）断路器间隔。</summary>
    BusCoupler,

    /// <summary>电压互感器/避雷器间隔（其刀闸允许直接拉合空载互感器）。</summary>
    VoltageTransformer
}

/// <summary>
/// 隔离开关在间隔中的角色，决定操作顺序。
/// </summary>
public enum DisconnectorRole
{
    /// <summary>接 I 段母线的母线侧刀闸。</summary>
    BusI,

    /// <summary>接 II 段母线的母线侧刀闸。</summary>
    BusII,

    /// <summary>负荷侧（线路侧/主变侧）刀闸——停电时先拉、送电时后合。</summary>
    Load,

    /// <summary>其他（如 PT 刀闸）。</summary>
    Other
}

/// <summary>
/// 间隔的四种典型运行状态（电力行业习惯）。
/// 运行：断路器+两侧刀闸均合；
/// 热备用：断路器分、刀闸合；
/// 冷备用：断路器、刀闸均分；
/// 检修：冷备用 + 合接地刀闸（或挂接地线）。
/// </summary>
public enum BayMode
{
    Running,
    HotStandby,
    ColdStandby,
    Maintenance
}

/// <summary>母线目标状态。</summary>
public enum BusTargetMode
{
    /// <summary>保持运行（带电）。</summary>
    Energized,

    /// <summary>转检修：隔离后验电、合母线接地刀闸。</summary>
    MaintenanceGrounded
}

/// <summary>操作票步骤种类。</summary>
public enum StepKind
{
    /// <summary>组织/核对类准备步骤（如核对命令与双重名称）。</summary>
    Prepare,

    /// <summary>检查步骤（位置确认、状态核对），可携带状态断言供校验器回放核对。</summary>
    Check,

    /// <summary>验电步骤（在指定节点验明无电）。</summary>
    VoltageTest,

    /// <summary>对一次设备的拉/合操作步骤。</summary>
    OperateDevice,

    /// <summary>取下/装上断路器操作电源熔断器（控制电源）步骤。</summary>
    FuseOperation,

    /// <summary>收尾/汇报类提示步骤。</summary>
    Notice
}

/// <summary>设备操作动作。</summary>
public enum DeviceAction
{
    Open,
    Close
}

/// <summary>操作电源熔断器动作。</summary>
public enum FuseAction
{
    Remove,
    Restore
}

/// <summary>
/// 检查项粒度策略。
/// </summary>
public enum CheckGranularity
{
    /// <summary>
    /// 逐设备检查：每次开关操作后单列“检查XX确在X位”，贴近手写票，步数多。
    /// </summary>
    PerDevice,

    /// <summary>
    /// 分层汇总检查：同一操作层级（所有断路器 / 所有负荷侧刀闸 / 所有母线侧刀闸）
    /// 完成后用一条汇总检查步核对，多间隔合并时步数更少；验电仍逐点单列。
    /// </summary>
    AggregateGates
}
