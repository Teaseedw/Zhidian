param([string]$Python='python', [switch]$UseCurrentEnvironment)
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
Push-Location -LiteralPath $PSScriptRoot
try {
    $work = Join-Path $PSScriptRoot ('build-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
    $out = Join-Path $work 'release'
    New-Item -ItemType Directory -Path $work | Out-Null
    if ($UseCurrentEnvironment) {
        $envPy=(Get-Command $Python -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    } else {
        & $Python -m venv --without-pip "$work/env"
        if ($LASTEXITCODE) {throw 'Need Python 3.11 x64'}
        $envPy=Join-Path $work 'env/Scripts/python.exe'
        & $Python -m pip --python $envPy install --only-binary=:all: --disable-pip-version-check -r requirements.txt
        if ($LASTEXITCODE) {throw 'Dependency install failed'}
    }
    $distance = Join-Path $work '_distance.dll'
    & $envPy -m ziglang cc -target x86_64-windows-gnu -mcpu=baseline -O3 -shared -o $distance src/distance.c
    if ($LASTEXITCODE) {throw 'Distance kernel build failed. Install the pinned build requirements.'}
    & $envPy -B tests/test_distance_fields.py $distance
    if ($LASTEXITCODE) {throw 'Distance kernel verification failed'}
    # Ship the exact, unmodified upstream sources with the Windows build.
    $sources = @(
        @('triangle-binding-source.zip','triangle','595b43eb6682992a0b1012b9671bf860c0e6ae56','740763D94EB6A758475A243D3FEDEAD4E6A5A852A9A37DA42CEEF6B9A22E542C'),
        @('triangle-c-source.zip','triangle-c','8b9e1046e5cddab1298d3204f10c93665836cf99','6653C5CD8EF9B4864AE0AFE53A20F48BA4EA38451BA203739D958E85BC53BC0C')
    )
    foreach ($item in $sources) {
        $file,$repo,$rev,$sha = $item
        $cached = Join-Path 'docs/notices' $file
        $target = Join-Path $work $file
        if (Test-Path -LiteralPath $cached) {
            Copy-Item -LiteralPath $cached -Destination $target
        } else {
            Invoke-WebRequest -UseBasicParsing -Uri "https://codeload.github.com/drufat/$repo/zip/$rev" -OutFile $target
        }
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $sha) {
            throw "Unexpected checksum for $file. Check the upstream snapshot before rebuilding."
        }
    }
    & $envPy -m PyInstaller --log-level WARN --name mesh --add-binary "$distance;." --onedir --paths src --distpath "$work/dist" --specpath "$work" --workpath "$work/temp" --copy-metadata numpy --copy-metadata scipy --copy-metadata pillow --copy-metadata triangle --hidden-import triangle.core --hidden-import PIL.PngImagePlugin --exclude-module PIL.PsdImagePlugin --hidden-import PIL.JpegImagePlugin --hidden-import scipy.sparse.csgraph --exclude-module matplotlib --exclude-module pytest --exclude-module tkinter --exclude-module IPython --noupx src/mesh.py
    if ($LASTEXITCODE) {throw 'Engine build failed'}
    dotnet publish desktop/PointStudio.csproj -c Release --self-contained true -r win-x64 -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:UseSharedCompilation=false --source https://api.nuget.org/v3/index.json -o $out
    if ($LASTEXITCODE) {throw 'Windows UI build failed'}
    Copy-Item -LiteralPath "$work/dist/mesh" -Destination "$out/engine" -Recurse
    Copy-Item -LiteralPath 'profiles' -Destination "$out/profiles" -Recurse
    if(Test-Path -LiteralPath 'docs') {Copy-Item 'docs/*' -Destination $out -Recurse}
    foreach ($item in $sources) {
        Copy-Item -LiteralPath (Join-Path $work $item[0]) -Destination "$out/notices" -Force
    }
    Copy-Item -LiteralPath '更新日志.txt'  -Destination $out
    Copy-Item -LiteralPath 'LICENSE' -Destination $out
    Write-Output $out
}
finally { Pop-Location }
