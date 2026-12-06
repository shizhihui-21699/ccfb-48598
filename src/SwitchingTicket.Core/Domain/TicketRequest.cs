namespace SwitchingTicket.Core.Domain;

/// <summary>
/// 一次操作票生成请求：目标运行方式（按间隔/母线给出）。
/// 当前设备位置由 <see cref="StationSnapshot"/> 提供。
/// </summary>
public sealed class TicketRequest
{
    /// <summary>调度命令号（票头展示，可空）。</summary>
    public string? CommandNo { get; set; }

    /// <summary>
    /// 操作任务描述；为空时由规划器根据目标方式自动生成。
    /// 如“110kV河滨线101间隔由运行转检修”。
    /// </summary>
    public string? Task { get; set; }

    /// <summary>检查粒度策略；为空使用标准策略（逐设备检查）。</summary>
    public StepPolicy? Policy { get; set; }

    /// <summary>各间隔目标方式。</summary>
    public List<BayTarget> Bays { get; set; } = new();

    /// <summary>各母线目标状态（如 I 母转检修）。</summary>
    public List<BusTarget> Buses { get; set; } = new();

    /// <summary>
    /// 是否计算“各间隔分别开标准票”的步数基线并给出节省步数（多间隔优化对比）。
    /// </summary>
    public bool ComputeBaseline { get; set; }
}

/// <summary>单个间隔的目标方式。</summary>
public sealed class BayTarget
{
    public string BayId { get; set; } = string.Empty;

    /// <summary>目标状态：运行/热备用/冷备用/检修。</summary>
    public BayMode TargetMode { get; set; }

    /// <summary>
    /// 目标运行所接母线（仅 TargetMode=Running 时有意义）。
    /// 与当前所在母线不同时，规划为双母线倒母线（先合母联、取操作电源、先合后拉）。
    /// </summary>
    public string? TargetBusId { get; set; }

    /// <summary>备注（调度要求等，透传到票头/备注）。</summary>
    public string? Note { get; set; }
}

/// <summary>母线目标。</summary>
public sealed class BusTarget
{
    public string BusId { get; set; } = string.Empty;
    public BusTargetMode Target { get; set; } = BusTargetMode.MaintenanceGrounded;
}

/// <summary>
/// 检查项单列策略。
/// </summary>
/// <param name="Granularity">逐设备检查 or 分层汇总检查。</param>
/// <param name="EmitOpeningCheck">是否保留首步“核对命令与双重名称”。</param>
/// <param name="EmitFinalVerification">是否保留票末全面核对步。</param>
/// <param name="EmitClosingReport">是否保留末步汇报。</param>
public sealed record StepPolicy(
    CheckGranularity Granularity = CheckGranularity.PerDevice,
    bool EmitOpeningCheck = true,
    bool EmitFinalVerification = true,
    bool EmitClosingReport = true)
{
    /// <summary>手写票风格：每个操作后单列位置检查。</summary>
    public static StepPolicy Standard => new(CheckGranularity.PerDevice);

    /// <summary>多间隔合并、步数优先：分层汇总检查，验电逐点保留。</summary>
    public static StepPolicy Compact => new(CheckGranularity.AggregateGates);

    public static StepPolicy Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "compact" or "compact-gates" or "汇总" or "精简" => Compact,
        "standard" or "per-device" or "标准" or null or "" => Standard,
        _ => Standard
    };
}
