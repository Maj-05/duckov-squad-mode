# Duckov 野排 / 组排功能（Squad Mode）

《逃离鸭科夫》(Escape from Duckov) 的野排 / 组排队友模组，Steam 创意工坊 [3606098654](https://steamcommunity.com/sharedfiles/filedetails/?id=3606098654) 的源码归档。

> 队友数据和装备会受到「绝密难度」模组的调整，但本模组可以独立使用。

## 功能

- **野排模式**：按 Boss 刷新率随机生成敌人作为队友
- **组排模式**：从你保存的两个预设中随机选择队友类型
- 队友统一管理：前往指定位置、全体打药、全体换弹等
- 设置菜单（F2）内可开关模式、保存组排预设

## 源码说明

`teammates.cs` 是原始实现源码，从作者的 MapLevel 模组中摘录，**未做拆分精简**——同一文件里也包含「贪吃的狗」等功能。相关实现标识：

- `SquadMode` / `_squadMode` — 组排模式开关与逻辑
- `SpawningRandomTeammates` — 野排随机队友生成
- `SquadSelectionWindow` — 组排预设设置窗口

本仓库与 [duckov-greedy-rat](https://github.com/Maj-05/duckov-greedy-rat) 共用这份源码，因为二者本来就是同一个模组工程的不同功能。

## 构建

需要 .NET Standard 2.1 + 游戏程序集引用（Harmony、UnityEngine、TeamSoda.Duckov.Core）。参见 [duckov_modding](https://github.com/xvrsl/duckov_modding) 了解模组加载约定。游戏原生 Mod 加载器从 `Duckov_Data/Mods/<名字>/info.ini` 加载 DLL。

## 许可

MIT。游戏本体、Unity 及 TeamSoda 程序集版权归各自所有者；本仓库只包含作者编写的模组逻辑源码。
