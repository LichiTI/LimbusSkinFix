# SkinFix

《Limbus Company》BepInEx 6（IL2CPP）换皮优化插件。

当前版本：**0.4.27**

> 制作：**gpt-6.3-astra**、**deepseek-flash-1214**

插件让穿戴皮肤的人格在战斗中使用皮肤所属人格的变体技能、第二形态外观、相关语音以及变身时间线动画。

> 这是一个本地 Mod 项目，与 Project Moon 及《Limbus Company》官方无关。仓库不包含游戏本体、游戏原始程序集（`Assembly-CSharp.dll` 等）或任何游戏资源。

## 运行要求

- Windows 版《Limbus Company》；
- **BepInEx 6 IL2CPP（Bleeding Edge）**，不是 BepInEx 5 Mono；
- BepInEx 版本需要能与当前游戏版本正常配合；
- 仅使用 DLL 的用户不需要安装 .NET SDK；从源码构建需要 .NET 6 SDK。

## 安装

1. 按 BepInEx 官方说明安装 **BepInEx 6 IL2CPP** 到游戏根目录；
2. 至少启动过一次游戏，确认 `BepInEx\interop` 已生成；
3. 把 `SkinFix.dll` 放到：
   ```text
   <游戏根目录>\BepInEx\plugins\SkinFix.dll
   ```
4. 启动游戏，检查 `BepInEx\LogOutput.log`，应出现类似：
   ```text
   Loading [Skin Fix 0.4.27]
   ```
5. 首次运行后会自动生成配置：
   ```text
   <游戏根目录>\BepInEx\config\com.limcode.skinfix.cfg
   ```

如果使用 Release 中的 zip 包，直接解压到游戏根目录即可（包内已经按 `BepInEx/plugins/SkinFix.dll` 结构放置）。

## 配置

配置文件位置：`BepInEx\config\com.limcode.skinfix.cfg`

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `VariantSkillFix` | `true` | 套皮时用皮肤所属人格的变体技能演出替换穿皮者原技能演出；找不到对应变体则回退原版逻辑 |
| `ExcludeSkinIds` | 空 | 不做变体替换的皮肤 ID，逗号分隔 |
| `AlwaysSecondFormSkinIds` | 空 | 常驻第二形态的皮肤 ID，逗号分隔，例如 `11016,11009` |
| `SecondFormFix` | `true` | 穿皮者进入自身变身/形态切换状态时，若皮肤有第二形态外观则切过去 |

变体回退规则：

- 同档位优先使用最高正常变体：`3-3 -> 3-2 -> 普通对应技能动画`；
- 忽略 `3-4` 等特殊变体；
- 皮肤没有对应变体时保持基础技能动画；
- 变身态 11009 穿 11016 皮肤时，tier-2 槽位使用 `1101607`。

## 从源码构建

默认仓库结构假设放在游戏根目录：

```text
<游戏根目录>/
├─ BepInEx/
│  ├─ core/
│  └─ interop/
└─ LimbusSkinFix/
   ├─ src/SkinFix/
   └─ scripts/
```

直接构建：

```powershell
dotnet build src\SkinFix\SkinFix.csproj -c Release
```

如果仓库不在游戏根目录，或 `BepInEx` 位于其他位置：

```powershell
dotnet build src\SkinFix\SkinFix.csproj -c Release -p:BepInExDir="D:\LimbusCompany\BepInEx"
```

输出：

```text
src\SkinFix\bin\Release\net6.0\SkinFix.dll
```

> 不要提交 `BepInEx\interop` 或任何游戏 DLL/AI 资产到仓库。

## 目录结构

```text
LimbusSkinFix/
├─ .gitignore
├─ LICENSE
├─ README.md
├─ scripts/
│  └─ package.ps1
└─ src/
   └─ SkinFix/
      ├─ Plugin.cs
      ├─ SecondForm.cs
      ├─ SkinPairs.cs
      ├─ SkinVoice.cs
      ├─ SkinUi.cs
      └─ SkinFix.csproj
```

## 许可证

本项目使用 MIT License，详见 [LICENSE](LICENSE)。

## 制作署名

- 制作：gpt-6.3-astra、deepseek-flash-1214
- 项目/发布名：SkinFix / LimbusSkinFix
