using System.Text;
using System.Text.Json;
using SwitchingTicket.Core.Engine;
using SwitchingTicket.Core.Samples;

// 中文输出
try { Console.OutputEncoding = Encoding.UTF8; } catch { /* 某些宿主不支持 */ }

var argsList = args.ToList();
string? stationPath = null;
string? outDir = null;
var positional = new List<string>();
for (var i = 0; i < argsList.Count; i++)
{
    switch (argsList[i])
    {
        case "--station" when i + 1 < argsList.Count: stationPath = argsList[++i]; break;
        case "--out" when i + 1 < argsList.Count: outDir = argsList[++i]; break;
        case "-h" or "--help": PrintHelp(); return 0;
        default: positional.Add(argsList[i]); break;
    }
}

var command = positional.Count > 0 ? positional[0].ToLowerInvariant() : "list";
var scenarioId = positional.Count > 1 ? positional[1] : null;

SampleCatalog catalog;
try
{
    catalog = SampleCatalog.Load(SampleCatalog.ResolveSamplePath(stationPath));
}
catch (Exception ex)
{
    Console.Error.WriteLine($"加载样例站失败：{ex.Message}");
    return 2;
}

var service = new TicketGenerationService();

switch (command)
{
    case "list":
        PrintScenarioList(catalog);
        return 0;

    case "show":
    {
        var sc = RequireScenario(catalog, scenarioId);
        if (sc is null) return 1;
        var ticket = service.Generate(catalog.Document.Station, catalog.BuildSnapshot(sc), catalog.BuildRequest(sc),
            $"TKT-{sc.Id}");
        Console.WriteLine(TicketTextRenderer.Render(ticket));
        return ticket.IsValid ? 0 : 3;
    }

    case "json":
    {
        var sc = RequireScenario(catalog, scenarioId);
        if (sc is null) return 1;
        var ticket = service.Generate(catalog.Document.Station, catalog.BuildSnapshot(sc), catalog.BuildRequest(sc),
            $"TKT-{sc.Id}");
        Console.WriteLine(JsonSerializer.Serialize(ticket, SampleCatalog.JsonOptions));
        return ticket.IsValid ? 0 : 3;
    }

    case "validate":
    {
        var sc = RequireScenario(catalog, scenarioId);
        if (sc is null) return 1;
        var ticket = service.Generate(catalog.Document.Station, catalog.BuildSnapshot(sc), catalog.BuildRequest(sc),
            $"TKT-{sc.Id}");
        Console.WriteLine($"场景 {sc.Id}：{(ticket.IsValid ? "校验通过" : "校验失败")}");
        foreach (var issue in ticket.Issues)
            Console.WriteLine($"  [{issue.Severity}] {issue.Code}{(issue.StepOrder is { } o ? $" 第{o}步" : "")}：{issue.Message}");
        return ticket.IsValid ? 0 : 3;
    }

    case "all":
    {
        outDir ??= Path.Combine(Environment.CurrentDirectory, "generated-tickets");
        Directory.CreateDirectory(outDir);
        Console.WriteLine($"站：{catalog.Document.Station.Name}（{catalog.Document.Station.Id}）");
        Console.WriteLine($"样例文件：{catalog.SourcePath}");
        Console.WriteLine($"导出目录：{Path.GetFullPath(outDir)}");
        Console.WriteLine();
        Console.WriteLine("场景(Id)                策略        步数  操作  检查  验电  校验   步数优化");
        Console.WriteLine(new string('-', 104));

        var allOk = true;
        foreach (var sc in catalog.Document.Scenarios)
        {
            var ticket = service.Generate(catalog.Document.Station, catalog.BuildSnapshot(sc),
                catalog.BuildRequest(sc), $"TKT-{sc.Id}");
            var txtPath = Path.Combine(outDir, $"{sc.Id}.txt");
            var jsonPath = Path.Combine(outDir, $"{sc.Id}.json");
            var utf8NoBom = new UTF8Encoding(false);
            File.WriteAllText(txtPath, TicketTextRenderer.Render(ticket), utf8NoBom);
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(ticket, SampleCatalog.JsonOptions), utf8NoBom);

            var opt = ticket.Stats.SavedSteps is { } saved ? $"-{saved}步(基线{ticket.Stats.SeparateTicketsTotalSteps})" : "-";
            Console.WriteLine($"{sc.Id,-22} {ticket.PolicyName,-10} {ticket.Stats.TotalSteps,4} " +
                              $"{ticket.Stats.DeviceOperationSteps + ticket.Stats.FuseSteps,4} " +
                              $"{ticket.Stats.CheckSteps,4} {ticket.Stats.VoltageTestSteps,4} " +
                              $"{(ticket.IsValid ? "通过" : "错误" + ticket.Errors.Count()),-6} {opt}");
            if (!ticket.IsValid)
            {
                allOk = false;
                foreach (var issue in ticket.Errors)
                    Console.WriteLine($"    ✗ {issue.Code}：{issue.Message}");
            }
        }
        Console.WriteLine();
        Console.WriteLine($"已为 {catalog.Document.Scenarios.Count} 个场景导出 .txt（可打印操作票）与 .json（服务结构化输出）。");
        return allOk ? 0 : 3;
    }

    case "help":
    default:
        PrintHelp();
        return command == "help" ? 0 : 1;
}

static ScenarioDefinition? RequireScenario(SampleCatalog catalog, string? id)
{
    if (string.IsNullOrWhiteSpace(id))
    {
        Console.Error.WriteLine("请指定场景 Id，可用 `list` 查看。");
        PrintScenarioList(catalog);
        return null;
    }
    var sc = catalog.Find(id);
    if (sc is null)
    {
        Console.Error.WriteLine($"找不到场景：{id}");
        PrintScenarioList(catalog);
    }
    return sc;
}

static void PrintScenarioList(SampleCatalog catalog)
{
    Console.WriteLine($"变电站：{catalog.Document.Station.Name}  主接线：双母线（含母联）  设备数：{catalog.Document.Station.Devices.Count}");
    Console.WriteLine(new string('-', 100));
    foreach (var sc in catalog.Document.Scenarios)
    {
        Console.WriteLine($"{sc.Id,-22} [{(sc.Policy ?? "standard")}] {sc.Title}");
        if (!string.IsNullOrWhiteSpace(sc.Description))
            Console.WriteLine($"    {sc.Description}");
    }
    Console.WriteLine();
    Console.WriteLine("命令：sticket list | show <id> | json <id> | validate <id> | all [--out DIR] [--station PATH]");
}

static void PrintHelp()
{
    Console.WriteLine("""
        110kV 变电站倒闸操作票生成服务 - 演示 CLI

        用法：
          sticket list                      列出样例站全部场景
          sticket show <scenarioId>         在终端打印完整操作票（中文票面）
          sticket json <scenarioId>         输出结构化操作票 JSON
          sticket validate <scenarioId>     仅运行规则校验并打印问题
          sticket all [--out <目录>]        生成全部场景的 .txt/.json 到目录
          [--station <path>]                指定站/场景 JSON（默认加载 samples 样例）

        示例：
          dotnet run --project src/SwitchingTicket.Cli -- list
          dotnet run --project src/SwitchingTicket.Cli -- show S1-L1-OUT-MAINT
          dotnet run --project src/SwitchingTicket.Cli -- all --out samples/output
        """);
}
