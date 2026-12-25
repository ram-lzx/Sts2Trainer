# Sts2Trainer v3.6 —— 《杀戮尖塔2》模块化战术教练与长上下文 AI 插件

`Sts2Trainer` 是一款面向《杀戮尖塔2》（*Slay the Spire 2*）的纯 C#（`.NET 9.0`）模块化训练插件，零第三方 Mod 依赖、零 Godot 编辑器依赖，复用游戏官方中文字体，所有窗口均可鼠标点击展开/收起、拖动位置、拖拽右下角缩放并自动记住布局。

---

## 1. 模组设置与三大独立模块

玩家可通过以下 **3 种方式** 随时打开模组设置面板，独立开关三大模块与 AI 教练（实时生效，自动持久化至 `%APPDATA%\Sts2Trainer\settings.json`）：
- 游戏内按 **`ESC`** 暂停菜单、游戏 **设置** 界面或主菜单 **Modding** 界面右上角的 **`Sts2Trainer 模块设置`** 常驻按钮（三开关全关也随时可重新开启）；
- 任意浮层面板标题栏上的 **`设置`** 按钮；
- 任意界面按快捷键 **`F10`** 或 **`F6`**（笔记本防冲突备用键）。

设置面板内同时内置 **AI 教练总开关与配置**（公开版默认关闭 AI 教练，纯本地离线零延迟运行；开启后支持任意 OpenAI 兼容接口或本地代理，默认接口模板为 `https://api.deepseek.com/v1` + `deepseek-chat`，可直接在游戏内改接口地址、模型名、API Key，并一键点击 **`测试连通与延迟`**）：
- 关闭 AI 总开关时，所有浮层自动实时隐藏 **`问AI`** 按钮与 AI 建议区；
- **【局内】**：开启“每回合抽完牌自动问一次 AI”后，每回合开局抽牌完成（`PlayerTurnPhase.Play`）自动触发一次流式 AI 决策；**单场战斗共享同一个高信噪比 Wire Format 长上下文会话**（R1 静态档案永久命中 Prefix KV-Cache，R2+ 剔除手牌重复描述与 0 值，实时附带 `⚠机制`、`⚡遗物临界计数`、`药水满栏与EV`、`抽牌预测`、`敌人近期意图史`、`Osty/充能球` 及 `稳健/竞速双前沿`；撤销/重试/滑窗绝不丢失新卡与新药水说明）；
- **【抓牌】、【局外-事件】、【局外-路线】与【局外-火堆】**：同步注入遗物真实效果文本与 Boss 中文名，消除大模型对 StS2 新机制的猜想幻觉。

| 模块开关 | 包含子能力 | 核心机制 |
| :--- | :--- | :--- |
| **1. 【局内】(`EnableCombat`)** | 9类怪物战术 + 4级药水EV + 遗物/牌库预判 + 撤销一步 | • 接入 `Hook.ModifyDamage` / `Hook.ModifyBlock`，完整结算**覆甲、冰球、瓦解、无实体、缓冲、滑溜、硬壳、毒(无视甲)与厄运(敌回合末处决不提前免伤)、亡灵 Osty 承伤及亡语爆伤**<br>• **9 大怪物机制自动识别**（`EnemyTacticsClassifier`）：沉睡启动(乐嘉/熟睡甲虫)、满防/破甲眩晕(盛碗虫/地道虫)、首击产甲(花园幽灵鳗先大后小)、棘刺反伤(先甲后攻并走 `Block→Osty→Buffer→HP`)、漏血污染与技能惩罚、高成长竞速、千足虫 `Reattach` 禁单杀均压血、实验体多阶段与瀑布巨兽亡语、敌方无实体<br>• **4 级药水 EV 量化模型**（`PotionValueEvaluator`）：按 S/A/B/C 分级 + 房间/满栏/血线/Act/白兽雕像/添水动态算省血阈值，精准支持 `SHACKLING_POTION` / `BEETLE_JUICE` 致死救命与最小必要药水选择<br>• **遗物计数与牌库预判**（`DeckLookaheadAnalyzer`）：模拟奥利哈钢(过滤 `FAKE_` 假遗物)、钢笔尖(计数9防双重翻倍)、双节棍、手里剑/苦无/折扇、怀表、孙子兵法、颈圈；0 费过牌优先于甩费；五大角色核心能力牌按牌库协同与长战风险动态估值；非交换状态机支持 `武装+` 升级手牌、触发器前置与 `VOID_FORM` 排最后<br>• **确定性 `撤销一步`（`F7`）与 `重演本战`（`F9`）**：支持连续多步撤销与二次选牌还原 |
| **2. 【抓牌】(`EnableDraft`)** | 选牌协同排序与周期能力折现 | • 联合 `DynamicVars`、`Keywords`、`TargetType` 与完整中/英文牌面文本双源解析，并计入周期型能力牌 DCF 与战后回血协同<br>• 直接给出全部候选卡 + **跳过**的排序与每张仅 **1 行**理由 |
| **3. 【局外】(`EnableOverworld`)** | **路线分析(悬停地图高亮)** + **事件决策** + **火堆决策**（合并开关） | • **路线分析**（打开地图 `NMapScreen` 触发）：对 `ActMap` DAG 做动态规划并回溯完整路径；**鼠标悬停任意推荐分支卡片时直接在游戏地图 `TheMap` 画布上用高亮连线与光圈标出整条路线与下一步节点**<br>• **事件决策**（进入 `NEventRoom` 并监听多阶段 `StateChanged`）：解析事件选项文本，结合血量/金币/牌库大小评估收益与致死/诅咒风险<br>• **火堆决策**（进入 `NRestSiteRoom` 触发）：结合血量、路线前瞻与可升级牌池对比**休息 / 锻造 / 瓦皮 `MEND` 回复 / 举重 / 挖掘 / 遗物选项**，并支持一键 **`问AI`** |

---

## 2. 编译、部署与测试

```powershell
# 编译并自动部署 Sts2Trainer.dll + Sts2Trainer.json 到游戏 mods\Sts2Trainer\
dotnet build Sts2Trainer.sln -c Release

# 自定义 Steam 游戏目录
dotnet build Sts2Trainer.sln -c Release -p:Sts2GameDir="<你的游戏根目录>"

# 脱离游戏环境独立运行 40 组核心单元测试（覆盖地图路线回溯/状态诅咒惩罚/免费攻击计次/瓦皮/9类怪物机制/4级药水EV/多轮AI）
dotnet test tests/Sts2Trainer.Tests/Sts2Trainer.Tests.csproj -c Release --verbosity normal
```

---

## 3. 模块化目录结构（后续按块独立迭代）

```text
src/
├── Sts2Trainer.Core/                       # 纯 C# 算法核心（零游戏依赖，可离线单测）
│   ├── CombatModels.cs                     # 【局内/公共】快照、Osty/充能球/药水/遗物/全量Power/路径前瞻模型
│   ├── CombatAiSession.cs                  # 【局内 AI】高信噪比 Wire Format 多轮会话（R1静档 + 增量 + 撤销/滑窗安全）
│   ├── EnemyTacticsClassifier.cs           # 【局内】9 大类 StS2 怪物机制自动分类、竞速压迫度与警示生成
│   ├── DeckLookaheadAnalyzer.cs            # 【局内】8 维全牌库画像、抽牌堆前瞻与五大角色核心引擎能力协同估值
│   ├── PotionValueEvaluator.cs             # 【局内】4 级药水 EV 量化模型与多乘子动态省血阈值
│   ├── CombatDamageCalculator.cs           # 【局内】毒无视甲/厄运后置/Osty承伤/覆甲/瓦解/缓冲/无实体/滑溜/硬壳/亡语
│   ├── TurnPlanSolver.cs                   # 【局内】斩杀优先 + 9类怪物机制 + 遗物计数 + 过牌EV + 非交换状态机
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
