# Sts2Trainer v3.4 —— 《杀戮尖塔2》模块化战术教练与长上下文 AI 插件

`Sts2Trainer` 是一款面向《杀戮尖塔2》（*Slay the Spire 2*）的纯 C#（`.NET 9.0`）模块化训练插件，零第三方 Mod 依赖、零 Godot 编辑器依赖，复用游戏官方中文字体，所有窗口均可鼠标点击展开/收起、拖动位置、拖拽右下角缩放并自动记住布局。

---

## 1. 模组设置与三大独立模块

玩家可通过以下 **3 种方式** 随时打开模组设置面板，独立开关三大模块与 AI 教练（实时生效，自动持久化至 `%APPDATA%\Sts2Trainer\settings.json`）：
- 游戏内置 **设置 → Modding** 界面右上角的 **`Sts2Trainer 模块设置`** 按钮；
- 任意浮层面板标题栏上的 **`设置`** 按钮；
- 任意界面按快捷键 **`F10`**。

设置面板内同时内置 **AI 教练总开关与配置**（公开版默认关闭 AI 教练，纯本地离线零延迟运行；开启后支持任意 OpenAI 兼容接口或本地代理，默认接口模板为 `https://api.deepseek.com/v1` + `deepseek-chat`，可直接在游戏内改接口地址、模型名、API Key，并一键点击 **`测试连通与延迟`**）：
- 关闭 AI 总开关时，所有浮层自动实时隐藏 **`问AI`** 按钮与 AI 建议区；
- **【局内】**：开启“每回合抽完牌自动问一次 AI”后，每回合开局抽牌完成（`PlayerTurnPhase.Play`）自动触发一次流式 AI 决策；**单场战斗共享同一个多轮长上下文会话**（第 1 回合发全量牌组、全量遗物效果与敌我自定义 Power 描述，后续回合只发增量以命中 Prefix KV-Cache，撤销/重演自动回滚会话）；
- **【抓牌】、【局外-事件】、【局外-路线】与【局外-火堆】**：同步注入遗物真实效果文本与 Boss 中文名，消除大模型对 StS2 新机制的猜想幻觉。

| 模块开关 | 包含子能力 | 核心机制 |
| :--- | :--- | :--- |
| **1. 【局内】(`EnableCombat`)** | 牌序求解 + 能力折现 + 非交换状态机 + 撤销一步 + 战斗重演 | • 接入 `Hook.ModifyDamage` / `Hook.ModifyBlock`，完整结算**覆甲、冰球、瓦解、无实体、缓冲、滑溜、硬化外壳、毒与厄运**<br>• **跨回合能力折现（DCF）**：动态估算剩余战斗回合数 $\hat{T}_{\text{rem}}$ 并结合战后回血遗物（如燃烧之血），准确评估 `绯红披风` 等周期型能力牌的长战净值<br>• **非交换牌序状态机**：完整建模手牌升级前置（`武装+`/`武装`/`神化`，通过引擎实时读取升级数值差）、触发型能力前置（`黑暗之拥`/`无惧疼痛`/`狂怒`/`余像`）与下张牌倍增（`双发`/`爆裂`/`增幅`）<br>• **群怪位置区分 + 药水/控牌提示**：同名敌人按屏幕从左到右编号（如 `花园鳗[左2·19血]`）；针对药水与头槌/武装/检索/弃牌(`Sly`优先)/消耗/预见点名推荐目标<br>• **确定性 `撤销一步`（按钮 / `F7`）与 `重演本战`（按钮 / `F9`）**：基于官方确定性事件队列快速重放 `[0..N-1]`，支持连续多步撤销与二次选牌自动还原 |
| **2. 【抓牌】(`EnableDraft`)** | 选牌协同排序与周期能力折现 | • 联合 `DynamicVars`、`Keywords`、`TargetType` 与完整中/英文牌面文本双源解析，并计入周期型能力牌 DCF 与战后回血协同<br>• 直接给出全部候选卡 + **跳过**的排序与每张仅 **1 行**理由 |
| **3. 【局外】(`EnableOverworld`)** | **路线分析** + **事件决策** + **火堆决策**（合并开关） | • **路线分析**（打开地图 `NMapScreen` 触发）：对 `ActMap` DAG 做动态规划，随血量比例、金币与 Act 节奏评估每条可选分支的精英/篝火/商店/问号配置并排序<br>• **事件决策**（进入 `NEventRoom` 并监听多阶段 `StateChanged`）：解析事件选项文本，结合当前血量/金币/牌库大小评估收益与致死/诅咒风险并给出推荐排序<br>• **火堆决策**（进入 `NRestSiteRoom` 触发）：综合当前血量、Act 层数与未升级核心卡池，比较**休息 / 锻造（附 Top 3 优先敲卡推荐）/ 举重 / 挖掘 / 遗物选项**，并支持一键 **`问AI`** |

---

## 2. 编译、部署与测试

```powershell
# 编译并自动部署 Sts2Trainer.dll + Sts2Trainer.json 到游戏 mods\Sts2Trainer\
dotnet build Sts2Trainer.sln -c Release

# 自定义 Steam 游戏目录
dotnet build Sts2Trainer.sln -c Release -p:Sts2GameDir="<你的游戏根目录>"

# 脱离游戏环境独立运行 15 组核心单元测试（覆盖局内/能力DCF/非交换牌序/多轮AI会话/抓牌/路线/事件/火堆）
dotnet test tests/Sts2Trainer.Tests/Sts2Trainer.Tests.csproj -c Release --verbosity normal
```

---

## 3. 模块化目录结构（后续按块独立迭代）

```text
src/
├── Sts2Trainer.Core/                       # 纯 C# 算法核心（零游戏依赖，可离线单测）
│   ├── CombatModels.cs                     # 【局内/公共】快照、药水、遗物、全量Power与语义模型
│   ├── CombatAiSession.cs                  # 【局内 AI】单战多轮长上下文会话（R1静态档案 + 增量 + 撤销回滚）
│   ├── CombatDamageCalculator.cs           # 【局内】覆甲/瓦解/缓冲/无实体/滑溜/硬壳精确结算
│   ├── TurnPlanSolver.cs                   # 【局内】斩杀优先 + DCF 能力折现 + 非交换状态机 + 药水/控牌分析
│   ├── TurnSequencingAnalyzer.cs           # 【局内】牌序复盘检测
│   ├── ReplayAttemptTracker.cs             # 【局内】跨重演尝试对比追踪
│   ├── CardTextSemanticParser.cs           # 【抓牌/公共】中英文牌面文本全语义解析
│   ├── DraftSynergyRanker.cs               # 【抓牌】触发器/收益器协同图谱与动态跳过排序
│   └── Overworld/
│       ├── RouteAnalyzer.cs                # 【局外】ActMap DAG 路线动态规划分析器
│       ├── EventAnalyzer.cs                # 【局外】事件选项风险/收益评估器
│       └── RestSiteAnalyzer.cs             # 【局外】火堆休息/锻造/遗物决策与敲卡排序器
└── Sts2Trainer/                            # 游戏对接与原生字体 UI 层
    ├── Settings/                           # 【模组设置中心】
    │   ├── ModSettingsStore.cs             # settings.json 持久化（三大开关 + AI 开关/配置）
    │   ├── SettingsOverlay.cs              # 独立设置弹窗（三开关 + AI 开关/自动提问 + 延迟测速）
    │   └── SettingsHooks.cs                # 挂载至游戏内置 Settings -> Modding 界面
    ├── AI/                                 # 【异步流式 AI 教练层】
    │   └── AiCoachClient.cs                # OpenAI 兼容 SSE 流式客户端（局内/抓牌/路线/事件/火堆）
    ├── Overworld/                          # 【局外模块对接】
    │   ├── MapRouteHooks.cs                # Hook NMapScreen.Open / Close
    │   ├── RouteOverlay.cs                 # 可拖动/可缩放路线分析浮层
    │   ├── EventDecisionHooks.cs           # Hook NEventRoom & EventModel.StateChanged
    │   ├── EventOverlay.cs                 # 可拖动/可缩放事件决策浮层
    │   ├── RestSiteHooks.cs                # Hook NRestSiteRoom._Ready / _ExitTree
    │   └── RestSiteOverlay.cs              # 可拖动/可缩放火堆决策浮层（含流式问AI）
    ├── Hooks/                              # 【抓牌与可选热键】DraftHooks.cs, InputHooks.cs
    ├── UI/                                 # 【公共浮层底座 + 局内/抓牌面板】DraggableResizablePanel.cs 等
    ├── Sandbox/                            # 【局内沙盒】ReplaySandboxController.cs, UndoSandboxController.cs, UndoChoiceHooks.cs
    ├── State/                              # 【状态与布局】StateReader.cs（群怪坐标排序/药水读取）, UiLayoutStore.cs
    └── Telemetry/                          # 【后台静默遥测】GameCatalogExporter.cs, RunTelemetryLogger.cs
```
