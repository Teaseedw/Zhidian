# 织点 · Zhidian

[English](README.md) · **简体中文**

**[下载已发布的织点 v0.3.4 测试版 · Windows x64（ZIP）](https://github.com/Teaseedw/Zhidian/releases/download/v0.3.4/Zhidian-v0.3.4-Windows-x64.zip)** · [更新说明](https://github.com/Teaseedw/Zhidian/releases/tag/v0.3.4)

<img align="right" src="docs/leg-warmer.png" width="330" alt="腿套布点实测，外排沿轮廓，内部网格顺着紫色缝线转弯">

织点可以给 Live2D Cubism 的 `.cmo3` 工程自动布点。除了沿着线稿护边，它还会顺着高光、阴影和色块交界布点。你可以逐层预览，手动调整网格，分几批布完再一起保存。

**v0.3.5 测试版** · Windows x64 · 中文界面 · 本地运行

看右边这只腿套，外排的点顺着腿套开口和褶边走。再看里面那条紫色缝线，网格也跟着它一起转弯。

## v0.3.5 更新速览

大图切层会取消过期预览。连续缩放、平移、圈选和拖动顶点时，画布只刷新需要更新的区域。布点时分块处理图像，降低内存占用。

感谢 [jiangxiaoyu1224](https://github.com/jiangxiaoyu1224) 在 [PR #2](https://github.com/Teaseedw/Zhidian/pull/2) 中优化大图切层、画布缩放、网格编辑和布点速度，降低内存占用。

### v0.3.4 的图层工具

「睫毛」可以单独识别和调参。短睫毛和发尾收尖时，两侧和内线共用一个尖点。

在「高级参数」中将「仅外轮廓」设为单层或双层护边，可沿外缘布点，跳过纹理填充。护边排数和 Alpha 阈值也可以按图层类型单独设置。

使用「图层 → 按默认参数布点」为勾选层应用已保存的默认值。快捷键在「配置 → 快捷键设置」中设置。常规布点失败后，可以只对失败层按原网格加点。

### 编辑与恢复

在图层列表或预览画布按 **↑ / ↓** 切换图层，保留勾选和各层视角。

按 **Ctrl+M** 在主窗口编辑网格。按 **B** 圈选顶点，按住 **Shift** 追加，按 **Delete** 删除选点。想单独调整一块区域的点距，可打开「图层 → 局部密度…」，圈住完整网格面后拖动滑块。

如果程序意外退出，重新打开原工程时可以恢复已确认的网格。尚未确认的编辑草稿不会暂存。

## 第一次使用

1. 完整解压 ZIP，保留文件夹里的所有文件，双击 `织点.exe`。打开一份保留原始图层的 `.cmo3` 工程副本。
2. 点击图层，选择「预览当前层」。滚轮缩放，按住左键拖动画面。只想调整这一层，可以点「单层参数」。
3. 用 Ctrl 或 Shift 多选，点「布点勾选层」。检查完这批再选下一批，也可以点「一键布点剩余」处理还没布点的默认网格。
4. 按 **Ctrl+Shift+S** 另存新工程。按 **Ctrl+S** 还可以选择覆盖原文件，备份默认关闭。保存后请在 Cubism 里检查大幅变形时的效果。

<br clear="right">

### 默认设置

整体密度、内部密度默认均为 0.5，默认两排护边，纹理重视度 2.5，色界灵敏度 0.8。在「配置 → 更改默认设置」保存常用参数。整模上限自动按网格图层数 × 100 计算，填 0 可取消上限。

先看高级参数的说明，选一层试布，再处理其他图层。同组的脸线和脸皮轮廓吻合时，织点会沿用脸线点位，只在脸皮内部补少量点。

### 常用参数

| 想达到的效果 | 怎么调 |
| --- | --- |
| 大块少布、小块多布 | 「大小区分度」默认 1，0 关闭，最多 3。按可见面积在画布中的占比调整。 |
| 保护轮廓 | 选两排或三排护边。「护边点距」调沿线的疏密，排距调两排之间隔多远。 |
| 顺着高光和阴影布点 | 提高「纹理重视度」。颜色变化比较浅时，再提高「色界灵敏度」。 |
| 在纹理之间补点 | 开启「空白处补点」，需要更密时调小「空白补点间距」。已经布过的图层需要重新点「布点勾选层」。 |
| 纯色区域尽量少布点 | 关闭「空白处补点」。保留护边、纹理和连成网格、覆盖原画所需的点。 |
| 两边的点对齐 | 自动识别对称图层和镜像配对，也可对单层强制左右、上下或双轴对称。 |
| 沿用自己的布点习惯 | 选择几份已布点的工程，在本地估算密度和点距，再导出 JSON 配置。 |

测试版会保留已有的剪贴蒙版。可用 Ctrl 或 Shift 多选受保护层，按 Ctrl+U 统一解除保护。胶水层需要另行确认，重布时保留连接点。仍依赖原顶点的控制器可能会阻止重布，请查看报告并复核接缝与变形。

## 从源码构建

准备 Windows x64、Python 3.11 x64、pip 和 .NET 8 SDK。在仓库根目录打开 PowerShell，依次运行以下命令。

```powershell
py -3.11 -m venv .venv
.\.venv\Scripts\python.exe -m pip install --only-binary=:all: -r requirements.txt
.\.venv\Scripts\python.exe -B -m unittest discover -s tests
dotnet run --project tests/MeshDraftTests
.\build.ps1 -Python (Resolve-Path .\.venv\Scripts\python.exe).Path -UseCurrentEnvironment
```

首次构建需要联网下载依赖和两份 Triangle 源码压缩包。脚本会校验压缩包。输出在 `build-*/release/`，运行时请保留完整文件夹。

Windows 构建脚本使用依赖清单中的 `ziglang` 编译 [distance.c](src/distance.c)，打包前会对照 SciPy 验证距离场。直接运行 Python 源码时，缺少该 DLL 会自动使用 SciPy。运行打包版无需安装编译器。

[desktop](desktop) 是桌面界面，[src](src) 是布点引擎，[profiles](profiles) 存放预设和参数定义。

[使用说明](docs/使用说明.txt) · [个人配置说明](docs/个人配置说明.md) · [更新日志](更新日志.txt)

## 作者与许可

感谢 [jiangxiaoyu1224](https://github.com/jiangxiaoyu1224) 在 [PR #1](https://github.com/Teaseedw/Zhidian/pull/1) 中贡献图层切换、网格编辑、局部密度、暂存恢复和性能优化。

作者 **茶籽qnq**（Teaseedw）。感谢 @水沝_淼 的 [AutoPointStandalone](https://github.com/liushui7272/AutoPointStandalone)，为护边错位排点、轮廓和内部密度分开调节提供了思路。织点是独立开发的第三方工具，与 Live2D 公司无隶属关系。

织点原创代码采用 [MIT 许可证](LICENSE)。示例中的腿套原画不在代码许可范围内。第三方组件保留各自许可。[Triangle 网格生成器](https://www.cs.cmu.edu/~quake/triangle.html)的商业分发需要另行获得许可。分发前请查看 [Triangle 说明](docs/notices/Triangle-README.txt) 和[第三方声明](docs/notices)。
