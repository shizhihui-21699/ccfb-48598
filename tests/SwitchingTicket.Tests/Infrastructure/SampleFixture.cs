using SwitchingTicket.Core.Domain;
using SwitchingTicket.Core.Engine;
using SwitchingTicket.Core.Samples;

namespace SwitchingTicket.Tests.Infrastructure;

/// <summary>加载样例站与场景、构造票的共享夹具。</summary>
public static class SampleFixture
{
    private static readonly Lazy<SampleCatalog> CatalogLazy = new(LoadCatalog);

    public static SampleCatalog Catalog => CatalogLazy.Value;

    public static StationDefinition Station => Catalog.Document.Station;

    public static SampleCatalog LoadCatalog()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "samples", "110kv-qingyuan.station.json"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "samples",
                "110kv-qingyuan.station.json")),
            Path.GetFullPath("samples/110kv-qingyuan.station.json")
        };
        var path = candidates.FirstOrDefault(File.Exists)
                   ?? throw new FileNotFoundException("找不到样例站文件: " + string.Join("; ", candidates));
        return SampleCatalog.Load(path);
    }

    public static ScenarioDefinition Scenario(string id)
        => Catalog.Find(id) ?? throw new KeyNotFoundException(id);

    public static StationSnapshot Snapshot(ScenarioDefinition sc) => Catalog.BuildSnapshot(sc);

    public static TicketRequest Request(ScenarioDefinition sc) => Catalog.BuildRequest(sc);

    public static OperationTicket Generate(string scenarioId)
        => new TicketGenerationService().Generate(Station, Snapshot(Scenario(scenarioId)),
            Request(Scenario(scenarioId)), $"TKT-{scenarioId}");

    /// <summary>某设备某动作的操作步序号（1 起）；不存在返回 null。</summary>
    public static int? OpOrder(OperationTicket ticket, string deviceId, DeviceAction? action = null)
        => ticket.Steps
            .Where(s => s.Kind == StepKind.OperateDevice
                        && s.DeviceId == deviceId
                        && (action is null || s.Action == action))
            .Select(s => (int?)s.Order)
            .FirstOrDefault();

    public static int? FuseOrder(OperationTicket ticket, FuseAction fuse)
        => ticket.Steps
            .Where(s => s.Kind == StepKind.FuseOperation && s.FuseAction == fuse)
            .Select(s => (int?)s.Order)
            .FirstOrDefault();

    public static int? VoltageTestOrderAt(OperationTicket ticket, string nodeId)
        => ticket.Steps
            .Where(s => s.Kind == StepKind.VoltageTest && s.NodeId == nodeId)
            .Select(s => (int?)s.Order)
            .FirstOrDefault();

    /// <summary>默认正常运行快照（站级 defaultPositions）。</summary>
    public static StationSnapshot DefaultSnapshot()
        => StationSnapshot.FromOverrides(Station, Catalog.Document.DefaultPositions, null, null, "default");
}
