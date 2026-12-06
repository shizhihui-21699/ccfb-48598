using System.Text.Json;
using System.Text.Json.Serialization;
using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Samples;

/// <summary>样例文件根：一个站 + 一组场景。</summary>
public sealed class SampleFile
{
    public StationDefinition Station { get; set; } = new();

    /// <summary>全站设备默认（正常运行）位置，deviceId -> open/closed。</summary>
    public Dictionary<string, SwitchPosition>? DefaultPositions { get; set; }

    public List<ScenarioDefinition> Scenarios { get; set; } = new();
}

/// <summary>一个演示场景：初始位置覆盖 + 生成请求 + 策略。</summary>
public sealed class ScenarioDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>standard（默认）或 compact。</summary>
    public string? Policy { get; set; }

    /// <summary>相对站级默认位置的覆盖。</summary>
    public Dictionary<string, SwitchPosition>? InitialOverrides { get; set; }

    /// <summary>起始时操作电源已取下的断路器设备 Id。</summary>
    public List<string>? ControlPowerRemoved { get; set; }

    public TicketRequest Request { get; set; } = new();

    /// <summary>是否计算分别开票步数基线。</summary>
    public bool CompareBaseline { get; set; }
}

/// <summary>加载 samples 目录下的站/场景 JSON。</summary>
public sealed class SampleCatalog
{
    public SampleFile Document { get; }
    public string SourcePath { get; }

    private SampleCatalog(SampleFile document, string sourcePath)
    {
        Document = document;
        SourcePath = sourcePath;
    }

    public static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    public static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    public static SampleCatalog Load(string path)
    {
        var json = global::System.IO.File.ReadAllText(path);
        var file = JsonSerializer.Deserialize<SampleFile>(json, JsonOptions)
                   ?? throw new InvalidDataException($"样例文件反序列化失败：{path}");
        return new SampleCatalog(file, path);
    }

    public ScenarioDefinition? Find(string id)
        => Document.Scenarios.FirstOrDefault(s =>
            string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>解析样例文件的默认查找路径：输出目录 samples/ 或当前工作目录。</summary>
    public static string ResolveSamplePath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return explicitPath;

        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "samples", "110kv-qingyuan.station.json"),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "samples", "110kv-qingyuan.station.json")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "samples",
                "110kv-qingyuan.station.json"))
        };
        return candidates.FirstOrDefault(File.Exists)
               ?? throw new FileNotFoundException(
                   "找不到样例站文件 110kv-qingyuan.station.json，可用 --station 指定路径。已查找：" +
                   string.Join("；", candidates));
    }

    /// <summary>按场景构造当前位置快照，并把场景策略/基线开关并入请求。</summary>
    public StationSnapshot BuildSnapshot(ScenarioDefinition scenario)
        => StationSnapshot.FromOverrides(
            Document.Station,
            Document.DefaultPositions,
            scenario.InitialOverrides,
            scenario.ControlPowerRemoved,
            scenario.Id);

    public TicketRequest BuildRequest(ScenarioDefinition scenario)
    {
        scenario.Request.Policy = StepPolicy.Parse(scenario.Policy);
        scenario.Request.ComputeBaseline = scenario.CompareBaseline
            || scenario.Request.ComputeBaseline;
        return scenario.Request;
    }
}
