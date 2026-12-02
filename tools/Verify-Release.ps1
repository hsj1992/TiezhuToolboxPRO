#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$ExpectedTag
)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$published = [IO.Path]::GetFullPath($PublishDirectory)
$output = [IO.Path]::GetFullPath($OutputDirectory)
[xml]$project = Get-Content -LiteralPath (Join-Path $repository 'src/TiezhuToolbox/TiezhuToolbox.csproj') -Raw
$projectVersion = [version]($project.Project.PropertyGroup.Version | Where-Object { $_ })
$targetFramework = $project.Project.PropertyGroup.TargetFramework | Where-Object { $_ }
if ($targetFramework -notmatch '^net(\d+\.\d+)-windows') { throw "无法从目标框架读取运行时版本：$targetFramework" }
$runtimeVersion = $Matches[1]
$releaseTag = "v$($projectVersion.ToString(3))"
if ($ExpectedTag -and $ExpectedTag -cne $releaseTag) { throw "发布标签 $ExpectedTag 与项目版本 $releaseTag 不符" }
if (Test-Path -LiteralPath $output) { throw "验收目录必须是新目录，避免旧报告冒充成功：$output" }
$executables = @(Get-ChildItem -LiteralPath $published -Filter '*.exe' -File)
if ($executables.Count -ne 1) { throw '发布目录必须且只能含一个顶层 EXE' }
$otherEntries = @(Get-ChildItem -LiteralPath $published | Where-Object {
    if ($_.PSIsContainer) { $_.Name -ne 'licenses' }
    else { $_.Extension -notin @('.exe', '.pdb') -and $_.Name -ne 'LICENSE' }
})
if ($otherEntries.Count -ne 0) { throw '发布目录含非单文件发布的依赖文件' }
$notices = @{
    'LICENSE' = 'LICENSE'
    'licenses/README.md' = 'licenses/README.md'
    'licenses/Apache-2.0.txt' = 'licenses/Apache-2.0.txt'
    'licenses/ADB-NOTICE.txt' = 'platform-tools/NOTICE.txt'
    'licenses/dotnet-LICENSE.txt' = $null
    'licenses/dotnet-THIRD-PARTY-NOTICES.txt' = $null
    'licenses/WindowsDesktop-LICENSE.txt' = $null
    'licenses/ONNXRuntime-LICENSE.txt' = $null
    'licenses/ONNXRuntime-THIRD-PARTY-NOTICES.txt' = $null
}
$noticeHashes = @{}
foreach ($name in $notices.Keys) {
    $notice = Get-Item -LiteralPath (Join-Path $published $name)
    if ($notice.PSIsContainer -or $notice.Length -eq 0) { throw "发布许可文件无效：$name" }
    $publishHash = (Get-FileHash -LiteralPath $notice.FullName -Algorithm SHA256).Hash
    if ($notices[$name]) {
        $sourceHash = (Get-FileHash -LiteralPath (Join-Path $repository $notices[$name]) -Algorithm SHA256).Hash
        if ($publishHash -ne $sourceHash) { throw "发布许可文件与源码不符：$name" }
    }
    $noticeHashes[$name] = $publishHash
}
New-Item -ItemType Directory -Path $output | Out-Null
$isolated = Join-Path $output '独立 验收'
$working = Join-Path $output 'empty-cwd'
$unicodeMarker = [char]::ConvertFromUtf32(0x1F9EA)
$bundle = Join-Path $output "bundle-extract-$unicodeMarker"
$userRoot = Join-Path $output 'isolated-user'
New-Item -ItemType Directory -Path $isolated, $working, $bundle, $userRoot | Out-Null
$executable = Join-Path $isolated $executables[0].Name
Copy-Item -LiteralPath $executables[0].FullName -Destination $executable
$fixture = Join-Path $repository 'tools/OcrTest/Fixtures/OcrConversion/before-reforge.png'
$expected = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($fixture, '.expected.json')) -Raw | ConvertFrom-Json
$sample = Join-Path $isolated "测试 截图 $unicodeMarker.png"
Copy-Item -LiteralPath $fixture -Destination $sample
$expectedHashes = @{}
foreach ($folder in @('src/TiezhuToolbox/Assets', 'platform-tools')) {
    $source = Join-Path $repository $folder
    foreach ($file in Get-ChildItem -LiteralPath $source -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($source, $file.FullName).Replace('\', '/')
        # 与项目文件的内容拷贝规则一致；图标为 EmbeddedResource，另由包内自检验证。
        if ($folder -like '*Assets') {
            if ($file.Extension -notin @('.png', '.onnx', '.txt', '.json', '.wav')) { continue }
            $key = 'Assets/' + $relative
        } else {
            if ($relative -notin @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'NOTICE.txt')) { continue }
            $key = 'platform-tools/' + $relative
        }
        $expectedHashes[$key] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
}
foreach ($run in 1..2) {
    $report = Join-Path $output "self-check-$run.json"
    $start = [Diagnostics.ProcessStartInfo]::new($executable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $working
    $start.ArgumentList.Add('--self-check')
    $start.ArgumentList.Add($report)
    $start.ArgumentList.Add($sample)
    $start.Environment['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = $bundle
    $start.Environment['TIEZHU_TOOLBOX_USER_ROOT'] = $userRoot
    $start.Environment['DOTNET_ROOT'] = Join-Path $output 'no-dotnet-runtime'
    $start.Environment['DOTNET_ROOT_X64'] = Join-Path $output 'no-dotnet-runtime'
    $start.Environment['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        if (-not $process.Start()) { throw '发布程序未启动' }
        if (-not $process.WaitForExit(60000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw '发布包自检超过 60 秒'
        }
        if (-not (Test-Path -LiteralPath $report)) { throw "自检未生成报告，退出码 $($process.ExitCode)" }
        $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        if ($process.ExitCode -ne 0 -or -not $result.Success) { throw "自检失败：$($result.Errors -join '；')" }
        if (([version]$result.Version).ToString(3) -ne $projectVersion.ToString(3)) { throw '发布 EXE 版本与项目版本不符' }
        if (([version]$result.Runtime).ToString(2) -ne $runtimeVersion) { throw '发布 EXE 运行时版本与目标框架不符' }
        $base = [IO.Path]::GetFullPath($result.BaseDirectory)
        if (-not $base.StartsWith($bundle + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw '资源没有从本次隔离的单文件解压目录加载'
        }
        foreach ($key in $expectedHashes.Keys) {
            $actual = $result.ResourceHashes.PSObject.Properties[$key]
            if ($null -eq $actual -or $actual.Value -ne $expectedHashes[$key]) { throw "发布资源缺失或与源码不符：$key" }
        }
        foreach ($field in @('Level', 'EnhanceLevel', 'Quality', 'MainStatName', 'MainStatValue', 'SetName', 'Score')) {
            if ($result.Sample.$field -ne $expected.$field) { throw "发布包 OCR 的 $field 与固定预期不符" }
        }
        if ($result.Sample.SubStats.Count -ne $expected.SubStats.Count) { throw '发布包 OCR 词条数不符' }
        for ($i = 0; $i -lt $expected.SubStats.Count; $i++) {
            foreach ($field in @('Name', 'Value', 'EnhanceValue', 'RollCount', 'IsConverted')) {
                $actualValue = $result.Sample.SubStats[$i].$field
                $expectedValue = $expected.SubStats[$i].$field
                # 固定样例省略的字段沿用 C# 模型默认值，不能把缺省 false/0 当作差异。
                if ($field -eq 'IsConverted') { $actualValue = [bool]$actualValue; $expectedValue = [bool]$expectedValue }
                if ($field -eq 'RollCount') { $actualValue = [int]$actualValue; $expectedValue = [int]$expectedValue }
                if ($actualValue -ne $expectedValue) { throw "发布包 OCR 词条 $i 的 $field 不符" }
            }
        }
        if (@(Get-ChildItem -LiteralPath $userRoot -Recurse -File).Count -gt 0) { throw '自检意外写入用户配置' }
        Write-Output "发布包第 $run 次自检通过：$($expectedHashes.Count) 项资源哈希、原生推理、随包 ADB 及固定 OCR"
    } finally { $process.Dispose() }
}
$summary = [ordered]@{
    Success = $true
    Tag = $releaseTag
    Version = $result.Version
    Runtime = $result.Runtime
    UpdateRepository = $result.UpdateRepository
    UpdateEndpoint = $result.UpdateEndpoint
    Executable = $executable
    Sha256 = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
    Bytes = (Get-Item -LiteralPath $executable).Length
    VerifiedResources = $expectedHashes.Count
    LicenseHashes = $noticeHashes
    Runs = 2
    Reports = @('self-check-1.json', 'self-check-2.json')
}
$summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'verification.json') -Encoding utf8
Write-Output "发布验收完成：$output"
