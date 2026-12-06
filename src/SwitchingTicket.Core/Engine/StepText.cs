using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Engine;

/// <summary>
/// 操作票票面用语。全部步骤文本在此集中生成，保证现场用语一致。
/// </summary>
public static class StepText
{
    public static string Verb(DeviceAction action) => action == DeviceAction.Close ? "合上" : "拉开";

    /// <summary>单个设备操作项，如“拉开110kV河滨线101断路器”。</summary>
    public static string Operate(Device device, DeviceAction action)
        => $"{Verb(action)}{device.Name}";

    /// <summary>单设备位置检查项，如“检查101断路器确在分闸位置”。</summary>
    public static string PositionCheck(Device device, SwitchPosition expected)
        => $"检查{device.Name}确在{PositionWord(expected)}位置";

    public static string PositionWord(SwitchPosition p)
        => p == SwitchPosition.Closed ? "合闸" : "分闸";

    /// <summary>
    /// 汇总位置检查项：同一层级多台同类型设备一条，如
    /// “检查101、103断路器确在分闸位置”；混入不同类型时用统称“设备”。
    /// </summary>
    public static string AggregatePositionCheck(IReadOnlyList<Device> devices, SwitchPosition expected)
    {
        var distinctKinds = devices.Select(d => d.Kind).Distinct().ToList();
        var noun = distinctKinds.Count == 1 ? KindNoun(distinctKinds[0], devices[0]) : "设备";
        var codes = string.Join("、", devices.Select(d => d.Code));
        return $"检查{codes}{noun}确在{PositionWord(expected)}位置";
    }

    /// <summary>汇总检查的明细补充（设备双重名称清单）。</summary>
    public static string AggregateDetail(IReadOnlyList<Device> devices)
        => string.Join("；", devices.Select(d => $"{d.Code}={d.Name}"));

    public static string KindNoun(DeviceKind kind, Device? device = null) => kind switch
    {
        DeviceKind.CircuitBreaker => "断路器",
        DeviceKind.GroundingSwitch => "接地刀闸",
        DeviceKind.Disconnector => DisconnectorNoun(device),
        _ => "设备"
    };

    private static string DisconnectorNoun(Device? d)
    {
        if (d?.Role == DisconnectorRole.BusI || d?.Role == DisconnectorRole.BusII)
            return "母线侧隔离开关";
        if (d?.Role == DisconnectorRole.Load)
            return "线路侧隔离开关";
        return "隔离开关";
    }

    /// <summary>验电项，如“在110kV河滨线1017线路侧接地刀闸处验明无电”。</summary>
    public static string VoltageTest(NodeInfo node)
        => $"在{node.Name}验电，验明无电压";

    /// <summary>熔断器操作项。</summary>
    public static string Fuse(Device breaker, FuseAction action)
    {
        var verb = action == FuseAction.Remove ? "取下" : "装上";
        var fuse = string.IsNullOrWhiteSpace(breaker.ControlFuseCode)
            ? "操作电源熔断器"
            : $"操作电源熔断器（编号{breaker.ControlFuseCode}）";
        return $"{verb}{breaker.Name}{fuse}";
    }

    public static string OpeningCheck(string task)
        => $"核对调度命令及操作任务（{task}），核对设备双重名称（名称、编号）与现场一致";

    public static string FinalCheck(string task)
        => $"全面核对本票所列设备位置及信号指示，均符合“{task}”要求";

    public const string ClosingReport = "全部操作完毕，复查无误，向调度（运维班值班负责人）汇报操作完成";
}

/// <summary>步骤收集器：规划器用它按顺序产出 <see cref="TicketStep"/>。</summary>
public sealed class StepBuilder
{
    private readonly List<TicketStep> _steps = new();

    public TicketStep Add(StepKind kind, string title, Action<TicketStep>? configure = null)
    {
        var step = new TicketStep { Kind = kind, Title = title };
        configure?.Invoke(step);
        _steps.Add(step);
        return step;
    }

    public TicketStep Prepare(string title) => Add(StepKind.Prepare, title);

    public TicketStep Check(string title, IEnumerable<StateAssertion>? assertions = null,
        string? detail = null, params string[] tags)
    {
        return Add(StepKind.Check, title, s =>
        {
            if (assertions is not null) s.Assertions.AddRange(assertions);
            if (detail is not null) s.Detail = detail;
            s.Tags.AddRange(tags);
        });
    }

    public TicketStep VoltageTest(NodeInfo node, params string[] tags)
        => Add(StepKind.VoltageTest, StepText.VoltageTest(node), s =>
        {
            s.NodeId = node.Id;
            s.Tags.AddRange(tags);
            s.Tags.Add("voltage-gate");
        });

    public TicketStep Operate(Device device, DeviceAction action, params string[] tags)
        => Add(StepKind.OperateDevice, StepText.Operate(device, action), s =>
        {
            s.DeviceId = device.Id;
            s.Action = action;
            s.Tags.AddRange(tags);
        });

    public TicketStep PositionCheck(Device device, SwitchPosition expected, params string[] tags)
        => Add(StepKind.Check, StepText.PositionCheck(device, expected), s =>
        {
            s.DeviceId = device.Id;
            s.Assertions.Add(new StateAssertion(device.Id, expected));
            s.Tags.AddRange(tags);
        });

    public TicketStep AggregateCheck(IReadOnlyList<Device> devices, SwitchPosition expected,
        params string[] tags)
    {
        var assertions = devices.Select(d => new StateAssertion(d.Id, expected)).ToList();
        return Check(StepText.AggregatePositionCheck(devices, expected), assertions,
            StepText.AggregateDetail(devices), tags);
    }

    public TicketStep Fuse(Device breaker, FuseAction action, params string[] tags)
        => Add(StepKind.FuseOperation, StepText.Fuse(breaker, action), s =>
        {
            s.DeviceId = breaker.Id;
            s.FuseAction = action;
            s.Tags.AddRange(tags);
        });

    public TicketStep Notice(string title) => Add(StepKind.Notice, title);

    public IReadOnlyList<TicketStep> Steps => _steps;

    /// <summary>统一编号（从 1 开始）。</summary>
    public void Renumber()
    {
        for (var i = 0; i < _steps.Count; i++) _steps[i].Order = i + 1;
    }
}
