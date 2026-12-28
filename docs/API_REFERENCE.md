# ModTheDice.Core API 参考手册 (API Reference)

本文档汇总 `ModTheDice.Core` 对外公开的核心类型、事件与扩展点。

---

## 1. `ModTheDice.Modding`

| 类型 / 成员 | 说明 |
|---|---|
| `[ModInitializer("MethodName")]` | 标注在类上，加载器会调用其静态初始化方法（支持无参或 `ModContext` 单参）。 |
| `IDiceMod` | 结构化模组接口：`OnInitialize(ModContext)`、`OnRegisterContent(ContentRegistry)`、`OnPostInit()`。 |
| `ModContext` | 提供 `ModId`、`DirectoryPath`、`Manifest`、`Harmony`、`Log`、`AssetBundle`。 |
| `ModManager.GetAllMods()` | 返回所有已发现模组列表（含已加载、已禁用、加载失败）。 |
| `ModManager.GetLoadedMods()` | 返回当前已成功加载的模组列表。 |
| `ModManager.IsModLoaded(string modId)` | 判断指定模组是否已加载。 |
| `ModManager.IsModDisabledInConfig(string modId)` | 查询模组是否在配置中被禁用。 |
| `ModManager.SetModDisabledInConfig(string modId, bool disabled)` | 切换模组禁用状态（持久化，重启生效）。 |
| `ModManager.HasGameplayAffectingMods` | 是否存在已加载的 `affects_gameplay: true` 模组。 |
| `ModManager.ModsDirectory` | 游戏 `Mods/` 目录绝对路径。 |
| `ModTheDicePlugin.RunOnMainThread(Action)` | 将后台线程操作安全派发至 Unity 主线程执行（若已在主线程则立即执行）。 |
| `ModDownloader.FetchReleasePreviewAsync(url)` | 查询 GitHub 仓库/Release 的最新版本与 `.zip` 资产信息。 |
| `ModDownloader.InstallFromGitHubAsync(url, onStatus, onProgress)` | 从 GitHub 链接异步下载并安装/更新模组（包含路径穿越与 Zip Slip 防护；已加载 DLL 自动暂存至 `Mods/.pending_updates/`，下次启动前无缝应用）。 |

---

## 2. `ModTheDice.Models` & `ModTheDice.Registries`

| 类型 / 成员 | 说明 |
|---|---|
| `CustomCard` + `[DiceCard(Id = "...", ...)]` | 声明式自定义卡牌基类，重写 `async UniTask OnCast(CardCastContext)` 与 `Numbers`、`DamagePreviewNumberIndex`、`UpgradedNumbers` 等。 |
| `CardCastContext` | 提供 `Effect`、`Owner`、`Target`、`Player`、`Enemies`、`Number(index)`、`GetRNumber(index)`、`await DealDamage(...)`、`await DealDamageToAllEnemies(...)`、`GainBlock(...)`、`Heal(...)`、`await DrawCards(...)`、`AddMana(...)`。 |
| `CustomRelic` + `[DiceRelic(Id = "...", ...)]` | 声明式自定义遗物基类，提供 `OnBattleStart(RelicBase)`、`OnFirstTurnStart(RelicBase)`、`OnTurnStart(RelicBase, int)`、`OnBattleEnd(RelicBase)`、`OnTriggered(RelicBase)`，以及辅助方法 `GrantBlock(int)`、`HealPlayer(int)`、`AddGold(int)`。 |
| `CustomKeyword` + `[DiceKeyword(Id = "...")]` | 自定义卡牌关键词，自动注入 `CardKeyWordUtil` 查询。 |
| `ContentRegistry.Instance` | 注册自定义卡牌 (`RegisterCard`)、遗物 (`RegisterRelic`)、能力 (`RegisterAbility`)、图标 (`RegisterBasicIconSprite` / `RegisterKeywordIconSprite`)、敌人预制体 (`RegisterEnemyPrefab`)，以及幂等修改原版数据 (`ModifyCard` / `ModifyRelic`，跨场景切换不重复叠加)。 |
| `ModTypeResolver` | 注册自定义 `EffectBase` / `RelicBase` / `CardKeyword` / `EnemyIntentionBase` / `SpecialStateEffectBase` / `AbilityTrigger` 类型或委托工厂，供 7 个游戏反射工厂透明实例化。 |
| `NumberDef` | 构建卡牌/效果数值：`NumberDef.Fixed(int)`、`NumberDef.Dice(DiceType, int count = 1)`（支持由 `int` 隐式转换）。 |
| `AssetLoader` | 从 PNG 字节/文件加载 `Texture2D` 与 `Sprite`。 |

---

## 3. `ModTheDice.Hooks.DiceEvents`

无需手写 Harmony 补丁即可订阅常用游戏事件：

| 事件 | 触发时机 |
|---|---|
| `OnCardsLoaded(CardDataManager)` | 卡牌数据表初始化完成 |
| `OnRelicsLoaded(RelicDataManager)` | 遗物数据表初始化完成 |
| `OnAbilitiesLoaded(AbilityDataManager)` | 能力数据表初始化完成 |
| `OnAllGameDataLoaded(DataManager)` | 全部游戏数据加载完成 |
| `OnMainMenuInitialized(MainMenu)` | 主菜单初始化完成（适合注入主菜单 UI） |
| `OnBattleStart(BattleManager, EncounterEnemySO)` | 战斗开始 |
| `OnFirstPlayerTurnMainStart(BattleManager)` | 首回合玩家主阶段开始（护盾清零之后） |
| `OnWholeNewTurnStart(BattleManager, int turn, bool isExtra)` | 每个新大回合开始 |
| `OnBattleWin(BattleManager)` / `OnBattleLeave(BattleManager)` | 战斗胜利 / 离开战斗 |
| `OnCardCreated(CardBase)` / `OnCardCasted(CardBase)` / `OnCardDiscarded(CardBase, bool)` | 卡牌生成 / 打出 / 弃置 |
| `OnRelicAdded(RelicHolder)` | 玩家获得遗物 |
| `OnBeforeTakeDamage(DamageEventArgs)` | 角色受伤前（可修改伤害） |
| `OnRNumberChanged(RNumberChangedEventArgs)` | 任意可变骰子数值 (`RNumber`) 变更 |
| `OnBeforeSaveCampaign(CampaignInformation)` / `OnAfterLoadCampaign(CampaignInformation)` | 局内存档保存前 / 加载后 |

---

## 4. `ModTheDice.Config`

| 类型 / 成员 | 说明 |
|---|---|
| `ModConfig` | 每模组配置基类，自动读写 JSON：`Save()`、`Load()`、`ResetToDefaults()`、`NotifyChanged()`、`OnConfigChanged()`。 |
| `ModConfigRegistry` | `Register<T>(modId)`、`TryGet(modId, out cfg)`、`Get<T>(modId)`、`All`。 |
| `[ConfigToggle(label)]` | 布尔开关（`bool`） |
| `[ConfigSlider(label, min, max)]` | 浮点滑块（`float`） |
| `[ConfigInt(label, min, max)]` | 整数步进器（`int`） |
| `[ConfigDropdown(label, options...)]` | 多项选择器（`string`） |
| `[ConfigText(label)]` | 文本输入框（`string`） |

---

## 5. `ModTheDice.Patches` & `ModTheDice.Save`

| 类型 / 成员 | 说明 |
|---|---|
| `SaveIsolationPatches.SaveFolderResolver` | 自定义存档槽位路径解析器 `Func<string baseFolder, bool isIsolated, string>`（被 `SaveSlots` 使用）。 |
| `SaveIsolationPatches.ApplySaveFolder(SaveLoadManager, string)` | 运行时切换激活存档目录并同步 `ModSaveStore`。 |
| `ModSaveStore.Instance` | 模组专属局内键值对存储（随存档保存至 `ModCampaignData.json`）：`Set<T>(modId, key, val)`、`Get<T>(modId, key, default)`。 |
| `AchievementPatches.PolicyOverride` | Steam 成就策略枚举 `AchievementPolicyMode`（`Default` / `AlwaysAllow` / `AlwaysBlock`）。 |
| `AchievementPatches.AllowLocalRecordWhenSteamBlocked` | 阻止 Steam 成就时是否保留本地成就进度。 |

---

## 6. `ModTheDice.UI` & `ModTheDice.Diagnostics`

| 类型 / 成员 | 说明 |
|---|---|
| `ConsoleCommands.RegisterCommand(name, usage, desc, handler, completer)` | 注册自定义控制台命令及 Tab 参数补全器（同步对 `ModernConsole` 与 MCP `game_console` 可见）。 |
| `ModOverlayUI.ExternalConsoleActive` / `OnOpenConsoleRequested` | 允许外部终端 Mod（如 `ModernConsole`）接管 `F9` 控制台。 |
| `ModOverlayUI.ExternalModsMenuActive` / `OnOpenModsMenuRequested` | 允许外部菜单 Mod（如 `ModMenu`）接管 `F8` 模组管理界面。 |
| `ModValidator.ValidateAll()` | 执行静态诊断并返回 `List<ValidationIssue>`。 |
