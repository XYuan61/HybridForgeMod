using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace HybridForgeMod
{
    /// <summary>
    /// 【配方库】（B6）—— 把「用法列表 + 特性 + 握法」这套选择存成**命名配方**，
    /// 跨武器 / 跨战役复用。
    ///
    /// 【为什么配方存文件、武器实例存存档】
    ///   配方是**玩家自己的偏好**（跟角色/存档无关）⇒ 存 mod 自己的 `Configs\presets.json`，
    ///   新开战役也能一键套用；而"每把武器实际用了哪几条用法"是**存档数据**，
    ///   由 `HybridForgeModUsageStorePatch` 保存（见该文件）。
    ///
    /// 【落点】`&lt;游戏目录&gt;\Modules\HybridForgeMod\Configs\presets.json`
    ///   由**本 dll 自身位置**上溯定位（与日志门面同一套手法），取不到才退回 `BasePath`。
    ///   ⚠️ 目录不可写 / 解析失败 ⇒ **只 `Warn`，绝不抛、绝不静默**（当次运行就只用内存里的配方）。
    ///
    /// 【原子写】先写 `presets.json.tmp` 再替换 —— 写一半崩掉不会把原文件弄坏。
    /// </summary>
    internal static class HybridForgeModPresetStore
    {
        private const string LogTag = "配方";
        private const string ConfigFolderName = "Configs";
        private const string PresetFileName = "presets.json";
        private const int FormatVersion = 1;
        private const string GameDocsFolder = "Mount and Blade II Bannerlord";
        private const string ModFolderName = "HybridForgeMod";

        /// <summary>解析结果缓存（定位一次就定下来；失败时也缓存 null 以免每次读盘都重试）</summary>
        private static string _resolvedPath;
        private static bool _resolvedOnce;

        /// <summary>一条配方：五个下拉的选择原样记下来</summary>
        internal sealed class Preset
        {
            [JsonProperty("name")]
            internal string Name;

            [JsonProperty("class")]
            internal string Class;

            [JsonProperty("main")]
            internal string Main;

            [JsonProperty("sub")]
            internal string Sub;

            /// <summary>
            /// 【B8】整份「已选用法」列表（**顺序 = 优先级**）。
            /// 旧配方没有这一项 ⇒ 套用时从 `Main` / `Sub` / `Trait` 折出来（`TryGetBlocks`），
            /// 所以**不升 `FormatVersion`**、旧 `presets.json` 原样可读。
            /// </summary>
            [JsonProperty("blocks", NullValueHandling = NullValueHandling.Ignore)]
            internal string[] Blocks;

            [JsonProperty("trait")]
            internal string Trait;

            [JsonProperty("grip")]
            internal int Grip;

            /// <summary>
            /// 一次产出的根数（投掷武器用）。
            /// 0 = 旧配方没存这一项 ⇒ 套用时**不动**当前数量，保持玩家手选的值。
            /// </summary>
            [JsonProperty("count")]
            internal int Count;

            /// <summary>
            /// 勾选的特性 key 列表（7 个：bonus_shield / knockdown / dismount / hook / crush / civilian / stealth）。
            /// null 或空 = 旧配方 ⇒ 套用时不动当前勾选。
            /// </summary>
            [JsonProperty("features", NullValueHandling = NullValueHandling.Ignore)]
            internal string[] Features;

            /// <summary>给下拉显示用的一行摘要（不参与存储）</summary>
            internal string Summary()
            {
                var sb = new StringBuilder();
                sb.Append(string.IsNullOrEmpty(Class) ? "?" : Class);
                sb.Append("｜");
                if (Blocks != null && Blocks.Length > 0)
                {
                    for (int i = 0; i < Blocks.Length; i++)
                    {
                        if (i > 0) sb.Append(" + ");
                        sb.Append(Blocks[i]);
                    }
                }
                else
                {
                    sb.Append(string.IsNullOrEmpty(Main) ? "?" : Main);
                    if (!string.IsNullOrEmpty(Sub)) sb.Append(" + ").Append(Sub);
                }
                if (!string.IsNullOrEmpty(Trait)) sb.Append(" ❖").Append(Trait);
                if (Grip > 0) sb.Append(" ✋").Append(Grip);
                if (Count > 0) sb.Append(" ×").Append(Count);
                return sb.ToString();
            }

            /// <summary>
            /// 取出这条配方的「已选用法」列表：优先 `Blocks`（B8 新格式），
            /// 否则按旧格式折成 `[main] (+ sub) (+ trait)`。**永不返回 null**。
            /// </summary>
            internal List<string> TryGetBlocks()
            {
                var keys = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                if (Blocks != null)
                {
                    for (int i = 0; i < Blocks.Length; i++)
                    {
                        if (string.IsNullOrEmpty(Blocks[i]) || seen.Contains(Blocks[i])) continue;
                        seen.Add(Blocks[i]);
                        keys.Add(Blocks[i]);
                    }
                }
                if (keys.Count == 0)
                {
                    if (!string.IsNullOrEmpty(Main) && !seen.Contains(Main))
                    {
                        seen.Add(Main);
                        keys.Add(Main);
                    }
                    if (!string.IsNullOrEmpty(Sub) && !seen.Contains(Sub))
                    {
                        seen.Add(Sub);
                        keys.Add(Sub);
                    }
                }
                if (!string.IsNullOrEmpty(Trait) && !seen.Contains(Trait))
                {
                    keys.Add(Trait);
                }
                return keys;
            }
        }

        /// <summary>磁盘上的文件结构</summary>
        private sealed class PresetFile
        {
            [JsonProperty("version")]
            internal int Version = FormatVersion;

            [JsonProperty("presets")]
            internal List<Preset> Presets = new List<Preset>();
        }

        private static readonly List<Preset> _presets = new List<Preset>();
        private static bool _loaded;
        private static bool _writable = true;

        /// <summary>当前内存里的配方（按文件顺序）</summary>
        internal static IReadOnlyList<Preset> All
        {
            get { return _presets; }
        }

        /// <summary>配方库是否可落盘（false ⇒ 只能在本次运行内有效，UI 上会提示）</summary>
        internal static bool Writable
        {
            get { return _writable; }
        }

        /// <summary>首次使用时从磁盘载入（幂等；失败只 Warn）</summary>
        internal static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;

            try
            {
                string path = ResolvePath();
                if (string.IsNullOrEmpty(path))
                {
                    _writable = false;
                    HybridForgeModDebug.Warn(LogTag, "定位不到 mod 目录 ⇒ 配方只在本局内存里有效（不会落盘）");
                    return;
                }
                if (!File.Exists(path))
                {
                    HybridForgeModDebug.Info(LogTag, "还没有配方文件（首次使用会自动创建）：" + path);
                    return;
                }

                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrEmpty(json))
                {
                    return;
                }

                PresetFile file = JsonConvert.DeserializeObject<PresetFile>(json);
                if (file == null || file.Presets == null)
                {
                    HybridForgeModDebug.Warn(LogTag, "配方文件解析为空（按空配方库处理）：" + path);
                    return;
                }
                if (file.Version != FormatVersion)
                {
                    HybridForgeModDebug.Warn(LogTag, "配方文件版本 " + file.Version
                        + " 与当前 " + FormatVersion + " 不一致（按当前格式读取，可能丢字段）");
                }

                _presets.Clear();
                for (int i = 0; i < file.Presets.Count; i++)
                {
                    Preset p = file.Presets[i];
                    if (p == null || string.IsNullOrEmpty(p.Name)) continue;
                    _presets.Add(p);
                }
                HybridForgeModDebug.Info(LogTag, "已载入配方 " + _presets.Count + " 条｜" + path);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "读配方文件失败（按空配方库处理，只影响本次运行）：" + e.Message);
            }
        }

        /// <summary>
        /// 保存（同名覆盖，没有则追加）并落盘。返回最终落定的配方。
        /// ⚠️ 落盘失败**不影响内存里的配方**（本次运行仍可用）。
        /// </summary>
        internal static Preset Save(string name, string classId, string main, string sub, string trait, int grip, int count = 0, string[] features = null)
        {
            var blocks = new List<string>();
            if (!string.IsNullOrEmpty(main)) blocks.Add(main);
            if (!string.IsNullOrEmpty(sub)) blocks.Add(sub);
            if (!string.IsNullOrEmpty(trait)) blocks.Add(trait);
            return Save(name, classId, blocks, grip, count, features);
        }

        /// <summary>
        /// 【B8】按整份「已选用法」列表保存（面板用）。
        /// `blocks` 的**顺序就是优先级**；`Main` / `Sub` / `Trait` 三个旧字段由它派生，
        /// 保证旧版游戏读这份文件时仍能看懂前两条。
        /// </summary>
        internal static Preset Save(string name, string classId, IList<string> blocks, int grip, int count = 0, string[] features = null)
        {
            EnsureLoaded();

            string[] arr = blocks == null ? new string[0] : ToArrayDistinct(blocks);
            string main = arr.Length > 0 ? arr[0] : null;
            string sub = arr.Length > 1 ? arr[1] : null;

            string trait = null;
            for (int i = 0; i < arr.Length; i++)
            {
                HybridForgeModProfileTable.Profile p;
                if (HybridForgeModProfileTable.TryGet(arr[i], out p) && p != null && p.IsTrait)
                {
                    trait = arr[i];
                    break;
                }
            }

            var preset = new Preset
            {
                Name = string.IsNullOrEmpty(name) ? BuildAutoName(classId, main) : name,
                Class = classId,
                Main = main,
                Sub = sub,
                Blocks = arr,
                Trait = trait,
                Grip = grip,
                Count = count,
                Features = (features != null && features.Length > 0) ? features : null
            };

            return Upsert(preset);
        }

        private static Preset Upsert(Preset preset)
        {
            int existing = -1;
            for (int i = 0; i < _presets.Count; i++)
            {
                if (string.Equals(_presets[i].Name, preset.Name, StringComparison.Ordinal))
                {
                    existing = i;
                    break;
                }
            }
            if (existing >= 0)
            {
                _presets[existing] = preset;
                HybridForgeModDebug.Always(LogTag, "配方已覆盖：" + preset.Name + "｜" + preset.Summary());
            }
            else
            {
                _presets.Add(preset);
                HybridForgeModDebug.Always(LogTag, "配方已保存：" + preset.Name + "｜" + preset.Summary());
            }

            WriteToDisk();
            return preset;
        }

        private static string[] ToArrayDistinct(IList<string> blocks)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < blocks.Count; i++)
            {
                string key = blocks[i];
                if (string.IsNullOrEmpty(key) || seen.Contains(key)) continue;
                seen.Add(key);
                list.Add(key);
            }
            return list.ToArray();
        }

        /// <summary>按名字找配方（找不到返回 null）</summary>
        internal static Preset Find(string name)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(name)) return null;
            for (int i = 0; i < _presets.Count; i++)
            {
                if (string.Equals(_presets[i].Name, name, StringComparison.Ordinal)) return _presets[i];
            }
            return null;
        }

        /// <summary>
        /// 【B11 修3】给配方改名（面板「改名」按钮用）。维护者 2026-10-28：「配方不能命名」。
        /// ⚠️ **名字是配方的唯一键**（`Upsert` / `Delete` / `Find` 全按名字匹配）⇒ 改名必须查重名。
        /// </summary>
        internal static bool Rename(string oldName, string newName)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(oldName))
            {
                return false;
            }
            if (string.IsNullOrEmpty(newName))
            {
                return false;
            }
            newName = newName.Trim();
            if (newName.Length == 0)
            {
                return false;
            }
            if (string.Equals(oldName, newName, StringComparison.Ordinal))
            {
                return true;
            }
            if (Find(newName) != null)
            {
                HybridForgeModDebug.Warn(LogTag, "已有同名配方「" + newName + "」⇒ 改名取消");
                return false;
            }
            Preset target = Find(oldName);
            if (target == null)
            {
                return false;
            }
            target.Name = newName;
            WriteToDisk();
            HybridForgeModDebug.Always(LogTag, "配方已改名：" + oldName + " → " + newName);
            return true;
        }

        /// <summary>「保存配方」输入框的默认名（=`类型·首条`），与自动命名保持同一套口径</summary>
        internal static string SuggestName(string classId, string main)
        {
            return BuildAutoName(classId, main);
        }

        /// <summary>【B8】删除一条配方（面板「删除配方」按钮用）。返回是否真的删掉了。</summary>
        internal static bool Delete(string name)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            for (int i = 0; i < _presets.Count; i++)
            {
                if (string.Equals(_presets[i].Name, name, StringComparison.Ordinal))
                {
                    _presets.RemoveAt(i);
                    WriteToDisk();
                    HybridForgeModDebug.Always(LogTag, "配方已删除：" + name);
                    return true;
                }
            }
            HybridForgeModDebug.Warn(LogTag, "要删除的配方不存在：" + name);
            return false;
        }

        /// <summary>自动命名：`类型·主`（同名会覆盖，所以玩家不必起名也能用；类型来自旧的 class 字段）</summary>
        private static string BuildAutoName(string classId, string main)
        {
            string c = string.IsNullOrEmpty(classId) ? "?" : classId;
            string m = string.IsNullOrEmpty(main) ? "?" : main;
            return c + "·" + m;
        }

        private static void WriteToDisk()
        {
            try
            {
                string path = ResolvePath();
                if (string.IsNullOrEmpty(path))
                {
                    _writable = false;
                    return;
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var file = new PresetFile { Version = FormatVersion, Presets = _presets };
                string json = JsonConvert.SerializeObject(file, Formatting.Indented);

                // ⚠️ 原子写：先写 tmp 再替换，避免"写一半崩了"把原文件弄坏
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(tmp, path);
                _writable = true;
            }
            catch (Exception e)
            {
                _writable = false;
                HybridForgeModDebug.Warn(LogTag,
                    "配方落盘失败（本次运行仍可用，重启后可能丢）：" + e.Message);
            }
        }

        /// <summary>
        /// 【B11】定位配方文件 —— 改成**游戏用户目录**（与 SmithMod 的 `user_recipes.json` 同一套），
        /// 目的：**覆盖更新 mod 时配方不丢**（原先写在 `Modules\HybridForgeMod\Configs\` 里）。
        ///   目标：`&lt;文档&gt;\Mount and Blade II Bannerlord\Configs\HybridForgeMod\presets.json`
        ///   定位：先问 `Common.PlatformFileHelper`（玩家把"文档"重定向到别的盘也跟着走），
        ///         失败才退 `Environment.SpecialFolder.Personal`。
        /// ⚠️ 首次：新位置没有、**旧位置**有 ⇒ 自动复制一次（**旧文件保留不删**，方便回退旧版 mod）。
        /// ⚠️ 结果缓存（`_resolvedOnce`）：只解析一次，避免每次读写都问平台层。
        /// </summary>
        private static string ResolvePath()
        {
            if (_resolvedOnce)
            {
                return _resolvedPath;
            }
            _resolvedOnce = true;

            string target = null;
            try
            {
                string root = GetUserDocumentsRoot();
                if (!string.IsNullOrEmpty(root))
                {
                    string dir = Path.Combine(root, ConfigFolderName, ModFolderName);
                    Directory.CreateDirectory(dir);
                    target = Path.Combine(dir, PresetFileName);
                    MigrateLegacyPresets(target);
                }
            }
            catch (Exception ex)
            {
                HybridForgeModDebug.Warn(LogTag, "用户目录配方路径解析失败（回退到 mod 目录）：" + ex.Message);
                target = null;
            }

            if (string.IsNullOrEmpty(target))
            {
                target = ResolveLegacyPath();
            }

            _resolvedPath = target;
            if (!string.IsNullOrEmpty(target))
            {
                // Always 级：这是"我的配方到底存在哪"的唯一证据，排查时必须有
                HybridForgeModDebug.Always(LogTag, "配方文件位置：" + target);
            }
            return target;
        }

        /// <summary>游戏用户文档根（`…\Documents\Mount and Blade II Bannerlord`）</summary>
        private static string GetUserDocumentsRoot()
        {
            try
            {
                TaleWorlds.Library.IPlatformFileHelper helper = TaleWorlds.Library.Common.PlatformFileHelper;
                if (helper != null)
                {
                    var dir = new TaleWorlds.Library.PlatformDirectoryPath(TaleWorlds.Library.PlatformFileType.User, "");
                    var file = new TaleWorlds.Library.PlatformFilePath(dir, "");
                    string full = helper.GetFileFullPath(file);
                    if (!string.IsNullOrEmpty(full))
                    {
                        string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        if (!string.IsNullOrEmpty(trimmed))
                        {
                            return trimmed;
                        }
                    }
                }
            }
            catch
            {
                // 平台层不可用 ⇒ 走下面的兜底，不抛
            }

            string docs = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            if (string.IsNullOrEmpty(docs))
            {
                return null;
            }
            return Path.Combine(docs, GameDocsFolder);
        }

        /// <summary>
        /// 从**旧位置**（`Modules\HybridForgeMod\Configs\presets.json`）把配方搬过来一次。
        /// ⚠️ 只在「新文件不存在」时搬；旧文件**保留**（回退旧版 mod 还能读）。
        /// </summary>
        private static void MigrateLegacyPresets(string newPath)
        {
            try
            {
                if (File.Exists(newPath))
                {
                    return;
                }
                string legacy = ResolveLegacyPath();
                if (string.IsNullOrEmpty(legacy) || !File.Exists(legacy))
                {
                    return;
                }
                string json = File.ReadAllText(legacy, Encoding.UTF8);
                if (string.IsNullOrEmpty(json))
                {
                    return;
                }
                File.WriteAllText(newPath, json, new UTF8Encoding(false));
                HybridForgeModDebug.Always(LogTag, "已把旧配方迁到用户目录（旧文件保留）：" + legacy + " → " + newPath);
            }
            catch (Exception ex)
            {
                HybridForgeModDebug.Warn(LogTag, "旧配方迁移失败（不影响本次使用）：" + ex.Message);
            }
        }

        /// <summary>旧落点（`…\Modules\HybridForgeMod\Configs\presets.json`）：只给「迁移」与「兜底」用</summary>
        private static string ResolveLegacyPath()
        {
            try
            {
                string asmPath = typeof(HybridForgeModPresetStore).Assembly.Location;
                if (!string.IsNullOrEmpty(asmPath))
                {
                    string binDir = Path.GetDirectoryName(asmPath);          // …\bin\Win64_Shipping_Client
                    if (!string.IsNullOrEmpty(binDir))
                    {
                        string binRoot = Path.GetDirectoryName(binDir);      // …\bin
                        if (!string.IsNullOrEmpty(binRoot))
                        {
                            string modRoot = Path.GetDirectoryName(binRoot); // …\Modules\HybridForgeMod
                            if (!string.IsNullOrEmpty(modRoot))
                            {
                                return Path.Combine(modRoot, ConfigFolderName, PresetFileName);
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            try
            {
                return Path.Combine(TaleWorlds.Library.BasePath.Name, "Modules",
                    HybridForgeModLogFileModuleFolder, ConfigFolderName, PresetFileName);
            }
            catch
            {
            }

            return null;
        }

        /// <summary>兜底用的模块文件夹名（与 `HybridForgeModLogFile` 保持一致）</summary>
        private const string HybridForgeModLogFileModuleFolder = "HybridForgeMod";
    }
}
