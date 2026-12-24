# Zhidian Beta v0.3.4 · English

Offline auto meshing for Live2D Cubism projects on Windows x64. Open an existing .cmo3 file, preview one layer and review the mesh before saving a new copy. Use **Settings → Advanced** for edge spacing, texture weight, symmetry and density. Profiles keep the same parameter keys as the original release. Preferences are saved separately under %LOCALAPPDATA%/Zhidian-EN.

## Run

Extract the complete Windows ZIP, then launch Zhidian.exe. Keep all folders beside the program. See [Guide](docs/Guide.txt), [Profiles](docs/Profiles.md) and [changes](Changelog.txt). Project and layer names keep the author's spelling.

## Build

Use Windows x64, Python 3.11 and the .NET 8 Windows Desktop SDK or a compatible newer SDK. From the project directory run the following in PowerShell.

    ./build.ps1 -Python python

The build prints the release folder. To run engine tests with dependencies from requirements.txt installed, use python -B -m unittest discover -s tests.

## Attribution

By Chazi (茶籽qnq) · [@ChaziWorks](https://x.com/ChaziWorks) · [Upstream project](https://github.com/Teaseedw/Zhidian)

Original code is MIT licensed. Third-party licenses apply separately. See [Credits](docs/Credits.txt), including the Triangle commercial distribution terms. Independent of Live2D. Thanks to jiangxiaoyu1224 for layer navigation, mesh editing, local density, recovery and performance improvements (https://github.com/Teaseedw/Zhidian/pull/1).

Thanks to @水沝_淼 for AutoPointStandalone.
