# HybridForgeMod · 混锻（Bannerlord Mod）

打破原版锻造模板限制：全部配件跨类混搭、槽位可留空、自由组合用法 / 特性 / 挂载与配方库；v1.2.0 新增「远程混锻」——用同一套配件造箭矢 / 弩矢，火罐、葡萄弹头远程与近战都能用。

## 这是什么

- **全配件跨类混搭 & 四槽自由留空**：刀身、护手、手柄、配重打破武器分类限制自由组合（含 DLC 注入的新配件），四个槽位都允许留空（总重不能为零）；悬停原生配件会提示「原本用于：……」。
- **「混锻配置」面板**：13 条可见用法（单手持剑 / 纯挥 / 纯刺、双手 / 纯刺 / 纯挥、长杆宽握 / 长杆单手、骑枪冲刺 / 架矛、投掷斧 / 标枪 / 飞刀）按勾选顺序组合，同组互斥项二选一；7 项武器特性（破盾、击倒、击落（刺）、击落（挥）、破防、民用、隐蔽）独立叠加；挂载位置可选不指定 / 左腰 / 右腰 / 背上。
- **多用法实战切换**：第 1 条（主用法）决定初始握持，其余用法战斗中按 X 切换；被动特性（骑枪冲刺 / 架矛）自动排到主动用法之后，不会占主用法位；长杆（宽握）空手自动双手、配盾自动转单手刺；旧存档里锻好的冲刺 / 架矛武器读档后自动恢复撞击伤害。
- **配方库与投掷数量**：以投掷为主用法时造出来是真正的一叠投掷武器，面板可选 1 / 2 / 3 / 4 / 6 / 8 根；配方库支持保存、加载、重命名、删除，跨存档保留；每把造好的混锻武器独立记住用法顺序、特性、挂载位置与叠数。
- **远程混锻（v1.2.0）**：在「混锻」旁新增「远程混锻」，四个部位默认空，面板选弓（箭矢）/ 弩（弩矢）与弹药数 30 / 35 / 40 / 45 / 50，造出来是可装填的一摞弹药；伤害类型跟刀身走；弓只能装填箭矢、弩只能装填弩矢。
- **火罐 / 葡萄弹头**：刀身列表最前两件工程器械头，远程、近战与投掷都能用；火罐命中爆炸（近战砍中同样爆炸，带火焰粒子与音效），葡萄弹带钝击、可击倒穿盾。

## 兼容的游戏版本

`v1.3.15` / `v1.4.5` / `v1.4.6` / `v1.4.7` / `v1.4.8` / `v1.5.7`

同一份源码编译出**六个** dll，放在 `bin\Win64_Shipping_Client\`，由 `Bannerlord.ModuleLoader`（`Bannerlord.ModuleLoader.MixForge.dll`）按你的游戏版本自动加载 —— **不要手动删其中任何一个**，删了会导致加载失败。

## 前置 Mod

`Bannerlord.Harmony` · `Bannerlord.ButterLib` · `Bannerlord.UIExtenderEx` · `Bannerlord.MBOptionScreen`（MCM v5）

`Packaging\SubModule.xml` 另依赖游戏原生模块 `Native` / `SandBoxCore` / `Sandbox` / `StoryMode`。缺任何一个前置，游戏启动时会直接报缺模块。

## 安装

1. 把 `HybridForgeMod` 文件夹放进 `Mount & Blade II Bannerlord\Modules\`。
2. 在启动器里确认上面四个前置都已启用（加载顺序由模块依赖声明决定，一般无需手动调整）。
3. ⚠️ **dll 只在游戏启动时读一次**：更新后必须**完全退出游戏再启动**（读档 / 重开面板都不算）。

## 编译

| 项 | 要求 |
|---|---|
| 语言 / 框架 | C# 7.3 / .NET Framework 4.8 |
| 参考 DLL | **仓库不含游戏 DLL**；需自建 `..\..\版本参考DLL\v1.3`、`v1.4`、`v1.5` 三个目录（`RefDllDir` 以仓库根再向上一级为基准） |
| 工程 | `Projects\HybridForgeMod_v1.3.15 / v1.4.5 / v1.4.6 / v1.4.7 / v1.4.8 / v1.5.7.csproj` |
| 产物 | `BuildOutput\ReleasePack\bin\Win64_Shipping_Client\HybridForgeMod.v<版本>.dll` |

三个容易踩的点：

1. **参考目录名不带小版本**：v1.3.15 用 `版本参考DLL\v1.3`，v1.4.x 用 `v1.4`，**v1.5.7 用 `v1.5`**。
2. `RefDllDir` 写的是 `..\..\版本参考DLL\...`，MSBuild 按 csproj 所在目录 `Projects\` 解析 ⇒ 落在**仓库根的上一级**目录（与仓库同级）。
3. 「自备游戏安装」不等于能直接编：游戏 DLL 分散在 `bin\Win64_Shipping_Client`、`Modules\Native`、`Modules\SandBox` 等处，要按各 csproj 的 `<HintPath>` 补进上面三个参考目录。

命令示例：

```powershell
foreach ($v in 'v1.3.15','v1.4.5','v1.4.6','v1.4.7','v1.4.8','v1.5.7') {
  MSBuild "Projects\HybridForgeMod_$v.csproj" /t:Rebuild /p:Configuration=Release /p:Platform=x64
}
```

> 建议每次全量重编前先删 `BuildOutput\` 与 `Projects\obj\`，避免增量编译漏编某些版本。

## 兼容性

可与 `SmithMod`（锻造扩展）和 `SmithModAffix`（装备词缀）一起使用：混锻武器在 SmithMod 里可以正常熔炼、重铸与按用法区分堆叠，也能正常获得 SmithModAffix 的随机词缀。

## 反馈问题

请用仓库的 **Issue** 模板（先搜一下有没有重复），务必带上：

- Mod 版本（启动器里显示的版本号）
- 日志：`Modules\HybridForgeMod\logs\HybridForgeMod.log`，以及 `C:\ProgramData\Mount and Blade II Bannerlord\logs\rgl_log_*.txt`
- 若崩溃：`Modules\HybridForgeMod\logs\HybridForgeMod_crash.log` 与 `native_crash.log`
- 复现步骤：做了什么 → 看到什么 → 期望什么
- 你的 Mod 列表（尤其是同样改锻造 / 武器 / 物品的 Mod）

> 排查前建议先在 MCM「开发者选项 → 调试日志总开关」打开详细日志（默认关闭）。

## 想参与开发

读 [`CONTRIBUTING.md`](CONTRIBUTING.md)。共创先选路——**子 Mod（以 HybridForgeMod 为前置、与官方共存）**还是**衍生版（修改本体、与官方不共存）**；版本号写法、GitHub 仓库做法、Fork/PR 说明见 [`CO-CREATION.md`](CO-CREATION.md)。外部贡献者可以只改一小块而不碰全局 —— 文档里写清了哪些能改、哪些要先问。

## 仓库里的二进制文件

`packages\Newtonsoft.Json*\`（csproj 用 HintPath 引用）与 `LoaderLib\Bannerlord.ModuleLoader.MixForge.dll`（按游戏版本加载对应 dll 的 loader）是**编译 / 运行必需**，刻意留在仓库里以保证「clone 下来就能编、装上就能跑」。

它们不是本项目的原创代码，各自遵循原始许可（清单与版本见 [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md)）；游戏本体 DLL 与反编译源码**不在本仓库**。

## 许可

**MIT License** —— 允许使用、修改、分发、再分发与商用（保留署名、版权声明与许可文件）。

完整条款见 [`LICENSE`](LICENSE)，大白话说明见 [`LICENSE-FAQ.md`](LICENSE-FAQ.md)。

**署名与致谢**：二次发布 / 整合时请在 mod 简介与展示场合加一节「致谢」，注明原作者「巴旦尼亚费奥纳总冠军（xyuan61）」与原项目链接（社区约定，非 MIT 法律条件）；详见 [`NOTICE.md`](NOTICE.md)。


## 链接

- 官网：https://xyuan61.top/hybrid-forge.html
- B 站：https://space.bilibili.com/3493265775003723
- 爱发电：https://ifdian.net/a/XYuan61
- QQ 群：https://qm.qq.com/q/MXOFWuPisI

## 元信息

| 项 | 内容 |
|---|---|
| 作者 | 巴旦尼亚费奥纳总冠军（xyuan61）、小轩、小烬、小辕、小汐 |
| 当前版本 | v1.2.0 |
| 下载 | 官网 |
| 许可 | MIT |
