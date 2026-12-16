# SkinFix

《Limbus Company》BepInEx 6（IL2CPP）换皮优化插件。

当前版本：**0.4.26**

> 制作：**gpt-6.3-astra**、**deepseek-flash-1214**

插件让穿戴皮肤的人格在战斗中使用皮肤所属人格的变体技能、第二形态外观、相关语音以及变身时间线动画。主要解决套皮后：

- 变体技能仍播放穿皮者原技能动画的问题；
- 第二形态外观切换后行动/待机动画卡住的问题；
- 套皮红神（11009 穿 11016 皮肤）变身后 2-2 动画跳过的问题；
- 部分语音仍使用穿皮者原人格的问题；
- 套皮变身时间线无法完整播放的问题。

> 这是一个本地 Mod 项目，与 Project Moon 及《Limbus Company》官方无关。仓库不包含游戏本体、游戏原始程序集（`Assembly-CSharp.dll` 等）或任何游戏资源。

## 当前状态

已验证（0.4.22）：

- 原版红神 11016 变身正常；
- 11009 穿 11016 皮肤：变身动画播放、变身后不僵住、2-2 正常；
- 技能语音调用链已接通（`TrySkinVoicePlay` 返回成功，日志无异常）；
- 11213 等已配置皮肤的变体技能使用正常。

0.4.23 修复：

- 移除了 `OnEndTimelineCallBack` 中读取 `PlayableDirector.state` 的探针钩子，修复该回调访问失效 director 时触发 `AccessViolationException` 闪退的问题。

0.4.24 修复：

- 回退了手动变身特写的相机/焦点/缩放干预：不再调用 `OnCameraStart`、不再启用 `camera_Actor`、不再注入 `ViewFocusInfo` 或相机焦点，也不再 hook `BattleCamManager`/时间线相机回调，恢复普通拉线战原生小特写；变身时间线动画保留。
- 补齐第二形态非技能语音切换，覆盖 `PlayBattleBreakVoice`（自身混乱）、`PlayBattleEnemyBreakVoice`（敌方混乱/击晕）、`PlayBattleKillVoice`（击杀）、`PlayBattleDeadVoice`（自身阵亡）等路径。

0.4.25 修复：

- 修复 `11016`（红神）穿 `11009`（黎明辛）皮肤时不切换第二形态的问题：新增每帧读取 `UnitScript_11016._isTransformed` 的检测，变身后排队切换到皮肤第二形态外观 `11009_Sinclair_Philip_AwakenAppearance`。
- 修复跨战斗残留的语音 wearer→owner 映射，避免反向套皮时把 `11009` 错映射到 `11016`。

0.4.26 新增：

- 在换肤界面 `MainUI.FormationSwitchableSkinView` 注入“常驻第二形态”按钮，仅当前选中皮肤存在第二形态外观时显示；点击切换该皮肤的 `AlwaysSecondFormSkinIds` 并持久化到 BepInEx 配置。
- 按钮优先克隆界面现有 `UIButton` 以沿用游戏字体/样式；按钮位置目前按模板按钮上方偏移，待实机确认后可微调。

说明：

- 套皮变身特写的取景效果不作为当前版本的保证项；变身时间线动画本身应正常播放。
- 其他历史皮肤（如 10310、10117、10116、10415 等）仍建议实际使用时逐个回归。
- 游戏更新后 IL2CPP interop 类型可能变化，需要重新编译并适配。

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
   Loading [Skin Fix 0.4.26]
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

## 打包 Release

运行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1
```

如果 BepInEx 不在默认位置：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -BepInExDir "D:\LimbusCompany\BepInEx"
```

脚本会：

1. 执行 Release 构建；
2. 生成 `dist\SkinFix-v0.4.26.zip`；
3. zip 内包含：
   ```text
   BepInEx/plugins/SkinFix.dll
   README.md
   LICENSE
   ```
4. 生成对应的 `.sha256` 文件。

把 `dist\SkinFix-v0.4.26.zip` 上传到 GitHub Releases 即可。

## 发布注意事项

- Release 只需要发布插件 DLL/zip，不要把游戏本体、`BepInEx\interop`、`Assembly-CSharp.dll` 或 `LimbusCompany_Data` 打进包；
- 如果要发布“带 BepInEx 加载器的整合包”，请使用匹配的 BepInEx 6 IL2CPP 构建，并附带 BepInEx 原始许可证；
- 推荐目标是游戏版本、BepInEx 版本和 SkinFix 版本，方便用户判断兼容性。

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
      └─ SkinFix.csproj
```

## 许可证

本项目使用 MIT License，详见 [LICENSE](LICENSE)。

## 制作署名

- 制作：gpt-6.3-astra、deepseek-flash-1214
- 项目/发布名：SkinFix / LimbusSkinFix
