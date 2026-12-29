# Zhidian · 织点

**English** · [简体中文](README.zh-CN.md)

**[Download Zhidian v0.3.6 for Windows x64 (ZIP)](https://github.com/Teaseedw/Zhidian/releases/download/v0.3.6/Zhidian-v0.3.6-Windows-x64.zip)** · [Release notes](https://github.com/Teaseedw/Zhidian/releases/tag/v0.3.6)

<img align="right" src="docs/leg-warmer.png" width="330" alt="Leg warmer mesh with staggered outline rows and edges along the purple seam">

Zhidian generates triangular meshes for artwork in existing Live2D Cubism `.cmo3` projects. It follows outlines, highlights, shadows and color boundaries. You can review one layer at a time, move individual vertices and save several batches together.

**v0.3.6 beta** · Windows x64 · Chinese interface · Local processing

In the leg warmer preview, the outside rows follow the hem. Inside the mesh, a chain of edges follows the purple seam through each bend.

## What’s new in v0.3.6

Choose **图层类型 → 自定义预设** (Layer type → Custom presets), then **从当前参数新建** (Create from current settings). Name the preset, save it and click **使用预设** (Use preset). You can reuse it across projects or apply it to a single layer. The layer type and automatic detection stay the same.

After meshing several layers, right-click one layer to change just its mesh.

- **撤销本层布点** (Undo meshing for this layer) restores the mesh it had before the last pass, including manually placed vertices.
- **本层重置为默认四点** (Reset to four vertices) restores a rectangular mesh on eligible layers. Protected layers and some bindings restrict this operation.

Both actions leave other layers untouched. The next automatic pass skips the restored layer until you click **取消手动** (Clear manual mesh). Undo history lasts for the current session. Save a copy before overwriting a project.

### Performance improvements in v0.3.5

Switching layers cancels stale previews. Zooming, panning and editing vertices reuse cached artwork and redraw smaller areas. Meshing large layers now takes less time and memory.

Thanks to [jiangxiaoyu1224](https://github.com/jiangxiaoyu1224) for improving large artwork previews, canvas navigation, mesh editing, meshing speed and memory usage in [PR #2](https://github.com/Teaseedw/Zhidian/pull/2).

### Layer tools in v0.3.4

Zhidian now recognizes **eyelashes** separately from hair and fine lines. On tapered lashes and hair tips, both edges and the center line meet at a single vertex.

In **高级参数** (Advanced settings), choose **仅外轮廓** (Outline only) for one or two rows along the outside edge, without texture fill. You can set the row count and Alpha threshold separately for each layer type.

Use **图层 → 按默认参数布点** to mesh checked layers with saved defaults. Assign a shortcut in **配置 → 快捷键设置**. If meshing fails, you can retry just those layers by subdividing the original triangles.

### Editing and recovery

Press **↑ / ↓** in the layer list or preview to switch layers. Your checkmarks stay in place and each layer remembers its view.

Use **Ctrl+M** to edit in the main window. Press **B** to draw a freehand selection, hold **Shift** to add to it and press **Delete** to remove selected vertices. To change the spacing in one area, open **图层 → 局部密度…** (Local density), circle complete faces and move the slider.

Reopen the original project after a crash to recover confirmed meshes. Unconfirmed edits are excluded.

## Try it on a project

1. Extract the entire ZIP, keep the folders together and run `织点.exe`. Open a copy of a `.cmo3` project that includes its original artwork.
2. Select a layer and click **预览当前层** (Preview). Zoom with the wheel and drag to pan. Use **单层参数** to adjust just this layer.
3. Check several layers with Ctrl or Shift and click **布点勾选层** (Mesh selected). Inspect the results and repeat with the next group. **一键布点剩余** processes eligible layers that still have their initial mesh.
4. Use **Ctrl+Shift+S** to save a new project. **Ctrl+S** also lets you replace the open file. Backups are optional and off by default. Check the result in Cubism, especially at extreme poses.

<br clear="right">

### Defaults

Overall and interior density start at 0.5 with two edge rows, texture weight 2.5 and color boundary sensitivity 0.8. Save your preferences under **配置 → 更改默认设置**. The automatic vertex budget is 100 times the number of ArtMesh layers. Set the budget to 0 to remove the cap.

Read the advanced settings and preview one layer before processing the rest. When a face outline and its base match in the same group, Zhidian reuses the outline vertices and adds a few interior points.

### Mesh controls

| Goal | Setting |
| --- | --- |
| Give small parts more detail | **大小区分度** adjusts density by visible canvas area. It defaults to 1. At 0 the adjustment is off. Increase it up to 3 for a stronger effect. |
| Keep an outline smooth | Choose two or three staggered rows. Adjust the distance between vertices along the outline separately from the gap between rows. |
| Follow a highlight more closely | Increase **纹理重视度** (Texture weight). Raise **色界灵敏度** to pick up smaller color changes. |
| Fill gaps between texture lines | Enable **空白处补点** (Fill flat areas). Reduce **空白补点间距** for a denser mesh. Run **布点勾选层** again on layers you already meshed. |
| Leave flat areas sparse | Turn off **空白处补点** (Fill flat areas). The mesh keeps its outline, texture edges and vertices required for coverage and connectivity. |
| Match both sides | Use automatic symmetry and mirrored-pair detection, or force left–right, top–bottom or both axes on a layer. |
| Reuse your settings | Estimate density and spacing from finished projects on your computer. Export the settings as a JSON profile. |

Existing clipping masks are preserved. Use Ctrl or Shift to select protected layers, then press Ctrl+U to unlock them. Glued meshes require confirmation and keep their bound vertices. Controllers that depend on the old mesh can still prevent remeshing. Check the report and review seams and deformations in Cubism.

## Build from source

Use PowerShell on Windows x64 with Python 3.11 x64, pip and the .NET 8 SDK. Run these commands from the repository root.

```powershell
py -3.11 -m venv .venv
.\.venv\Scripts\python.exe -m pip install --only-binary=:all: -r requirements.txt
.\.venv\Scripts\python.exe -B -m unittest discover -s tests
dotnet run --project tests/MeshDraftTests
.\build.ps1 -Python (Resolve-Path .\.venv\Scripts\python.exe).Path -UseCurrentEnvironment
```

The first build needs network access for dependencies and two checksum-verified Triangle source archives. Keep the entire `build-*/release/` folder together.

The Windows build uses the pinned `ziglang` wheel to compile [distance.c](src/distance.c). It checks the DLL against SciPy before packaging. Running Python directly from a checkout uses SciPy when the DLL is absent. The packaged app needs no compiler.

The WinForms app lives in [desktop](desktop), the Python engine in [src](src), and the presets and parameter definitions in [profiles](profiles). The [user guide](docs/使用说明.txt), [profile guide](docs/个人配置说明.md) and [change log](更新日志.txt) are in Chinese.

## Credits and licensing

Thanks to [jiangxiaoyu1224](https://github.com/jiangxiaoyu1224) for contributing layer navigation, mesh editing, local density, recovery and performance improvements in [PR #1](https://github.com/Teaseedw/Zhidian/pull/1).

Created by **茶籽qnq** (Teaseedw). Thanks to @水沝_淼 for [AutoPointStandalone](https://github.com/liushui7272/AutoPointStandalone), which inspired the staggered outline rows and separate controls for outline and interior density. Zhidian is an independent project unaffiliated with Live2D Inc.

The original Zhidian code is available under the [MIT License](LICENSE). The example artwork is excluded from the code license. Dependencies retain their own licenses. The [Triangle mesh generator](https://www.cs.cmu.edu/~quake/triangle.html) requires separate permission for commercial distribution. Review the [Triangle notices](docs/notices/Triangle-README.txt) and [third-party notices](docs/notices) before distributing a build.
