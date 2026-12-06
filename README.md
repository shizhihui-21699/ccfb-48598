# 变电站倒闸操作票生成服务（SwitchingTicket）

用 C# / .NET 11 实现的**倒闸操作票自动生成服务**。输入一座变电站的主接线设备连接关系、
各断路器/刀闸/接地刀闸的当前位置，以及目标运行方式，服务输出一份满足电力安全规程
顺序约束的完整操作票（中文票面文本 + 结构化 JSON），并对成票做逐步回放校验。

样例是一座虚构的 **110kV 清源变电站**：双母线接线、母联 100、3 条 110kV 线路
（河滨线 101、望江线 102、开发区线 103）、#1 主变间隔 104、母联间隔 100、
两段母线 PT 刀闸（1109/1108）、两段母线接地刀闸（11017/11027）和各线路接地刀闸（1017/1027/1037）。

> 定位：这是**辅助生成与规则校核工具**，不是替代调度/运维审核的闭环系统。
> 生成的票仍须经模拟预演、审核、唱票复诵等组织措施；现场验电结果以实际为准。

---

## 1. 领域规则（引擎硬约束）

| # | 规则 | 引擎中的实现 |
|---|------|--------------|
| R1 | **停电顺序**：先拉断路器，再拉负荷侧（线路侧/主变侧）刀闸，最后拉母线侧刀闸 | `TicketPlanner` 停电链按 `断路器 → 负荷侧刀闸 → 母线侧刀闸` 分阶段生成；测试断言步序 |
| R2 | **送电顺序（逆序）**：先拉开接地刀闸，再合母线侧刀闸，再合负荷侧刀闸，最后合断路器 | 送电链按 `接地刀闸分 → 母线侧合 → 负荷侧合 → 断路器合` 生成 |
| R3 | **合接地刀闸前必须在该处验明无电** | 每个接地合闸步前强制插入同节点 `VoltageTest` 步；`TicketValidator` 回放时无验电闸门即报 `ES_CLOSE_WITHOUT_VOLTAGE_TEST` 错误 |
| R4 | **双母线倒母线**：先确认/合上母联断路器 → 取下母联操作电源熔断器 → 刀闸**先合后拉**（先合目标母线侧、后拉原母线侧，等电位操作）→ 装回熔断器 | `BuildTransferPhase`；倒母线刀闸步打 `transfer-ds` 标签，校验器强制熔断器时序与等电位旁路 |
| R5 | 刀闸不得带负荷拉合 | 校验器回放每个刀闸操作：其间隔断路器在分位才允许；否则要求刀闸两端存在由合位设备构成的**等电位旁路**（倒母线场景）；PT/避雷器刀闸按安规允许空载直接拉合（`noLoadOperationAllowed`） |
| R6 | 严禁带接地刀闸/接地线合闸送电 | 校验器对每个断路器/刀闸合闸做连通分量检测，若新接通回路内有合位接地刀闸，报 `CLOSE_ONTO_GROUND` |
| R7 | **多间隔合并票步数要少但不违序** | `Compact` 策略按操作层级切片调度（所有断路器 → 所有负荷侧刀闸 → 所有母线侧刀闸 → 逐点验电接地），层末一条汇总检查；每个间隔内部的先后约束仍由步序和校验器保证 |
| R8 | 检查项单列粒度由服务判断 | 提供两种策略（见下节）；验电、母联合位确认、熔断器、票末终检**永远单列** |

**为什么停电是“断路器→负荷侧→母线侧”、送电反过来**：断路器有灭弧能力而刀闸没有，
所以必须先用断路器切断电流。万一断路器实际未断开（位置指示/机构故障），停电时先拉
负荷侧刀闸，带负荷拉刀闸产生的弧光短路点在断路器的负荷侧，由本间隔保护动作跳开本
断路器即可隔离；若先拉母线侧刀闸，故障点落在母线侧，会造成母线短路、扩大停电范围。
送电逆序同理，保证任何误操作电弧都落在本间隔断路器的保护范围内。

**为什么倒母线要先合母联并取下其操作电源**：母联合上后两段母线经母联断路器及其两侧
刀闸并列、等电位，此时同一间隔的两把母线侧刀闸两侧电位相等，先合后拉均为等电位操作，
不产生电弧。取下母联操作电源熔断器是防止倒闸过程中母联因故障保护误跳，一旦母联断开，
等电位条件破坏，继续拉合母线刀闸就变成带负荷操作。

### 检查项粒度策略（本服务的判断）

- `standard`（标准，默认）：**每个开关/刀闸操作前后各有一条检查步**
  （操作前核对当前位置、操作后确认目标位置），贴近手写操作票，适合单间隔和正式存档票。
  每条检查携带 `StateAssertion`，校验器逐步回放核对，检查与实际状态不符会报错。
- `compact`（紧凑，多间隔合并）：同一操作层级的多台设备逐个出操作步（每台设备仍是独立票步，
  保证逐项操作、逐项打勾），但**层末用一条汇总检查步**核对整层设备
  （如“检查101、103断路器确在分闸位置”，并附设备双重名称明细）。
  **验电不汇总**——每个接地点逐点单列验电步。
- 始终保留：首步“核对调度命令与设备双重名称”、票末“全面核对符合目标方式”、末步汇报。
- 模拟预演、验电器电压等级核对、唱票复诵等属于组织措施，写入票头/制度而不占操作步骤。

---

## 2. 项目结构

```
workspace/
├── SwitchingTicket.sln                 # 解决方案（Core / Cli / Api / Tests）
├── Directory.Build.props               # net11.0、Nullable、ImplicitUsings
├── samples/
│   ├── 110kv-qingyuan.station.json    # 110kV 清源站拓扑 + 默认位置 + 6 个场景（输入样例）
│   └── output/                         # `dotnet run ... all` 生成的 6 套 .txt/.json 票
├── src/
│   ├── SwitchingTicket.Core/           # 领域模型 + 规则引擎（无外部依赖）
│   │   ├── Domain/                     # Station/Bay/Device/Node/Ticket/Request/Snapshot 枚举与模型
│   │   ├── Engine/
│   │   │   ├── Topology.cs            # 设备-节点图、连通性/等电位旁路、状态推断、带电分析
│   │   │   ├── StepText.cs             # 中文票面用语 + StepBuilder
│   │   │   ├── TicketPlanner.cs       # 规划器：停送电链/倒母线/母线检修/分层切片
│   │   │   ├── TicketValidator.cs     # 回放校验器（R1–R6 的强制与反例检测）
│   │   │   ├── BaselineComparison.cs  # “分别开票”步数基线
│   │   │   ├── TicketTextRenderer.cs  # 中文票版渲染（CJK 宽度折行）
│   │   │   └── TicketGenerationService.cs  # 服务门面
│   │   └── Samples/SampleCatalog.cs   # 样例 JSON 加载/快照构造
│   ├── SwitchingTicket.Cli/            # 控制台宿主（命令 list/show/json/validate/all）
│   └── SwitchingTicket.Api/           # ASP.NET Core 最小 API 宿主
└── tests/SwitchingTicket.Tests/       # xUnit 24 个测试（顺序不变量 + 反例 + 拓扑）
```

核心调用形态：

```csharp
var catalog = SampleCatalog.Load("samples/110kv-qingyuan.station.json");
var scenario = catalog.Find("S1-L1-OUT-MAINT")!;
var service  = new TicketGenerationService();
OperationTicket ticket = service.Generate(
    catalog.Document.Station,
    catalog.BuildSnapshot(scenario),
    catalog.BuildRequest(scenario));
// ticket.Steps：带序号、种类、中文标题、结构化设备关联与状态断言
// ticket.IsValid / ticket.Issues：回放校验结果
// TicketTextRenderer.Render(ticket)：可打印中文票文本
```

---

## 3. 快速开始

需要 .NET SDK 11（本机已验证 `11.0.100`）。

```bash
# 编译 + 全部测试（24 个）
dotnet build SwitchingTicket.sln
dotnet test tests/SwitchingTicket.Tests/SwitchingTicket.Tests.csproj

# 列出 6 个样例场景
dotnet run --project src/SwitchingTicket.Cli -- list

# 在终端查看某张完整操作票
dotnet run --project src/SwitchingTicket.Cli -- show S1-L1-OUT-MAINT

# 仅跑规则校验
dotnet run --project src/SwitchingTicket.Cli -- validate S6-BUSI-MAINT

# 批量导出全部场景的 .txt（可打印票）与 .json（结构化输出）
dotnet run --project src/SwitchingTicket.Cli -- all --out samples/output
```

### 六个样例场景与生成结果（本仓库已生成在 `samples/output/`）

| 场景 | 任务 | 策略 | 步数 | 校验 | 步数优化对比 |
|------|------|------|------|------|--------------|
| `S1-L1-OUT-MAINT` | 河滨线 101 运行→检修（停电+验电+合 1017） | standard | 16 | 通过 | — |
| `S2-L1-RESTORE` | 河滨线 101 检修→运行（恢复接 I 母，送电逆序） | standard | 15 | 通过 | — |
| `S3-L2-TRANSFER` | 望江线 102 由 II 母倒至 I 母（取母联电源、先合后拉） | standard | 14 | 通过 | — |
| `S4-MULTI-TRANSFER` | 101、103 两间隔同时 I→II 倒母线 | compact | 14 | 通过 | 分别开票基线 28 → **省 14** |
| `S5-MULTI-OUTAGE` | 101、103 两间隔一次停至检修 | compact | 17 | 通过 | 分别开票基线 32 → **省 15** |
| `S6-BUSI-MAINT` | 110kV I 母转检修：3 个 I 母间隔先倒 II 母，再拉母联/1001/PT 刀，验电合 11017 | compact | 28 | 通过 | 复合票 |

步数构成（以 S5 为例，17 步）：首步核对 1 + 8 个设备操作步（2 断路器、2 线路侧刀闸、
2 母线侧刀闸、2 接地刀闸）+ 5 条检查步（3 个层级汇总检查、接地汇总检查、票末终检）+
2 个逐点验电步 + 末步汇报。对比“两个间隔各开一张标准票”的 32 步，合并票减少 15 步，
且每个间隔 `断路器 < 负荷侧刀闸 < 母线侧刀闸 < 验电 < 接地合闸` 的约束逐条被测试断言。

S1 生成的票（`samples/output/S1-L1-OUT-MAINT.txt` 全文）核心步骤：

```
 1  核对调度命令及操作任务（110kV河滨线101间隔由运行转检修），核对设备双重名称…
 2  检查110kV河滨线101断路器确在合闸位置
 3  拉开110kV河滨线101断路器
 4  检查110kV河滨线101断路器确在分闸位置
 5  检查110kV河滨线1013隔离开关（线路侧）确在合闸位置
 6  拉开110kV河滨线1013隔离开关（线路侧）
 7  检查110kV河滨线1013隔离开关（线路侧）确在分闸位置
 8  检查110kV河滨线1011隔离开关（I母侧）确在合闸位置
 9  拉开110kV河滨线1011隔离开关（I母侧）
10  检查110kV河滨线1011隔离开关（I母侧）确在分闸位置
11  检查110kV河滨线1017接地刀闸（线路侧）确在分闸位置
12  在110kV河滨线1017线路侧接地刀闸处验电，验明无电压
13  合上110kV河滨线1017接地刀闸（线路侧）
14  检查110kV河滨线1017接地刀闸（线路侧）确在合闸位置
15  全面核对本票所列设备位置及信号指示，均符合“…由运行转检修”要求
16  全部操作完毕，复查无误，向调度（运维班值班负责人）汇报操作完成
规则校验：通过（回放全部步骤，未发现违序/漏验电/带接地合闸等问题）。
```

---

## 4. HTTP 服务

```bash
ASPNETCORE_URLS=http://127.0.0.1:5188 \
  dotnet run --project src/SwitchingTicket.Api
```

| 端点 | 说明 |
|------|------|
| `GET /health` | 健康检查 |
| `GET /api/scenarios` | 样例场景清单 |
| `GET /api/stations/demo` | 样例站完整拓扑 JSON |
| `POST /api/scenarios/{id}/generate` | 用内置样例站生成指定场景票 |
| `POST /api/tickets/generate` | 通用入口：请求体自带 `station`、`positions`、`request` |

通用请求示例（自定义站/当前位置/目标方式；枚举用 camelCase 字符串）：

```bash
curl -X POST http://127.0.0.1:5188/api/tickets/generate \
  -H 'Content-Type: application/json' \
  -d '{
    "station": { "id": "ST-01", "name": "某110kV站", "nodes": [...], "bays": [...], "devices": [...] },
    "positions": { "101-CB": "closed", "1011-DS": "closed", ... },
    "request": {
      "commandNo": "DD-001",
      "task": "101间隔由运行转检修",
      "policy": { "granularity": "standard" },
      "bays": [ { "bayId": "BAY-101", "targetMode": "maintenance" } ],
      "buses": []
    }
  }'
```

返回 `OperationTicket` JSON：`steps[].kind`（`prepare/check/voltageTest/operateDevice/fuseOperation/notice`）、
`steps[].title`（票面中文）、`steps[].deviceId/action/assertions/tags`、
`expectedFinalPositions`、`issues`、`stats`、`isValid`。

---

## 5. 输入数据模型（接入真实站时）

- `StationDefinition`：`nodes`（电气节点，母线/间隔节点/验电位置/接地网）、
  `bays`（间隔：line/transformer/busCoupler/voltageTransformer，含 `primaryBusId`）、
  `devices`（设备是图的边：`kind` = circuitBreaker/disconnector/groundingSwitch；
  刀闸用 `role` = busI/busII/load/other + `busId` 标明挂在哪段母线；
  接地刀闸用 `groundedNodeId` 指明验电/接地位置；PT 刀闸置 `noLoadOperationAllowed=true`；
  母联断路器填 `controlFuseCode`）。
- `StationSnapshot` / JSON `positions`：每个设备当前 `open/closed`。
- `TicketRequest`：`bays[].targetMode` = running/hotStandby/coldStandby/maintenance，
  running 时可带 `targetBusId`（与当前母线不同即自动规划倒母线）；
  `buses[]` = `maintenanceGrounded` 触发母线隔离+验电+母线接地刀；
  `policy.granularity` = `perDevice`（标准）或 `aggregateGates`（紧凑）。

编号/命名完全数据驱动：规划器不写死任何样例设备编号，现场可按本单位调度编号规则
（如 101/1011/1012/1013/1017、母联 100/1001/1002、母线地刀 11017/11027）在 JSON 中配置。

### 建模边界与安全说明

- 图模型以**本站设备为边界**：线路对端变电站/电源的状态不在输入内。线路接地刀闸合闸前
  的“验明无电”正是用来现场确认对端已停电、线路无电压的强制闸门，因此引擎把验电作为
  不可省略、不可合并的步骤，而不是用拓扑推断替代它。
- `TicketValidator` 的回放校验是**生成侧的防错自检**（保证票内步骤自洽、顺序合规），
  不能替代现场防误闭锁、验电器验电和调度许可。
- 主变中性点接地刀闸（样例中 `T1-ES-N`，`includeInBayMaintenance=false`）等特殊措施
  已建模但未纳入自动链；接入时可按本单位“主变送电前合中性点地刀”等规程扩展专用阶段。

---

## 6. 测试覆盖

`dotnet test`：24 个测试全绿，包括：

- 6 个场景端到端全部 `IsValid`；
- S1/S2 停送电严格步序与终态；S3 倒母线熔断器时序与先合后拉；
- S4/S5 多间隔优化步数（28→14、32→17）与每间隔序不变；
- S6 复合票（三间隔倒母线 + 母联/PT 隔离 + 母线验电接地）；
- 反例：无验电合地刀、合位断路器下强拉负荷刀闸、倒母线未取电源、带合位地刀合闸、
  检查断言不符——校验器均报对应错误码；
- 拓扑等电位旁路、母联断开后母线解列、四种间隔状态推断、带电分析。

## 7. 后续可扩展方向

1. 接入真实台账/SCADA：从五防系统或图形库导出主接线 JSON，位置快照实时获取；
2. 票号/命令号/操作人签名、票模板与 Word/PDF 导出（当前已导出纯文本票与 JSON）；
3. 增加票种：主变停送电（含中性点地刀）、旁路代路、母线分段、接地线（跨间隔挂拆）；
4. 把规划器升级为显式约束求解（动作 DAG + 拓扑排序 + 检查点策略），支持任意混合任务；
5. 接入审批流与操作回放记录，形成“生成—审核—执行—回填”闭环。
