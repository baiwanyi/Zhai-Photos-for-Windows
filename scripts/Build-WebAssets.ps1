<#
.SYNOPSIS
    重新生成局域网 Web 前端产物（Tailwind 样式、lucide 图标 sprite、模板与脚本）。
.DESCRIPTION
    仅在修改 Web\src 或 Web\tools 后需要执行；产物 Web\dist 随仓库提交，
    dotnet build 因此不依赖 Node（CI 与未装 Node 的开发机均可直接构建）。
    用法：.\scripts\Build-WebAssets.ps1
    注意：Tailwind v4 要求 Node 20+；本脚本只做一次性构建，不进入 --watch 模式。
#>
param()

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$web = Join-Path $root 'src\ZhaiPhotos.WebServer\Web'

$pnpm = Get-Command pnpm -ErrorAction SilentlyContinue
if (-not $pnpm) {
    throw '未找到 pnpm，请先安装 Node.js 20+ 与 pnpm 后重试。'
}

Push-Location $web
try {
    & pnpm install --frozen-lockfile
    if ($LASTEXITCODE -ne 0) {
        throw "前端依赖安装失败（退出码 $LASTEXITCODE）。"
    }

    & pnpm run build
    if ($LASTEXITCODE -ne 0) {
        throw "前端构建失败（退出码 $LASTEXITCODE）。"
    }
}
finally {
    Pop-Location
}

Write-Host '前端产物已生成：src\ZhaiPhotos.WebServer\Web\dist（须随代码一并提交）。'
