# 第三方来源

| 来源 | 用在哪里 | 许可 |
|---|---|---|
| [Artisan](https://github.com/PunishXIV/Artisan)（提交 16f7888） | `data/condition_odds.tsv` 的概率；品质单精度算法、基础值整数算法等规则实现参考。对拍和评测时编译其模拟规则与求解器源码，这部分不随仓库分发。插件读取的状态编号参考了它 | BSD-3-Clause，见 `licenses/` |
| [Craftimizer](https://github.com/WorkingRobot/Craftimizer)（提交 47241ad） | HQ 概率表；规则对照；制作界面数值的位置 | MIT，见 `licenses/` |
| [raphael-rs](https://github.com/KonaeAkira/raphael-rs)（提交 e595521） | `data/expert_groups.csv`；无名数据列含义的比对 | Apache-2.0，见 `licenses/` |
| [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs) | `data/client/` 的特征码和偏移由它标注的位置重新生成；本地版的内存结构依据。库本身不随仓库分发 | MIT，见 `licenses/` |
| [Teamcraft simulator](https://github.com/ffxiv-teamcraft/simulator) 3.7.3 | 只在对拍时运行，不随仓库分发 | MIT |
| [ffxiv-datamining-cn](https://github.com/thewakingsands/ffxiv-datamining-cn)（提交 8e28483） | `data/` 里的配方、装备、食药、技能数据 | 游戏数据，版权归 SQUARE ENIX |
| [Teamcraft 镶嵌指南 7.51](https://guides.ffxivteamcraft.com/guide/crafting-melding-guide) | 内置配装 | 引用其配装方案 |
| [icexiv-craft](https://github.com/icexiv/icexiv-craft)（提交 9977753）、[craft-solver-bench](https://github.com/icexiv/craft-solver-bench)（提交 76fb7fa） | 离线对拍和评测用，程序、模型和源码都不随仓库分发；`cn755` 球色概率取自其公布值；`tools/bench/runner-windows.patch` 改自它的评测器 | MIT，见 `licenses/` |

BestCraft 为 AGPL-3.0，没有使用其代码。
