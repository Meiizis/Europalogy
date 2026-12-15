# Europalogy

给《潜渊症》服主和玩家的本地诊断工具。首版以 Windows、游戏 1.15.38.1 和 Home & Harbor 1.29.3.1 为实测基线。已有模组无需接入新接口。扫描器无需启动游戏，两个可选插件使用官方 C# 插件服务，均不依赖 LuaCs。

| 工具 | 能解决的问题 | 验证边界 |
| --- | --- | --- |
| `europa scan` | 哪些包在配置中被选中，哪个文件定义了工作站或氧气罐，依赖和排序是否可疑 | 本地清单与 Item XML |
| `europa diff` | 两次快照之间新增、删除或修改了哪些物品定义 | 以包和标识符为单位，对比 XML 摘要 |
| BotInspector | Bot 当前做什么，所在舱室有没有火，补给分布如何 | 按需查询，需在游戏内复测 |
| FireDistance | 修正视野外火情距离计算使用错误横坐标的情况 | 仅 1.15.38.1，独立实验插件 |

[哨站问题复测表](docs/outpost-ai.md)覆盖补给、寻路、灭火、窜窜怪、反应堆和工作站。提交新问题时可以用 [反馈模板](.github/ISSUE_TEMPLATE/bot-report.md)。

## 扫描

需要 .NET 8 SDK。在 PowerShell 中打开项目目录，把示例路径改为实际安装目录。

```powershell
$game = 'D:\SteamLibrary\steamapps\common\Barotrauma'
dotnet build src/Europalogy.Cli -c Release
$cli = '.\src\Europalogy.Cli\bin\Release\net8.0\europa.dll'
dotnet $cli scan --game $game --output artifacts/before
```

从游戏目录向上定位同一 Steam 库的 `workshop/content/602960`。其他布局请传入 `--workshop <目录>`。若配置引用了 AppData 中的游戏副本，加上 `--staged "$env:LOCALAPPDATA\Daedalic Entertainment GmbH\Barotrauma\WorkshopMods\Installed"`。仅检查被配置选中的暂存副本。省略 `--output` 会在 `artifacts` 下新建时间戳目录。

读取 `report.md` 查看当前配置和候选覆盖。保留 `snapshot.json`，游戏或模组更新后再扫描一次。

```powershell
dotnet $cli scan --game $game --output artifacts/after
dotnet $cli diff artifacts/before/snapshot.json artifacts/after/snapshot.json
```

- **返回码**　0 表示读取完成，仍可能有依赖提示。1 表示参数、配置或写入失败。2 表示报告不完整，先处理读取提示再比较。
- **启用状态**　依据 `config_player.xml` 的清单路径，下载列表、服务器实况和历史存档可能不同。只按已选包判断依赖条件。未选包中的同名物品只作候选。清单中名称、Workshop ID 和 DLC App ID 可以任选一个匹配，两种身份指向不同包时会提示复核。见[官方依赖文档](https://regalis11.github.io/BaroModDoc/Intro/ContentPackageDependencies.html)。
- **检查范围**　读取清单中的 Item 文件，排除背包和配方内的嵌套引用。报告保留显式 Override、变体来源和行号，未还原继承后的最终运行时对象。仅比较直接定义，无法诊断所有 Lua、C#、动画或物理行为。换目录、改条件、改属性顺序也可能导致差异。
- **本地数据**　扫描器不运行模组、不写入输入目录、不联网。报告含模组名、局部路径、标识符和摘要，分享前请复核。请勿上传游戏文件、存档、整份配置或私人日志。

## 构建可选插件

在受信任的 Windows 游戏安装上构建。测试另需 Python 3.10+，不需要第三方 Python 包。

```powershell
.\build.ps1 -Test
.\build.ps1 -GameDir $game -Test
```

第一条只构建和测试扫描器。第二条另外构建客户端与专服插件，加载本机游戏程序集，在独立测试进程检查命令注册、距离排序、HarmonyX 补丁应用及卸载。测试不会启动游戏或联机。

构建输出在 `artifacts/plugins-时间戳`。每个子目录都是独立内容包，内含两个 XML 清单和两个自编译的 Windows DLL。构建脚本不会部署。若要实测，将所需包的整个子目录复制到测试用游戏的 `LocalMods`，在游戏内核对并启用，使用战役副本。先单独启用 BotInspector 留基线，再加 FireDistance 进行对照。移除时停用相应内容包并重启测试会话。插件具有游戏进程权限，应先检查来源，见[官方插件说明](https://regalis11.github.io/BaroModDoc/Plugins/WhatArePlugins.html)。

### BotInspector

在单机 F3 控制台或专服本地控制台调用。多人客户端不接受查询，命令不转发到服务器。没有逐帧扫描、网络上报或自动修改 AI 的逻辑。每次最多显示 40 行详情。

| 命令 | 输出 |
| --- | --- |
| `ep_bots`、`ep_bots 123` | 所有人形 Bot 或指定实体的舱室、相对位置、攀爬状态、火源数、等待计时、命令和最多六层当前任务及优先级 |
| `ep_supplies`、`ep_supplies 45` | 按舱室或指定舱室汇总氧源、灭火器和反应堆燃料 |

`nonempty`、`full`、`raw>=100` 和 `held` 分别统计状态值大于零、百分比至少 100、原始值至少 100 和由角色持有。计数会重叠，无法证明 Bot 可以拿到某个物品。比较坐标时请确认 Bot 在同一载体上。

### FireDistance

仅当版本和目标指令序列匹配且没有其他转译器时，才尝试将一处横坐标读取从 Y 改成 X。通过官方 [IHarmonyProvider](https://regalis11.github.io/BaroModDoc/Plugins/Services/IHarmonyProvider.html) 注册。没有重写寻路、接管灭火或调整其他命令的优先级。查看控制台的 enabled、skipped 或 failed 消息。保持单独启用、单独回退。
