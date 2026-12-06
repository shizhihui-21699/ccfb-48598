namespace SwitchingTicket.Core.Domain;

/// <summary>
/// 某一时刻全站设备位置快照（输入的“各开关刀闸当前位置”）。
/// 只存位置覆盖值；未显式给出的设备由调用方/样例默认值补齐。
/// </summary>
public sealed class StationSnapshot
{
    public string ScenarioId { get; set; } = string.Empty;

    /// <summary>设备 Id -> 当前位置。</summary>
    public Dictionary<string, SwitchPosition> Positions { get; set; } = new();

    /// <summary>
    /// 起始时操作电源熔断器已被取下的断路器设备 Id 集合
    /// （个别检修场景可能从该状态开始）。
    /// </summary>
    public HashSet<string> ControlPowerRemoved { get; set; } = new();

    public SwitchPosition GetPosition(string deviceId)
        => Positions.TryGetValue(deviceId, out var p) ? p : SwitchPosition.Open;

    public bool IsClosed(string deviceId) => GetPosition(deviceId) == SwitchPosition.Closed;

    public StationSnapshot Clone()
    {
        return new StationSnapshot
        {
            ScenarioId = ScenarioId,
            Positions = new Dictionary<string, SwitchPosition>(Positions),
            ControlPowerRemoved = new HashSet<string>(ControlPowerRemoved)
        };
    }

    /// <summary>
    /// 以站级默认位置为底，应用场景覆盖，构造快照。
    /// </summary>
    public static StationSnapshot FromOverrides(
        StationDefinition station,
        IReadOnlyDictionary<string, SwitchPosition>? defaults,
        IReadOnlyDictionary<string, SwitchPosition>? overrides,
        IEnumerable<string>? controlPowerRemoved = null,
        string scenarioId = "")
    {
        var positions = new Dictionary<string, SwitchPosition>();
        if (defaults is not null)
        {
            foreach (var (id, pos) in defaults)
            {
                if (station.FindDevice(id) is not null)
                {
                    positions[id] = pos;
                }
            }
        }
        if (overrides is not null)
        {
            foreach (var (id, pos) in overrides)
            {
                if (station.FindDevice(id) is not null)
                {
                    positions[id] = pos;
                }
            }
        }
        // 未提供位置的设备默认分闸（安全侧默认）。
        foreach (var d in station.Devices)
        {
            positions.TryAdd(d.Id, SwitchPosition.Open);
        }
        return new StationSnapshot
        {
            ScenarioId = scenarioId,
            Positions = positions,
            ControlPowerRemoved = controlPowerRemoved is null
                ? new HashSet<string>()
                : new HashSet<string>(controlPowerRemoved)
        };
    }
}
