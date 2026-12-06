namespace SwitchingTicket.Core.Domain;

/// <summary>检查步骤携带的状态断言：校验器回放票证时核对当时位置是否一致。</summary>
public sealed class StateAssertion
{
    public string DeviceId { get; set; } = string.Empty;
    public SwitchPosition Expected { get; set; }

    public StateAssertion() { }

    public StateAssertion(string deviceId, SwitchPosition expected)
    {
        DeviceId = deviceId;
        Expected = expected;
    }
}

/// <summary>操作票中的一个步骤（一行）。</summary>
public sealed class TicketStep
{
    /// <summary>序号（从 1 开始，规划完成后统一编号）。</summary>
    public int Order { get; set; }

    public StepKind Kind { get; set; }

    /// <summary>票面操作项目文本（已按现场用语组织好）。</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>结构化关联设备（操作/检查针对的主设备）。</summary>
    public string? DeviceId { get; set; }

    /// <summary>验电/接地所在节点 Id（VoltageTest 使用）。</summary>
    public string? NodeId { get; set; }

    /// <summary>设备动作（OperateDevice 使用）。</summary>
    public DeviceAction? Action { get; set; }

    /// <summary>熔断器动作（FuseOperation 使用）。</summary>
    public FuseAction? FuseAction { get; set; }

    /// <summary>检查步的状态断言（校验器逐步回放核对）。</summary>
    public List<StateAssertion> Assertions { get; set; } = new();

    /// <summary>步骤标签，如 transfer（倒母线刀闸）、ground-gate（接地前验电）。</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>长文本补充（如汇总检查包含的设备双重名称清单）。</summary>
    public string? Detail { get; set; }

    public bool HasTag(string tag) => Tags.Contains(tag);
}

/// <summary>校验问题。</summary>
public sealed class ValidationIssue
{
    public string Severity { get; set; } = "Error"; // Error / Warning / Info
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int? StepOrder { get; set; }

    public static ValidationIssue Error(string code, string message, int? order = null)
        => new() { Severity = "Error", Code = code, Message = message, StepOrder = order };

    public static ValidationIssue Warning(string code, string message, int? order = null)
        => new() { Severity = "Warning", Code = code, Message = message, StepOrder = order };
}

/// <summary>票证统计。</summary>
public sealed class TicketStats
{
    public int TotalSteps { get; set; }
    public int DeviceOperationSteps { get; set; }
    public int FuseSteps { get; set; }
    public int CheckSteps { get; set; }
    public int VoltageTestSteps { get; set; }
    public int PrepareOrNoticeSteps { get; set; }

    /// <summary>本票操作涉及的不同设备数。</summary>
    public int DistinctOperatedDevices { get; set; }

    /// <summary>若按“每个间隔单独开一张标准票”合计的步数（用于步数优化对比）。</summary>
    public int? SeparateTicketsTotalSteps { get; set; }

    /// <summary>合并票相对分别开票节省的步数。</summary>
    public int? SavedSteps { get; set; }

    public int OperationLikeSteps => DeviceOperationSteps + FuseSteps;
}

/// <summary>完整操作票。</summary>
public sealed class OperationTicket
{
    public string Id { get; set; } = string.Empty;
    public string StationId { get; set; } = string.Empty;
    public string StationName { get; set; } = string.Empty;
    public string Task { get; set; } = string.Empty;
    public string? CommandNo { get; set; }
    public string PolicyName { get; set; } = "Standard";

    public List<TicketStep> Steps { get; set; } = new();

    /// <summary>规划器推导的票末设备目标位置（校验器回放终态核对）。</summary>
    public Dictionary<string, SwitchPosition> ExpectedFinalPositions { get; set; } = new();

    public List<ValidationIssue> Issues { get; set; } = new();
    public TicketStats Stats { get; set; } = new();

    /// <summary>规划/校验过程中的说明性信息（不影响有效性）。</summary>
    public List<string> Notes { get; set; } = new();

    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.Now;

    public bool IsValid => !Issues.Any(i => i.Severity == "Error");

    public IEnumerable<ValidationIssue> Errors => Issues.Where(i => i.Severity == "Error");
    public IEnumerable<ValidationIssue> Warnings => Issues.Where(i => i.Severity == "Warning");
}
