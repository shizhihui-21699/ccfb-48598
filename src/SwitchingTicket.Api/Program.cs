using System.Text.Json.Serialization;
using SwitchingTicket.Core.Domain;
using SwitchingTicket.Core.Engine;
using SwitchingTicket.Core.Samples;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Converters.Add(
        new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
});

builder.Services.AddSingleton<TicketGenerationService>();

var app = builder.Build();

// 启动时加载随输出发布的 110kV 样例站。
SampleCatalog? catalog = null;
try
{
    var path = SampleCatalog.ResolveSamplePath();
    catalog = SampleCatalog.Load(path);
    app.Logger.LogInformation("已加载样例站：{Station}，场景 {Count} 个",
        catalog.Document.Station.Name, catalog.Document.Scenarios.Count);
}
catch (Exception ex)
{
    app.Logger.LogWarning("未加载样例站：{Message}（/api/scenarios 不可用，/api/tickets/generate 仍可用）", ex.Message);
}

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "switching-ticket-generator" }));

app.MapGet("/api/stations/demo", () =>
    catalog is null
        ? Results.NotFound(new { error = "样例站未加载" })
        : Results.Ok(catalog.Document.Station));

app.MapGet("/api/scenarios", () =>
    catalog is null
        ? Results.NotFound(new { error = "样例站未加载" })
        : Results.Ok(catalog.Document.Scenarios.Select(s => new
        {
            id = s.Id,
            title = s.Title,
            description = s.Description,
            policy = s.Policy ?? "standard"
        })));

app.MapPost("/api/scenarios/{id}/generate", (string id, TicketGenerationService service) =>
{
    if (catalog is null) return Results.NotFound(new { error = "样例站未加载" });
    var sc = catalog.Find(id);
    if (sc is null) return Results.NotFound(new { error = $"未知场景：{id}" });
    var ticket = service.Generate(catalog.Document.Station, catalog.BuildSnapshot(sc),
        catalog.BuildRequest(sc), $"TKT-{sc.Id}");
    return Results.Ok(ticket);
});

app.MapPost("/api/tickets/generate", (GenerateTicketRequest body, TicketGenerationService service) =>
{
    if (body.Station is null || body.Request is null)
        return Results.BadRequest(new { error = "请求必须包含 station 与 request" });

    var snapshot = StationSnapshot.FromOverrides(
        body.Station, null, body.Positions, body.ControlPowerRemoved, "api-request");
    var ticket = service.Generate(body.Station, snapshot, body.Request);
    return Results.Ok(ticket);
});

app.MapGet("/", () => Results.Content("""
    SwitchingTicket Generator API
    GET  /health
    GET  /api/stations/demo
    GET  /api/scenarios
    POST /api/scenarios/{id}/generate
    POST /api/tickets/generate
    """, "text/plain; charset=utf-8"));

app.Run();

/// <summary>通用生成请求：自带站模型 + 当前位置 + 目标方式。</summary>
public sealed class GenerateTicketRequest
{
    public StationDefinition? Station { get; set; }
    public TicketRequest? Request { get; set; }

    /// <summary>设备 Id -> open/closed（未列出的设备按分闸处理）。</summary>
    public Dictionary<string, SwitchPosition>? Positions { get; set; }

    /// <summary>起始时操作电源已取下的断路器 Id 集合。</summary>
    public List<string>? ControlPowerRemoved { get; set; }
}
