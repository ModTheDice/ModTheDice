# ModTheDice Mod 开发指南 (Mod Development Guide)

欢迎使用 **ModTheDice** 开发 **DICEOMANCER（骰子浪游者）** 模组！本指南从零带你完成环境搭建、项目创建、自定义卡牌/遗物/关键词、JSON 数据包、声明式配置、本地化、存档与实机测试。

---

## 1. 环境准备

- **游戏本体**：Steam 版 DICEOMANCER（Unity `2022.3.3f1c1` x64 Mono）
- **SDK**：.NET 8 / .NET 9 SDK（Mod 目标框架为 `netstandard2.1`）
- **零外部 NuGet 依赖**：直接引用游戏 `Diceomancer_Data/Managed/*.dll` 与 `BepInEx/core/*.dll`，离线 1 秒极速编译。

---

## 2. Mod 目录结构规范

每个 Mod 放置在 `<GameDir>/Mods/<YourModId>/` 下：

```text
Mods/MyCoolMod/
├── mod_manifest.json          # 必填：模组元数据、依赖与 affects_gameplay 标记
├── MyCoolMod.dll              # 可选（has_dll: true）：编译后的 C# 程序集
├── mod_image.png              # 可选：在 ModMenu 中显示的模组图标 (推荐 128x128)
├── content/                   # 可选：纯 JSON 数据驱动内容包
│   ├── cards/*.json
│   └── relics/*.json
├── assets/                    # 可选：自定义 PNG 卡图 / 遗物图标
└── localization/              # 可选：多语言文本表（对应 Unity Localization StringTable 名称）
    ├── zh-Hans/
    │   ├── CardName.json          # 卡牌名称（键：<CardId>）
    │   ├── EffectDescription.json # 卡牌效果描述（键：<CardId> 或 EffectDescriptionKey）
    │   ├── Relic.json             # 遗物名称与描述（键：<RelicId> 与 <RelicId>_Des）
    │   └── KeyWord.json           # 关键词名称与描述
    └── en/
        └── ...
```

---

## 3. `mod_manifest.json` 规范

```json
{
  "id": "MyCoolMod",
  "name": "My Cool Mod",
  "author": "YourName",
  "version": "1.0.0",
  "description": "Adds custom dice cards, relics, and QoL tools.",
  "has_dll": true,
  "entry_dll": "MyCoolMod.dll",
  "affects_gameplay": true,
  "has_bundle": false,
  "extra_dlls": [],
  "dependencies": [
    { "id": "ModTheDice.Core", "min_version": "0.2.0", "optional": false }
  ],
  "conflicts": []
}
```

> **关于 `affects_gameplay`（借鉴《杀戮尖塔 2》）**
> - `true`：添加卡牌/遗物/机制变更的玩法 Mod。ModTheDice 会自动将存档隔离至 `MODDED_FULLVERSAVE/`，默认策略下不解锁 Steam 成就。
> - `false`：纯 UI / 控制台 / 存档管理 / QoL Mod。保持原版存档目录，不影响 Steam 成就。

---

## 4. `.csproj` 项目模板

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <AssemblyName>MyCoolMod</AssemblyName>
    <DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences>
    <GameDir Condition="'$(GameDir)' == ''">C:\Program Files (x86)\Steam\steamapps\common\DICEOMANCER</GameDir>
    <ManagedDir>$(GameDir)\Diceomancer_Data\Managed</ManagedDir>
    <BepInExDir>$(GameDir)\BepInEx\core</BepInExDir>
  </PropertyGroup>

  <ItemGroup>
    <Reference Include="$(GameDir)\BepInEx\plugins\ModTheDice\ModTheDice.Core.dll" Private="false" />
    <Reference Include="$(ManagedDir)\netstandard.dll" Private="false" />
    <Reference Include="$(ManagedDir)\mscorlib.dll" Private="false" />
    <Reference Include="$(ManagedDir)\System.dll" Private="false" />
    <Reference Include="$(ManagedDir)\System.Core.dll" Private="false" />
    <Reference Include="$(BepInExDir)\0Harmony.dll" Private="false" />
    <Reference Include="$(BepInExDir)\BepInEx.dll" Private="false" />
    <Reference Include="$(ManagedDir)\Assembly-CSharp.dll" Private="false" />
    <Reference Include="$(ManagedDir)\UniTask.dll" Private="false" />
    <Reference Include="$(ManagedDir)\UnityEngine.dll" Private="false" />
    <Reference Include="$(ManagedDir)\UnityEngine.CoreModule.dll" Private="false" />
  </ItemGroup>
</Project>
```

---

## 5. 模组入口（3 种模式任选）

1. **`[ModInitializer("Initialize")]`**（推荐，仿照 StS2）：
   ```csharp
   using ModTheDice.Modding;

   [ModInitializer("Initialize")]
   public static class MyModEntry
   {
       public static void Initialize(ModContext ctx)
       {
           ctx.Log.Info("MyCoolMod initialized!");
           ctx.Harmony.PatchAll(typeof(MyModEntry).Assembly);
       }
   }
   ```
2. **实现 `IDiceMod` 接口**：提供 `OnInitialize(ModContext)`、`OnRegisterContent(ContentRegistry)`、`OnPostInit()` 生命周期。
3. **零入口自动补丁**：若程序集不含入口类，ModTheDice 会自动对其执行 `Harmony.PatchAll(assembly)`。

> **自动发现机制**：无论采用哪种入口，ModTheDice 都会自动扫描并注册带有 `[DiceCard]`、`[DiceRelic]`、`[DiceKeyword]` 特性的类以及 `ModConfig` 子类。

---

## 6. 创建自定义卡牌 (`CustomCard`)

```csharp
using Card;
using Cysharp.Threading.Tasks;
using DiceUtilities;
using Effects;
using ModTheDice.Models;
using ModTheDice.Registries;

[DiceCard(
    Id = "MyDiceStrike",
    Rarity = Rarity.Normal,
    Colors = new[] { ColorE.Red },
    Cost = new[] { ColorE.Red },
    Target = EffectTargetEnum.TargetOpponent)]
public sealed class MyDiceStrikeCard : CustomCard
{
    // 声明 1D6 可变骰子数值 + 固定数值（在 EffectDescription.json 中用 {Number} / {Number1} 引用）
    public override NumberDef[] Numbers => new[]
    {
        NumberDef.Dice(DiceType.D6, 1), // 索引 0 -> {Number}
        NumberDef.Fixed(3)              // 索引 1 -> {Number1}
    };

    // 指定索引 0 用于鼠标悬停伤害预览
    public override int DamagePreviewNumberIndex => 0;

    public override async UniTask OnCast(CardCastContext ctx)
    {
        int dmg = ctx.Number(0);
        await ctx.DealDamage(ctx.Target, dmg);
        ctx.GainBlock(ctx.Number(1));
    }
}
```

### ⚠️ DICEOMANCER 本地化表名与 SmartFormat 重要规则
- 卡牌名称放在 `localization/<locale>/CardName.json`（键为卡牌 `Id`，如 `"MyDiceStrike"`）。
- 卡牌描述放在 `localization/<locale>/EffectDescription.json`（键默认同卡牌 `Id`，也可重写 `EffectDescriptionKey`）。
- DICEOMANCER 使用 Unity Localization SmartFormat 渲染卡牌描述中的动态数值，占位符命名遵循原版约定：
  - 第 1 个数值（索引 `0`）：必须写作 **`{Number}`**（❌ 不要写 `{Number0}`）
  - 第 2 个数值（索引 `1`）：写作 **`{Number1}`**
  - 第 3 个数值（索引 `2`）：写作 **`{Number2}`**

可在游戏控制台执行 `validate_mods` 自动检查**所有已加载语言**的占位符与本地化键是否完整。

---

## 7. 创建自定义遗物 (`CustomRelic`)

```csharp
using Card;
using ModTheDice.Models;
using Relic;
using Relic.RelicEffects;

[DiceRelic(
    Id = "MyLuckyCharm",
    Rarity = Rarity.Normal,
    MainType = RelicMainType.NoChargeTrigger)]
public sealed class MyLuckyCharmRelic : CustomRelic
{
    // OnFirstTurnStart 会在第一回合抽牌/格挡清零之后触发，保证首回合护盾不被清空
    public override void OnFirstTurnStart(RelicBase relic)
    {
        GrantBlock(6);
    }
}
```

> 遗物本地化写在 `localization/<locale>/Relic.json` 中：名称键为 `"MyLuckyCharm"`，描述键为 `"MyLuckyCharm_Des"`。

---

## 8. 声明式配置 (`ModConfig`) — 自动在 ModMenu 中生成设置项

继承 `ModConfig` 即可自动持久化为 `BepInEx/config/ModTheDice/<ModId>.json`，并在 `ModMenu`（主菜单“模组”或 `F8`）中自动渲染成原版绘本风格的开关、滑块、步进器、下拉选择框与输入框：

```csharp
using ModTheDice.Config;

public sealed class MyModConfig : ModConfig
{
    [ConfigToggle("启用暴击特效", Description = "骰出最大值时触发额外闪光。", Order = 1)]
    public bool EnableCritEffect { get; set; } = true;

    [ConfigSlider("伤害倍率", 0.5f, 3.0f, Description = "全局自定义伤害系数。", Order = 2)]
    public float DamageMultiplier { get; set; } = 1.0f;

    [ConfigInt("初始抽牌数", 1, 10, Description = "每场战斗第一回合额外抽牌。", Order = 3)]
    public int BonusDraw { get; set; } = 0;

    [ConfigDropdown("难度模式", "普通", "困难", "地狱", Description = "选择模组自定义难度。", Order = 4)]
    public string Difficulty { get; set; } = "普通";

    public override void OnConfigChanged()
    {
        // 配置项修改后立即触发，无需重启游戏
    }
}
```

---

## 9. 纯 JSON 内容包（零 C# 代码）

无需编写任何 C#，只需在 `Mods/<YourMod>/content/cards/*.json` 中放入 JSON 即可注册卡牌（可复用原版 `EffectBase` 或其他 Mod 通过 `special_effect` 注册的效果）：

```json
{
  "id": "SampleJsonSpark",
  "rarity": "Normal",
  "colors": ["Red"],
  "mana_cost": ["Red"],
  "art": "spark.png",
  "in_random_pool": true,
  "effects": [
    {
      "effect": "DealDamage",
      "target": "TargetOpponent",
      "resolve": "Cast",
      "numbers": [7]
    }
  ],
  "keywords": []
}
```

> 说明：纯 JSON 数据包的 `numbers` 目前接收固定整数数组 (`int[]`)；如需动态骰子范围（如 `NumberDef.Dice(DiceType.D6, 1)`），请使用 C# 的 `CustomCard`。

---

## 10. 调试与实机验证

- 按 **`F9`** 或 **`` ` ``** 打开 `ModernConsole`（支持 Tab 补全）：
  - `status` — 查看加载状态、存档目录与注册表数量
  - `validate_mods` — 运行静态体检器检查所有语言的本地化/占位符/工厂绑定
  - `list_cards <关键字>` / `list_relics <关键字>` — 查询已注入卡牌/遗物
  - `card <CardId>` / `relic <RelicId>` — 战斗中添加指定卡牌或遗物
  - `modmenu open` / `saveslot list` — 控制官方 UI Mod
- 完整参考实现请查看独立官方示例仓库：[**ModTheDice-SampleMod**](https://github.com/ModTheDice/ModTheDice-SampleMod)。
