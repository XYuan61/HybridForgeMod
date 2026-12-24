using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 【方案乙】给每把混锻武器**独立存档它自己的用法** —— 修「读档后旧武器被"当前选择"改写」。
    ///
    /// 【为什么必须自己存】（全部反编译核实，详见 `内部方案文档\规划_武器用法独立存档_方案乙.md`）
    ///   · 原生存档**只存 3 样**：配件组合 / 名字 / 文化（`CraftingCampaignBehavior.CraftedItemInitializationData`
    ///     的 `[SaveableField(10/20/30)]`）；
    ///   · 而"用法"（`ItemObject.Weapons`）**没有 SaveableField**，是"配件 + 模板"的**派生结果**；
    ///   · 读档时 `InitializeCraftedItemData()` 会**逐把重建**（走 `Crafting.InitializePreCraftedWeaponOnLoad`），
    ///     而我们的"选择"正是靠**改模板清单**实现的 ⇒ 重算出来的用法就跟着"当前选择"跑了
    ///     （实测：17 把混锻武器全被压成 `OneHandedSword`，投掷用法全灭）。
    ///   ⇒ 所以要让武器保持原样，只能**把它的用法也存下来**。
    ///
    /// 【时机】（`Campaign.cs` 链条，ForgeLibraryMod 已核对过）
    /// ```
    /// L1433  LoadBehaviorData()            ← 我们的 SyncData Prefix 在这里读写自己的数据
    /// L1436  OnBeforeNonReadyObjectsDeleted()
    /// L1438      → InitializeCraftedItemData() 逐把重建  ← 我们在这里按存档记录切换清单
    /// L1442  UnregisterNonReadyObjects()
    /// ```
    ///
    /// 【两个挂点】
    ///   ① `CraftingCampaignBehavior.SyncData` 的 **Prefix**：
    ///      ⚠️ 必须放 Prefix —— `ref T` 是**按引用登记、之后才真正序列化**，在 Postfix 里改数据写不进去
    ///      （ForgeLibraryMod 实测过这条）。保存前先把"活着的武器"的用法抄进 map，再 `SyncData` 写/读。
    ///      写与读**同一个调用点** ⇒ 存档流顺序天然一致。
    ///   ② `Crafting.InitializePreCraftedWeaponOnLoad` 的 **Prefix/Postfix**：
    ///      这个方法是 **public static**，参数里同时有 `itemObject`（查表的 StringId）与 `craftedData`（校验指纹），
    ///      而且它是**逐把调用**的 ⇒ 逐把"临时切换清单 → 重建 → 立刻还原"，互不干扰。
    ///
    /// ⚠️ **只"填开"存档记录的那几个是不够的**：重建时引擎遍历**全部 36 个**描述符，
    ///    而"当前选择"的那几个清单是满的、**同样会命中**这把武器 ⇒ 结果会混进多余的用法。
    ///    ⇒ 所以这里做的是**整表切换**：该开的开、该关的关，重建完再恢复。
    /// ⚠️ 没有记录的武器（本功能上线前造的）⇒ 什么都不做，维持现状 —— **已知且已接受的边界**。
    /// ⚠️ 异常一律吞掉并放行 —— 用法记不上顶多退回"被覆盖"，绝不能让读档流程崩。
    /// </summary>
    internal static class HybridForgeModUsageStorePatch
    {
        private const string HarmonyId = "HybridForgeMod.UsageStore";

        /// <summary>存档键（自己起的，与原生那些 `_xxx` 不冲突）</summary>
        private const string MapKey = "hybridforge_usage_map";

        /// <summary>记录里的分隔符：`指纹|id;id;id`</summary>
        private const char PartSeparator = '|';
        private const char IdSeparator = ';';

        private static Harmony _harmony;

        /// <summary>
        /// 武器 StringId → `"&lt;WeaponDesign.HashedCode&gt;|&lt;描述符id&gt;;&lt;描述符id&gt;…"`
        /// ⚠️ 用 `Dictionary` 而不是"一个大字符串"：原生存档器对**单个字符串**用 `WriteShort`
        ///    ⇒ 单值上限 32767 字节；字典的每个元素各自独立写，天然安全。
        /// </summary>
        private static Dictionary<string, string> _usageMap = new Dictionary<string, string>();

        // ══════════ 【B13】挂载位置：**跟着每把武器走** ══════════
        //
        // 为什么要单独一张 map 而不是塞进 `_usageMap` 的记录串里：
        //   ① 记录串是 `指纹|id;id;id`，往里塞字段要动解析（老档兼容风险）；
        //   ② 挂载位置与"用法"是两件事，拆开互不影响；
        //   ③ 字典每项独立写，原生存档器对单值有 32767 字节上限的坑（`_usageMap` 注释里记过）。
        private const string HolsterMapKey = "hybridforge_holster_map";

        /// <summary>武器 StringId → 挂载位置（0 不指定 / 1 左腰 / 2 右腰 / 3 背上）</summary>
        private static Dictionary<string, int> _holsterMap = new Dictionary<string, int>();

        // ══════════ 物品特性（民用/隐蔽）与一摞上限：也**跟着每把武器走** ══════════
        //
        // ⚠️ 为什么必须存：`ItemObject.ItemFlags` 和 `MaxDataValue` 都只在**自由锻造**那一次写进去；
        //   读档时 `InitializePreCraftedWeaponOnLoad` 会按「模板 + 配件」**重建** ItemObject / WeaponComponent，
        //   这两个值一律回到原生默认（刀身 Flags / 刀身 stack_amount）⇒ 不存就丢。
        //   （实测日志：读档后弹数回到 3、民用/隐蔽消失。）
        private const string ItemFlagsMapKey = "hybridforge_itemflags_map";
        private static Dictionary<string, int> _itemFlagsMap = new Dictionary<string, int>();

        private const string MaxDataMapKey = "hybridforge_maxdata_map";
        private static Dictionary<string, int> _maxDataMap = new Dictionary<string, int>();

        // ══════════ 【B45】武器层特性（破盾/击倒/击落刺/击落挥/破防）也**跟着每把武器走** ══════════
        //
        // ⚠️ 为什么必须存：这 5 个特性是 `WeaponComponentData.WeaponFlags` 上的位，重建时由
        //   `HybridForgeModItemUsagePatch.InitPostfix` 从**全局面板状态** `ExtraWeaponFlags` 补。
        //   重启游戏后面板选择回到默认（无特性）⇒ 读档重建的每一把都会丢（实测 22:17:34 读档：
        //   面板是默认 oh_sword + th_sword，32 把重建后一个额外特性都没有）。
        //   ⇒ 物品层（民用/隐蔽，B41）修了，**武器层一直没进存档**，这一批补上。
        //   语义：**新锻造按面板当前选择，读档按武器自己的记录**（跟武器走）。
        // ⚠️ 记录格式：`描述符id|十六进制flags;描述符id|十六进制flags`（与 `_usageMap` 同套路）。
        private const string WeaponFlagsMapKey = "hybridforge_weaponflags_map";
        private static Dictionary<string, string> _weaponFlagsMap = new Dictionary<string, string>();

        /// <summary>读档重建时暂存「这一把要还原什么」（Prefix 记、Postfix 用）</summary>
        [ThreadStatic] private static ItemObject _pendingRestoreItem;
        [ThreadStatic] private static int _pendingRestoreFlags;
        [ThreadStatic] private static int _pendingRestoreMaxData;

        /// <summary>【B45】这一把武器的用法顺序（描述符 id，记录顺序）——重建时按它重排组件</summary>
        [ThreadStatic] private static List<string> _pendingRestoreOrder;

        /// <summary>【B45】这一把武器每个组件的完整 flags（描述符 id → 位）</summary>
        [ThreadStatic] private static Dictionary<string, ulong> _pendingRestoreWeaponFlags;

        /// <summary>【B45】正在按记录还原这一把 ⇒ 期间**禁止**全局 `ExtraWeaponFlags` 污染</summary>
        [ThreadStatic] private static bool _restoringWeapon;

        internal static bool IsRestoringWeapon { get { return _restoringWeapon; } }

        /// <summary>【B13】记下这把武器用哪个挂载位置（生成时调）</summary>
        internal static void RecordHolsterMode(string itemId, int mode)
        {
            try
            {
                if (string.IsNullOrEmpty(itemId)) return;
                if (_holsterMap == null) _holsterMap = new Dictionary<string, int>();
                _holsterMap[itemId] = mode;
            }
            catch { }
        }

        /// <summary>【B13】取这把武器存的挂载位置；没有记录返回 `fallback`（-1 表示"这把是新造的"）</summary>
        internal static int GetHolsterModeFor(string itemId, int fallback)
        {
            try
            {
                if (string.IsNullOrEmpty(itemId) || _holsterMap == null) return fallback;
                int mode;
                return _holsterMap.TryGetValue(itemId, out mode) ? mode : fallback;
            }
            catch { return fallback; }
        }

        private static FieldInfo _craftedDictField;
        private static bool _craftedDictResolved;

        private static int _restoreCount;
        private static int _saveCount;

        /// <summary>本次重建里被我们**填开**的描述符（Postfix 要清回去）</summary>
        [ThreadStatic] private static List<WeaponDescription> _filledByRestore;

        /// <summary>本次重建里被我们**清空**的描述符（Postfix 要填回去）</summary>
        [ThreadStatic] private static List<WeaponDescription> _clearedByRestore;

        internal static bool IsApplied
        {
            get { return _harmony != null; }
        }

        internal static bool Apply()
        {
            if (_harmony != null)
            {
                return true;
            }

            try
            {
                Harmony harmony = new Harmony(HarmonyId);

                // ① 存档读写
                MethodInfo syncTarget = AccessTools.Method(typeof(CraftingCampaignBehavior), "SyncData");
                if (syncTarget == null)
                {
                    HybridForgeModDebug.Error("用法存档",
                        "找不到 CraftingCampaignBehavior.SyncData ⇒ 武器用法存档未生效");
                    return false;
                }
                harmony.Patch(syncTarget,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModUsageStorePatch), "SyncDataPrefix")));

                // ② 读档逐把还原
                MethodInfo loadTarget = AccessTools.Method(typeof(Crafting), "InitializePreCraftedWeaponOnLoad");
                if (loadTarget == null)
                {
                    HybridForgeModDebug.Error("用法存档",
                        "找不到 Crafting.InitializePreCraftedWeaponOnLoad ⇒ 读档还原未生效（写仍然有效）");
                    return false;
                }
                harmony.Patch(loadTarget,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModUsageStorePatch), "InitPrefix")),
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModUsageStorePatch), "InitPostfix")));

                _harmony = harmony;
                HybridForgeModDebug.Always("用法存档",
                    "武器用法存档补丁已挂载（保存前抄录 + 读档逐把还原，让每把混锻武器保持自己的用法）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("用法存档", "挂载武器用法存档补丁时抛异常，未生效：" + e);
                return false;
            }
        }

        internal static void Unapply()
        {
            try
            {
                if (_harmony == null)
                {
                    return;
                }
                _harmony.UnpatchAll(HarmonyId);
                _harmony = null;
                HybridForgeModDebug.Always("用法存档", "武器用法存档补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("用法存档", "卸载武器用法存档补丁时抛异常：" + e);
            }
        }

        // ==================== ① SyncData：保存前抄、读档时取 ====================

        /// <summary>
        /// Prefix：⚠️ 必须放 Prefix（`ref T` 按引用登记、之后才序列化，Postfix 改数据无效）。
        /// 保存前先把"活着的武器"的用法抄进 map；再调一次 `SyncData` 完成写或读。
        /// </summary>
        private static void SyncDataPrefix(CraftingCampaignBehavior __instance, IDataStore dataStore)
        {
            try
            {
                if (dataStore == null)
                {
                    return;
                }
                if (_usageMap == null)
                {
                    _usageMap = new Dictionary<string, string>();
                }

                if (dataStore.IsSaving)
                {
                    RebuildMapFromLiveWeapons(__instance);
                }
                else if (dataStore.IsLoading)
                {
                    _usageMap.Clear();   // 集合还原 = 先清零再写（存档三件事）
                }

                dataStore.SyncData(MapKey, ref _usageMap);

                // 【B13】挂载位置（独立 key；老档没有这个键 ⇒ 空 map ⇒ 老武器全部"不指定"）
                if (_holsterMap == null)
                {
                    _holsterMap = new Dictionary<string, int>();
                }
                if (dataStore.IsLoading)
                {
                    _holsterMap.Clear();
                }
                dataStore.SyncData(HolsterMapKey, ref _holsterMap);

                // 物品特性 + 一摞上限（同 HolsterMapKey 套路：老档没这两个键 ⇒ 空 map ⇒ 旧武器不还原）
                if (_itemFlagsMap == null) _itemFlagsMap = new Dictionary<string, int>();
                if (dataStore.IsLoading) _itemFlagsMap.Clear();
                dataStore.SyncData(ItemFlagsMapKey, ref _itemFlagsMap);

                if (_maxDataMap == null) _maxDataMap = new Dictionary<string, int>();
                if (dataStore.IsLoading) _maxDataMap.Clear();
                dataStore.SyncData(MaxDataMapKey, ref _maxDataMap);

                // 【B45】武器层特性（破盾/击倒/击落×2/破防）：跟每把武器走（老档没这个键 ⇒ 空 map）
                if (_weaponFlagsMap == null) _weaponFlagsMap = new Dictionary<string, string>();
                if (dataStore.IsLoading) _weaponFlagsMap.Clear();
                dataStore.SyncData(WeaponFlagsMapKey, ref _weaponFlagsMap);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("用法存档", "读写用法存档时出错（本次不记录用法）：" + e.Message);
            }
        }

        /// <summary>
        /// 【B42】「眼睛」：把一把武器此刻的**决定性状态**压成一行，供存档/读档/锻造三处对照。
        /// 只列会影响产出的四样：Type（决定装备槽与 UI 分类）、ItemFlags（民用/隐蔽）、
        /// MaxDataValue（一摞几支）、用法列表（顺序即优先级，主用法决定 ThrownType）。
        /// </summary>
        internal static string DescribeWeapon(ItemObject item)
        {
            if (item == null)
            {
                return "(null)";
            }
            var sb = new StringBuilder();
            sb.Append(item.StringId);
            sb.Append(" | Type=").Append(item.Type);
            sb.Append(" | ItemFlags=").Append((int)item.ItemFlags);
            WeaponComponentData primary = item.PrimaryWeapon;
            sb.Append(" | MaxData=").Append(primary != null ? primary.MaxDataValue : -1);
            sb.Append(" | 用法[");
            MBReadOnlyList<WeaponComponentData> weapons = item.Weapons;
            if (weapons != null)
            {
                for (int i = 0; i < weapons.Count; i++)
                {
                    if (i > 0) sb.Append(" , ");
                    WeaponComponentData w = weapons[i];
                    sb.Append(w == null ? "(null)" : w.WeaponDescriptionId);
                    if (w != null) sb.Append('/').Append(w.WeaponClass);
                }
            }
            sb.Append(']');
            return sb.ToString();
        }

        /// <summary>
        /// 以**武器的实际状态**为准重建 map：遍历原生锻造字典，抄下每把混锻武器此刻的用法描述符。
        /// ⚠️ 不用"我们当时填了什么"——那样一旦还原失败会把错的记下来。
        /// </summary>
        private static void RebuildMapFromLiveWeapons(CraftingCampaignBehavior behavior)
        {
            IDictionary dict = GetCraftedDictionary(behavior);
            if (dict == null)
            {
                HybridForgeModDebug.Warn("用法存档", "保存时拿不到原生锻造字典 ⇒ 本次不写用法记录");
                return;
            }

            Dictionary<string, string> fresh = new Dictionary<string, string>();
            Dictionary<string, int> freshFlags = new Dictionary<string, int>();
            Dictionary<string, int> freshMax = new Dictionary<string, int>();
            Dictionary<string, string> freshWeaponFlags = new Dictionary<string, string>();
            int recorded = 0;
            foreach (DictionaryEntry entry in dict)
            {
                try
                {
                    ItemObject item = entry.Key as ItemObject;
                    if (item == null || string.IsNullOrEmpty(item.StringId))
                    {
                        continue;
                    }
                    WeaponDesign design = item.WeaponDesign;
                    if (design == null || design.Template == null
                        || !HybridForgeModPoolBuilder.IsOurTemplateId(design.Template.StringId))
                    {
                        continue;   // 不是我们的武器（近战混锻 / 远程混锻都算）
                    }
                    MBReadOnlyList<WeaponComponentData> weapons = item.Weapons;
                    if (weapons == null || weapons.Count == 0)
                    {
                        continue;
                    }

                    StringBuilder sb = new StringBuilder();
                    int n = 0;
                    for (int i = 0; i < weapons.Count; i++)
                    {
                        WeaponComponentData w = weapons[i];
                        if (w == null || string.IsNullOrEmpty(w.WeaponDescriptionId))
                        {
                            continue;
                        }
                        if (!IsRecordableDescriptionId(w.WeaponDescriptionId))
                        {
                            continue;   // 只记我们的描述符（hybridforge_gen_* / 远程两个）
                        }
                        if (n > 0)
                        {
                            sb.Append(IdSeparator);
                        }
                        sb.Append(w.WeaponDescriptionId);
                        n++;
                    }
                    if (n == 0)
                    {
                        continue;
                    }

                    string hash = design.HashedCode;
                    if (string.IsNullOrEmpty(hash))
                    {
                        hash = "?";
                    }
                    fresh[item.StringId] = hash + PartSeparator + sb.ToString();
                    // 【B45】武器层特性：每个组件此刻的**完整** WeaponFlags 位（十六进制）
                    //   ⇒ 读档重建完成后按它 OR 回去（只加不删，描述符基线不受影响）
                    StringBuilder sf = new StringBuilder();
                    int nf = 0;
                    for (int i = 0; i < weapons.Count; i++)
                    {
                        WeaponComponentData w = weapons[i];
                        if (w == null || !IsRecordableDescriptionId(w.WeaponDescriptionId))
                        {
                            continue;
                        }
                        if (nf > 0) sf.Append(IdSeparator);
                        sf.Append(w.WeaponDescriptionId).Append(PartSeparator)
                          .Append(((ulong)w.WeaponFlags).ToString("X"));
                        nf++;
                    }
                    if (nf > 0) freshWeaponFlags[item.StringId] = sf.ToString();
                    // 【B42】眼睛：保存时把每把武器的决定性状态留一行，供读档后逐条对照
                    HybridForgeModDebug.Always("存档快照", DescribeWeapon(item));
                    // 物品特性（民用/隐蔽）与一摞上限：读档时这两样会被重建回原生默认，必须单独抄
                    freshFlags[item.StringId] = (int)item.ItemFlags;
                    WeaponComponentData primary = item.PrimaryWeapon;
                    if (primary != null)
                    {
                        freshMax[item.StringId] = primary.MaxDataValue;
                    }
                    recorded++;
                }
                catch
                {
                    // 单条出问题不影响整体（武器可能正处于半初始化状态）
                }
            }

            _usageMap = fresh;
            _itemFlagsMap = freshFlags;
            _maxDataMap = freshMax;
            _weaponFlagsMap = freshWeaponFlags;
            _saveCount++;
            if (recorded > 0)
            {
                HybridForgeModDebug.Info("用法存档", "保存前抄录 " + recorded + " 把混锻武器的用法"
                    + "（第 " + _saveCount + " 次保存）");
            }
        }

        /// <summary>反射原生锻造字典（`Dictionary&lt;ItemObject, CraftedItemInitializationData&gt;` ⇒ 当 `IDictionary` 用）</summary>
        private static IDictionary GetCraftedDictionary(CraftingCampaignBehavior behavior)
        {
            if (!_craftedDictResolved)
            {
                _craftedDictResolved = true;
                _craftedDictField = typeof(CraftingCampaignBehavior).GetField(
                    "_craftedItemDictionary", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_craftedDictField == null)
                {
                    HybridForgeModDebug.Error("用法存档",
                        "反射不到 CraftingCampaignBehavior._craftedItemDictionary（游戏版本可能改过字段名）⇒ 用法存档不可用");
                }
            }
            if (_craftedDictField == null || behavior == null)
            {
                return null;
            }
            return _craftedDictField.GetValue(behavior) as IDictionary;
        }

        // ==================== ② 读档逐把还原 ====================

        /// <summary>
        /// Prefix：把这**一把**武器的清单状态临时切换成存档记录的样子。
        /// ⚠️ 是"整表切换"不是"只填开" —— 否则"当前选择"的那几个也会命中，会混进多余用法。
        /// 【B45】同时记下**顺序**与**武器层特性**：重建时引擎按模板数组顺序生成组件，
        ///   而模板数组 = 当前面板选择 ⇒ 不重排的话「投掷在前」的武器读档后会变成「双手在前」
        ///   （实测 `forge_4c211b5dc779`）；特性同理，面板默认无特性 ⇒ 全丢。
        /// </summary>
        private static void InitPrefix(ItemObject itemObject, WeaponDesign craftedData)
        {
            try
            {
                // ⚠️ 每把开头先清 ThreadStatic：上一把若中途抛异常，状态不能带进这一把
                _pendingRestoreItem = null;
                _pendingRestoreFlags = 0;
                _pendingRestoreMaxData = 0;
                _pendingRestoreOrder = null;
                _pendingRestoreWeaponFlags = null;
                _restoringWeapon = false;

                if (itemObject == null || craftedData == null || craftedData.Template == null)
                {
                    return;
                }
                if (!HybridForgeModPoolBuilder.IsOurTemplateId(craftedData.Template.StringId))
                {
                    return;   // 不是我们的武器（近战混锻 / 远程混锻都算）
                }

                // 物品特性 / 一摞上限：Prefix 只**记下**要还原什么，Postfix（组件重建完）再写。
                // ⚠️ itemObject 必须**无条件**记下：没有它 Postfix 就不知道重建完的是哪一把，
                //    「重建后」快照会永远不出（B42 首测就是这么瞎的）。
                _pendingRestoreItem = itemObject;
                int savedFlags;
                if (_itemFlagsMap != null && _itemFlagsMap.TryGetValue(itemObject.StringId, out savedFlags) && savedFlags != 0)
                {
                    _pendingRestoreFlags = savedFlags;
                }
                int savedMax;
                if (_maxDataMap != null && _maxDataMap.TryGetValue(itemObject.StringId, out savedMax) && savedMax > 0)
                {
                    _pendingRestoreMaxData = savedMax;
                }

                // 【B45】武器层特性（破盾/击倒/击落×2/破防）：按**这把武器自己的记录**还原。
                //   有记录 ⇒ 设 `_restoringWeapon` 挡住全局补丁（否则面板当前选择会混进来）。
                string flagsRecord;
                if (_weaponFlagsMap != null
                    && _weaponFlagsMap.TryGetValue(itemObject.StringId, out flagsRecord)
                    && !string.IsNullOrEmpty(flagsRecord))
                {
                    Dictionary<string, ulong> wantedFlags = ParseWeaponFlagsRecord(flagsRecord);
                    if (wantedFlags.Count > 0)
                    {
                        _pendingRestoreWeaponFlags = wantedFlags;
                        _restoringWeapon = true;
                    }
                }

                if (_usageMap == null || _usageMap.Count == 0)
                {
                    return;   // 没有记录（本功能上线前的武器 / 本次没读档）
                }
                int fullCount = HybridForgeModPoolBuilder.CurrentPieceCount;
                if (fullCount == 0 || HybridForgeModPoolBuilder.RangedPieceCount == 0)
                {
                    return;   // 池还没建好，没法填/清
                }

                string record;
                if (!_usageMap.TryGetValue(itemObject.StringId, out record) || string.IsNullOrEmpty(record))
                {
                    return;   // 这把没有记录 ⇒ 维持现状
                }

                int sep = record.IndexOf(PartSeparator);
                if (sep <= 0)
                {
                    return;
                }
                string hash = record.Substring(0, sep);
                if (!string.Equals(hash, craftedData.HashedCode, StringComparison.Ordinal))
                {
                    // ⚠️ id 被复用了（原生 `crafted_item_N` 计数是**每档独立**的）⇒ 这不是同一把武器
                    HybridForgeModDebug.Warn("用法存档", "记录与武器指纹不符，跳过还原（id 复用）：" + itemObject.StringId);
                    return;
                }

                // 【B42】眼睛：这条记录要还原成什么，以及重建前武器长什么样
                HybridForgeModDebug.Always("读档快照", "记录=" + record + " ｜重建前=" + DescribeWeapon(itemObject));

                HashSet<string> wanted = new HashSet<string>();
                string[] parts = record.Substring(sep + 1).Split(IdSeparator);
                // 【B45】顺手把**顺序**记下来（重建后 `ApplyRestoreOrder` 按它重排组件）
                List<string> order = new List<string>(parts.Length);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (!string.IsNullOrEmpty(parts[i]))
                    {
                        wanted.Add(parts[i]);
                        order.Add(parts[i]);
                    }
                }
                if (wanted.Count == 0)
                {
                    return;
                }
                _pendingRestoreOrder = order;

                List<WeaponDescription> all = HybridForgeModUsageMatrix.GetAllDescriptionsForRestore();
                if (all == null || all.Count == 0)
                {
                    return;
                }

                List<WeaponDescription> filled = new List<WeaponDescription>();
                List<WeaponDescription> cleared = new List<WeaponDescription>();
                for (int i = 0; i < all.Count; i++)
                {
                    WeaponDescription d = all[i];
                    if (d == null)
                    {
                        continue;
                    }
                    int needCount = HybridForgeModRangedState.IsRangedDescriptionId(d.StringId)
                        ? HybridForgeModPoolBuilder.RangedPieceCount
                        : fullCount;
                    bool isFull = IsFullList(d, needCount);
                    bool want = wanted.Contains(d.StringId);

                    if (want && !isFull)
                    {
                        HybridForgeModPoolBuilder.FillAvailablePieces(d);
                        filled.Add(d);
                    }
                    else if (!want && isFull)
                    {
                        HybridForgeModPoolBuilder.ClearAvailablePieces(d);
                        cleared.Add(d);
                    }
                }

                if (filled.Count == 0 && cleared.Count == 0)
                {
                    return;   // 已经就是目标状态
                }

                _filledByRestore = filled;
                _clearedByRestore = cleared;
                _restoreCount++;
                HybridForgeModDebug.Info("用法存档", "读档还原第 " + _restoreCount + " 把 " + itemObject.StringId
                    + "：开 " + filled.Count + " 个 / 关 " + cleared.Count + " 个（记录 " + wanted.Count + " 个用法）");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("用法存档", "还原这把武器的用法时出错（维持现状）：" + e.Message);
            }
        }

        /// <summary>Postfix：把 Prefix 动过的清单**原样恢复**（重建已经完成，引擎不再看它）</summary>
        private static void InitPostfix()
        {
            try
            {
                List<WeaponDescription> filled = _filledByRestore;
                List<WeaponDescription> cleared = _clearedByRestore;
                _filledByRestore = null;
                _clearedByRestore = null;

                if (filled != null)
                {
                    for (int i = 0; i < filled.Count; i++)
                    {
                        HybridForgeModPoolBuilder.ClearAvailablePieces(filled[i]);
                    }
                }
                if (cleared != null)
                {
                    for (int i = 0; i < cleared.Count; i++)
                    {
                        HybridForgeModPoolBuilder.FillAvailablePieces(cleared[i]);
                    }
                }

                // 物品特性 / 一摞上限 / 武器层特性：重建已完成，现在写才不会被覆盖
                ItemObject item = _pendingRestoreItem;
                int flags = _pendingRestoreFlags;
                int maxData = _pendingRestoreMaxData;
                Dictionary<string, ulong> weaponFlags = _pendingRestoreWeaponFlags;
                _pendingRestoreItem = null;
                _pendingRestoreFlags = 0;
                _pendingRestoreMaxData = 0;
                _pendingRestoreWeaponFlags = null;
                _pendingRestoreOrder = null;
                _restoringWeapon = false;
                if (item != null)
                {
                    // 【B42】眼睛：重建后的最终状态（Type / ItemFlags / MaxData / 用法顺序）——无条件打
                    HybridForgeModDebug.Always("读档快照", "重建后=" + DescribeWeapon(item));
                    if (flags != 0)
                    {
                        HybridForgeModCraftCountPatch.ApplyItemFlagsRaw(item, flags);
                    }
                    if (maxData > 0)
                    {
                        HybridForgeModCraftCountPatch.SetMaxDataValue(item, maxData);
                        // v1.2.0：远程弹药的「每支重量 / 总惯性」按这把武器存档里的弹数重算
                        HybridForgeModRangedPatch.RefreshAmmoWeight(item, maxData);
                    }
                    // 【B45】武器层特性：按记录 OR 回每个组件（跟武器走，不吃面板当前选择）
                    if (weaponFlags != null && weaponFlags.Count > 0)
                    {
                        int applied = ApplyRestoreWeaponFlags(item, weaponFlags);
                        HybridForgeModDebug.Always("读档快照", "特性还原 " + applied + " / " + weaponFlags.Count
                            + " 个组件（" + item.StringId + "）");
                    }
                    HybridForgeModDebug.Info("用法存档", "还原物品属性 " + item.StringId
                        + "：ItemFlags=" + flags + " 一摞=" + maxData);
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("用法存档", "恢复清单状态时出错（下次换选择会重清）：" + e.Message);
            }
        }

        // ==================== ③ 【B45】读档后按记录重排顺序 / 还原武器层特性 ====================

        /// <summary>
        /// 【B45】按存档记录的**顺序**重排这把武器的 `Weapons`（重建过程中调，见 `LazyPoolPatch`）。
        ///
        /// 【为什么必须重排】重建时引擎按 `template.WeaponDescriptions` **数组顺序**逐个生成组件
        ///   （`Crafting.GenerateCraftedItem`），数组顺序 = **当前面板选择**（`ApplyToTemplate` 重排过的），
        ///   不是这把武器存档里的顺序 ⇒ 实测 `forge_4c211b5dc779` 记录「投掷在前」，读档后变「双手在前」
        ///   ⇒ 主用法变了 ⇒ `ThrownType` 按 `PrimaryWeapon` 判定失败 ⇒ 投掷武器退化成近战武器。
        ///   `WeaponComponent.PrimaryWeapon => _weaponList[0]`（反编译确认）⇒ 重排列表 = 重排主用法；
        ///   `ItemObject.Weapons` 的运行时对象是 `MBList : MBReadOnlyList : List`（无封禁）⇒ 可清空重填。
        /// ⚠️ 只在读档还原期间（`_pendingRestoreOrder` 有值）生效；新锻造 / 预览一律不碰。
        /// ⚠️ 必须发生在 `GenerateItem` 的 Postfix（ThrownType 判类型）之前 —— 本方法挂在
        ///    `GenerateCraftedItem` Postfix（`GenerateItem` 的内层）⇒ 顺序天然正确。
        /// </summary>
        internal static void ApplyRestoreOrder(ItemObject item)
        {
            try
            {
                List<string> order = _pendingRestoreOrder;
                if (item == null || order == null || order.Count == 0)
                {
                    return;
                }
                MBReadOnlyList<WeaponComponentData> weapons = item.Weapons;
                if (weapons == null || weapons.Count == 0)
                {
                    return;
                }

                var sorted = new List<WeaponComponentData>(weapons.Count);
                var placed = new List<WeaponComponentData>(weapons.Count);
                for (int k = 0; k < order.Count; k++)
                {
                    for (int i = 0; i < weapons.Count; i++)
                    {
                        WeaponComponentData w = weapons[i];
                        if (w != null && !ContainsRef(placed, w) && w.WeaponDescriptionId == order[k])
                        {
                            placed.Add(w);
                            sorted.Add(w);
                            break;
                        }
                    }
                }
                if (sorted.Count == 0)
                {
                    return;
                }
                for (int i = 0; i < weapons.Count; i++)
                {
                    WeaponComponentData w = weapons[i];
                    if (w != null && !ContainsRef(placed, w))
                    {
                        placed.Add(w);
                        sorted.Add(w);
                    }
                }

                // 【B48】⚠️ 被动用法不能作主用法（维护者定案：自动挪位）。
                //   存档记录的顺序可能是坏的（旧版造出来的武器 / 旧配方套出来的顺序）⇒ 读档重排时
                //   同样把**第一条非被动用法**提回第 0 位。主用法 = `item.Weapons[0]`，
                //   而被动用法集（`passive_usage`）里没有可主动挥 / 刺的 usage ⇒ 主位是它时武器拿不出来。
                if (sorted.Count > 1 && IsPassiveUsageComponent(sorted[0]))
                {
                    int promote = -1;
                    for (int i = 1; i < sorted.Count; i++)
                    {
                        if (!IsPassiveUsageComponent(sorted[i]))
                        {
                            promote = i;
                            break;
                        }
                    }
                    if (promote > 0)
                    {
                        WeaponComponentData passiveComponent = sorted[0];
                        sorted[0] = sorted[promote];
                        sorted[promote] = passiveComponent;
                        HybridForgeModDebug.Always("读档快照", "被动用法不能作主用法：记录第 1 条是被动用法 ⇒ 与第 "
                            + (promote + 1) + " 条交换（" + sorted[0].WeaponDescriptionId + " 作主用法，"
                            + item.StringId + "）");
                    }
                }

                // 顺序本来就对 ⇒ 不碰列表（省得触发无谓的对象重排）
                bool changed = false;
                for (int i = 0; i < sorted.Count && i < weapons.Count; i++)
                {
                    if (!ReferenceEquals(weapons[i], sorted[i]))
                    {
                        changed = true;
                        break;
                    }
                }
                if (!changed)
                {
                    return;
                }

                weapons.Clear();
                for (int i = 0; i < sorted.Count; i++)
                {
                    weapons.Add(sorted[i]);
                }
                HybridForgeModDebug.Always("读档快照", "顺序还原=" + DescribeOrder(weapons) + "（" + item.StringId + "）");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("用法存档", "按记录重排用法顺序时出错（保持引擎顺序）：" + e.Message);
            }
        }

        /// <summary>
        /// 【B48】这个组件是不是**被动用法**（`passive_usage`）。
        /// 判据 = `WeaponComponentData.ItemUsage`（用法集 id）在数据里的 flags；
        /// 白名单没读到 / 查不到该 id ⇒ 返回 false（不拦，保持旧行为）。
        /// </summary>
        private static bool IsPassiveUsageComponent(WeaponComponentData component)
        {
            if (component == null || string.IsNullOrEmpty(component.ItemUsage))
            {
                return false;
            }
            HybridForgeModProfileTable.UsageSetInfo info;
            return HybridForgeModProfileTable.TryGetUsageInfo(component.ItemUsage, out info)
                && info != null && info.PassiveUsage;
        }

        /// <summary>把组件列表压成一行 `A → B`，只给日志用</summary>
        private static string DescribeOrder(MBReadOnlyList<WeaponComponentData> weapons)
        {
            if (weapons == null)
            {
                return "(null)";
            }
            var sb = new StringBuilder();
            for (int i = 0; i < weapons.Count; i++)
            {
                if (i > 0) sb.Append(" → ");
                WeaponComponentData w = weapons[i];
                sb.Append(w == null ? "(null)" : w.WeaponDescriptionId);
            }
            return sb.ToString();
        }

        private static bool ContainsRef(List<WeaponComponentData> list, WeaponComponentData item)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], item))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>【B45】把记录里每个组件的 flags OR 回去（只加不删，描述符基线不受影响）</summary>
        private static int ApplyRestoreWeaponFlags(ItemObject item, Dictionary<string, ulong> wanted)
        {
            MBReadOnlyList<WeaponComponentData> weapons = item.Weapons;
            if (weapons == null)
            {
                return 0;
            }
            int applied = 0;
            for (int i = 0; i < weapons.Count; i++)
            {
                WeaponComponentData w = weapons[i];
                if (w == null || string.IsNullOrEmpty(w.WeaponDescriptionId))
                {
                    continue;
                }
                ulong bits;
                if (!wanted.TryGetValue(w.WeaponDescriptionId, out bits) || bits == 0UL)
                {
                    continue;
                }
                WeaponFlags add = (WeaponFlags)bits;
                if ((w.WeaponFlags & add) == add)
                {
                    continue;
                }
                w.WeaponFlags |= add;
                applied++;
            }
            return applied;
        }

        /// <summary>解析 `描述符id|十六进制flags;...`（坏项跳过，绝不抛）</summary>
        private static Dictionary<string, ulong> ParseWeaponFlagsRecord(string record)
        {
            var map = new Dictionary<string, ulong>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(record))
            {
                return map;
            }
            string[] parts = record.Split(IdSeparator);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                int sep = part.IndexOf(PartSeparator);
                if (sep <= 0 || sep + 1 >= part.Length)
                {
                    continue;
                }
                ulong bits;
                if (!ulong.TryParse(part.Substring(sep + 1), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out bits))
                {
                    continue;
                }
                map[part.Substring(0, sep)] = bits;
            }
            return map;
        }

        /// <summary>会进存档记录的描述符：近战矩阵生成的（hybridforge_gen_）+ 远程混锻的两个（v1.2.0）</summary>
        private static bool IsRecordableDescriptionId(string descriptionId)
        {
            if (string.IsNullOrEmpty(descriptionId))
            {
                return false;
            }
            return descriptionId.StartsWith(HybridForgeModUsageMatrix.GeneratedIdPrefix, StringComparison.Ordinal)
                || HybridForgeModRangedState.IsRangedDescriptionId(descriptionId);
        }

        /// <summary>这张清单是不是"满的"（= 已填过全量件）</summary>
        private static bool IsFullList(WeaponDescription description, int fullCount)
        {
            MBReadOnlyList<CraftingPiece> available = description.AvailablePieces;
            return available != null && available.Count >= fullCount;
        }
    }
}
