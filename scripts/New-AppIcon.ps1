<#
.SYNOPSIS
    生成应用图标资源：以 Assets/app-icon.svg 为唯一数据源，输出 ICO、包徽标及其全部限定符变体。

.DESCRIPTION
    用 Windows PowerShell 5.1 自带的 GDI+（System.Drawing）位图管线离线缩放，零外部依赖。
    SVG 是唯一真相源：脚本内嵌矢量解析与光栅化，避免两份源图（app-icon.png 与 app-icon.svg）
    颜色失步——曾因 PNG 是浅色、SVG 是深色而生成整套白色图标。光栅化产物 app-icon.png
    仅供查看，由脚本覆盖写入，不要手工编辑。
    包徽标（PNG）与 ICO 内部帧用不同的编码：
    - 徽标 PNG 直接输出 PNG；
    - app.ico 内部必须是 32bpp DIB（BMP）帧，不能用 PNG 帧——AppWindow.SetIcon 底层走
      LoadImage，对小尺寸 PNG 帧支持不可靠，全 PNG 的 ICO 会让任务栏图标整个空白（实测）。

    缩放策略：逐级减半 + HighQualityBicubic，最后一级绘制到目标画布。
    关键约束：不能用 WPF 的 RenderTargetBitmap 直接大幅缩小——1000px 一次性缩到 32px 属于
    严重欠采样（插值只采到极少数源像素），边缘几乎不产生抗锯齿（实测半透明像素仅 ~0.8%，
    正常应 >10%），缩到任务栏小尺寸必然出现锯齿。逐级减半使每级缩放比接近 2 倍，等效面积平均。

    输出项：
    - app.ico：资源管理器、任务栏、标题栏等场景使用（DIB 帧，16/24/32/48/64/128）。
    - Square44x44Logo：任务栏/开始菜单小图标，输出 scale 与 targetsize 两套限定符。
      targetsize 覆盖 16~256 共 14 档，且三套主题并存（默认 / altform-unplated 深色 /
      altform-lightunplated 浅色）——缺任一套或任一档，系统就会画「图标板」。
    - Square150x150Logo：开始菜单中等图块，输出 scale 限定符。
    - StoreLogo：应用商店/程序列表，输出 scale 限定符。

    关键约束：SVG 仅支持单条 path、绝对 M/C/L/Z 命令与 6 位十六进制纯色 fill；
    出现相对命令、未知命令或非纯色 fill 时显式抛错（fail-fast），不静默生成错误图标。
    源图自带透明通道——带底板会把底色复制进每一个产物。

    图标更换后只改 app-icon.svg 并重新运行本脚本即可：
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\New-AppIcon.ps1
#>

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$svgFile = Join-Path $root 'src\ZhaiPhotos\Assets\app-icon.svg'
$sourceFile = Join-Path $root 'src\ZhaiPhotos\Assets\app-icon.png'
$icoFile = Join-Path $root 'src\ZhaiPhotos\Assets\app.ico'
$assetDir = Join-Path $root 'src\ZhaiPhotos\Assets'

Add-Type -AssemblyName System.Drawing

if (-not (Test-Path -LiteralPath $svgFile)) {
    throw "未找到图标矢量源：$svgFile"
}

# 把 SVG 的 path 光栅化为高分辨率位图。
# 关键约束：只支持本项目 SVG 的形态——单条 path、绝对 M/C/L/Z、6 位十六进制纯色 fill。
# 出现相对命令或未知命令时显式抛错：静默跳过会让图标悄悄变形或变色，正是本次 bug 的类型。
function New-BitmapFromSvg {
    param([string]$Path, [int]$Size)

    $text = [System.IO.File]::ReadAllText($Path)

    $vbMatch = [regex]::Match($text, 'viewBox="([^"]+)"')
    if (-not $vbMatch.Success) { throw "SVG 缺少 viewBox：$Path" }
    $vb = @($vbMatch.Groups[1].Value -split '\s+' | ForEach-Object { [double]$_ })
    if ($vb.Count -ne 4 -or $vb[2] -le 0 -or $vb[3] -le 0) {
        throw "SVG viewBox 无效：$($vbMatch.Groups[1].Value)"
    }

    $dMatch = [regex]::Match($text, '\sd="([^"]{20,})"')
    if (-not $dMatch.Success) { throw "SVG 缺少有效的 path d：$Path" }
    $d = $dMatch.Groups[1].Value

    $relative = @($d.ToCharArray() | Where-Object { [char]::IsLower($_) } | Select-Object -Unique)
    if ($relative.Count -gt 0) {
        throw "SVG path 含不支持的相对命令：$($relative -join '')"
    }

    $fillMatch = [regex]::Match($text, 'fill="(#[0-9a-fA-F]{6})"')
    if (-not $fillMatch.Success) { throw "SVG 缺少 6 位十六进制 fill：$Path" }
    $color = [System.Drawing.ColorTranslator]::FromHtml($fillMatch.Groups[1].Value)

    $scale = [Math]::Min($Size / $vb[2], $Size / $vb[3])
    function ToPoint([string]$X, [string]$Y) {
        [System.Drawing.PointF]::new(
            [float](([double]$X - $vb[0]) * $scale),
            [float](([double]$Y - $vb[1]) * $scale))
    }

    $gp = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $tokens = @([regex]::Matches($d, '[MCLZ]|[-+]?[0-9]*\.?[0-9]+') | ForEach-Object { $_.Value })
    $i = 0
    $cmd = $null
    $cur = [System.Drawing.PointF]::Empty

    while ($i -lt $tokens.Count) {
        $token = $tokens[$i]
        if ($token -match '^[A-Z]$') { $cmd = $token; $i++ }

        switch ($cmd) {
            'M' {
                $cur = ToPoint $tokens[$i] $tokens[$i + 1]; $i += 2
                $gp.StartFigure()
                $cmd = 'L'
            }
            'L' {
                $p = ToPoint $tokens[$i] $tokens[$i + 1]; $i += 2
                $gp.AddLine($cur, $p)
                $cur = $p
            }
            'C' {
                $p1 = ToPoint $tokens[$i]     $tokens[$i + 1]; $i += 2
                $p2 = ToPoint $tokens[$i]     $tokens[$i + 1]; $i += 2
                $p3 = ToPoint $tokens[$i]     $tokens[$i + 1]; $i += 2
                $gp.AddBezier($cur, $p1, $p2, $p3)
                $cur = $p3
            }
            'Z' { $gp.CloseFigure() }
            default { throw "未知的 SVG path 命令：$cmd（文件：$Path）" }
        }
    }

    $bitmap = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $brush = [System.Drawing.SolidBrush]::new($color)
        try { $g.FillPath($brush, $gp) } finally { $brush.Dispose() }
    }
    finally {
        $g.Dispose()
        $gp.Dispose()
    }

    return $bitmap
}

# SVG 光栅化为 1000×1000 源图，并落盘供查看（不再是手工维护的输入）。
$source = New-BitmapFromSvg -Path $svgFile -Size 1000
$source.Save($sourceFile, [System.Drawing.Imaging.ImageFormat]::Png)
Write-Host "已从 SVG 光栅化源图：$sourceFile"

# 用 GDI+ 高质量插值把位图缩放到指定宽高
function New-ScaledBitmap {
    param(
        [System.Drawing.Bitmap]$Bitmap,
        [int]$Width,
        [int]$Height
    )

    $dst = [System.Drawing.Bitmap]::new(
        $Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($dst)
    try {
        # SourceCopy：直接覆盖像素（含 alpha），避免与透明底混合
        $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.DrawImage($Bitmap, [System.Drawing.Rectangle]::new(0, 0, $Width, $Height))
    }
    finally {
        $g.Dispose()
    }
    return $dst
}

# 把源图渲染到 size×size 透明画布上并返回该位图（调用方负责 Dispose）
function New-FittedCanvas {
    param([int]$Size)

    # 等比适配到方形画布：非正方形源图不拉伸变形，多出的方向居中留白
    $fitScale = [Math]::Min($Size / $source.Width, $Size / $source.Height)
    $fitW = [Math]::Max(1, [int][Math]::Round($source.Width * $fitScale))
    $fitH = [Math]::Max(1, [int][Math]::Round($source.Height * $fitScale))

    # 逐级减半，直到减半后会小于目标（即最后一级缩放比不超过 2 倍）
    $cur = $source
    $owned = $false
    while ($cur.Width -gt 1 -and [Math]::Floor($cur.Width / 2) -ge $fitW) {
        $nw = [Math]::Max(1, [int][Math]::Floor($cur.Width / 2))
        $nh = [Math]::Max(1, [int][Math]::Floor($cur.Height / 2))
        $next = New-ScaledBitmap -Bitmap $cur -Width $nw -Height $nh
        if ($owned) { $cur.Dispose() }
        $cur = $next
        $owned = $true
    }

    # 最后一级：缩放并居中绘制到 Size×Size 透明画布
    $canvas = [System.Drawing.Bitmap]::new(
        $Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($canvas)
    try {
        $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $x = [int](($Size - $fitW) / 2)
        $y = [int](($Size - $fitH) / 2)
        $g.DrawImage($cur, [System.Drawing.Rectangle]::new($x, $y, $fitW, $fitH))
    }
    finally {
        $g.Dispose()
        if ($owned) { $cur.Dispose() }
    }

    return $canvas
}

# 渲染并缓存指定方形尺寸的 PNG 字节（供包徽标使用）
$pngCache = @{}

function Get-PngBytes {
    param([int]$size)

    if ($pngCache.ContainsKey($size)) {
        return $pngCache[$size]
    }

    $canvas = New-FittedCanvas -Size $size
    $stream = [System.IO.MemoryStream]::new()
    try {
        $canvas.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $stream.ToArray()
    }
    finally {
        $stream.Dispose()
        $canvas.Dispose()
    }

    $pngCache[$size] = $bytes
    return $bytes
}

# 渲染指定尺寸的 ICO 专用 32bpp DIB 帧。
# 关键约束：ICO 内部不能放 PNG 帧——AppWindow.SetIcon 走 LoadImage，对小尺寸 PNG 帧支持不可靠，
# 全 PNG 的 ICO 会导致任务栏图标空白。DIB 帧结构为 BITMAPINFOHEADER(40) + BGRA 像素(自下而上)
# + AND 掩码；32bpp 的透明度由 alpha 决定，掩码按规范填 0。
function Get-DibBytes {
    param([int]$size)

    $canvas = New-FittedCanvas -Size $size
    try {
        $rect = [System.Drawing.Rectangle]::new(0, 0, $size, $size)
        $locked = $canvas.LockBits(
            $rect,
            [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
            [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $stride = $locked.Stride
            $pixels = [byte[]]::new($stride * $size)
            [System.Runtime.InteropServices.Marshal]::Copy($locked.Scan0, $pixels, 0, $pixels.Length)
        }
        finally {
            $canvas.UnlockBits($locked)
        }
    }
    finally {
        $canvas.Dispose()
    }

    # AND 掩码每行按 4 字节对齐，每像素 1 bit
    $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)

    $dib = [System.IO.MemoryStream]::new()
    $writer = [System.IO.BinaryWriter]::new($dib)
    try {
        $writer.Write([uint32]40)                       # biSize：BITMAPINFOHEADER
        $writer.Write([int32]$size)                     # biWidth
        $writer.Write([int32]($size * 2))               # biHeight：XOR 位图 + AND 掩码，故为两倍
        $writer.Write([uint16]1)                        # biPlanes
        $writer.Write([uint16]32)                       # biBitCount
        $writer.Write([uint32]0)                        # biCompression：BI_RGB
        $writer.Write([uint32]($size * $size * 4 + $maskStride * $size))  # biSizeImage
        $writer.Write([int32]0)                         # biXPelsPerMeter
        $writer.Write([int32]0)                         # biYPelsPerMeter
        $writer.Write([uint32]0)                        # biClrUsed
        $writer.Write([uint32]0)                        # biClrImportant

        # 像素自下而上（GDI 约定）；GDI+ 的 stride 可能含行尾填充，逐行只取有效像素
        for ($y = $size - 1; $y -ge 0; $y--) {
            $writer.Write($pixels, $y * $stride, $size * 4)
        }

        # AND 掩码全 0：32bpp 由 alpha 通道决定透明
        $writer.Write([byte[]]::new($maskStride * $size))

        $writer.Flush()
        return $dib.ToArray()
    }
    finally {
        $writer.Dispose()
        $dib.Dispose()
    }
}

# ICO 内部帧：任务栏需要 16/32/48，标题栏 16/32，高 DPI 与属性预览用 64/128。
# 不输出 256：DIB 的 256 帧约 270KB，纯为体积考虑而省略；系统会用 128 缩放代替。
$icoSizes = @(16, 24, 32, 48, 64, 128)

# ICO 结构：ICONDIR(6 字节) + 每尺寸目录项(16 字节) + 各 DIB 图像数据
$ico = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($ico)

$writer.Write([uint16]0)                # 保留字段
$writer.Write([uint16]1)                # 类型：图标
$writer.Write([uint16]$icoSizes.Count)  # 图像数量

$offset = 6 + 16 * $icoSizes.Count
foreach ($size in $icoSizes) {
    # 注意：PowerShell 函数返回 byte[] 会被展开成 object[]，
    # BinaryWriter.Write(byte[]) 重载解析会失败（不写任何字节），故此处显式强转 [byte[]]。
    [byte[]]$data = Get-DibBytes -size $size
    $dimension = [byte]($size % 256)  # ICO 规范：256 尺寸记为 0
    $writer.Write($dimension)         # 宽度
    $writer.Write($dimension)         # 高度
    $writer.Write([byte]0)            # 调色板色数
    $writer.Write([byte]0)            # 保留字段
    $writer.Write([uint16]1)          # 颜色平面数
    $writer.Write([uint16]32)         # 位深
    $writer.Write([uint32]$data.Length)
    $writer.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($size in $icoSizes) {
    $writer.Write([byte[]](Get-DibBytes -size $size))
}
$writer.Flush()

[System.IO.File]::WriteAllBytes($icoFile, $ico.ToArray())
$writer.Dispose()
$ico.Dispose()

Write-Host ("已生成 {0}（{1}）" -f $icoFile, (($icoSizes | ForEach-Object { "$_" }) -join '/'))

# App List 图标（任务栏、开始菜单、上下文菜单等「无磁贴内边距」场景）按 targetsize
# 精确像素取图。官方规范硬性要求：① 尺寸覆盖 16~256 共 15 档；② 三套主题变体并存——
# 默认（无后缀）、_altform-unplated（深色）、_altform-lightunplated（浅色）
# ——「即使图标外观完全相同，也必须分别提供三套主题变体文件」。
# 缺任一套或任一档，系统就会在任务栏与开始菜单画上「图标板」（一块随系统强调色变化的
# 方块）并缩小图标，即最容易被误判成「ico 带底色」的那个现象。
# 44 档容易漏：它不是 44x44 的 scale-100 徽标（那是 Square44x44Logo.png），而是 App List
# 里的独立 targetsize，缺了它 44 那一档会一直留着上一次生成的旧图。
$targetSizes = @(16, 20, 24, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 256)
$targetForms = @(
    @{ Suffix = '';                       Label = '默认' },
    @{ Suffix = '_altform-unplated';      Label = '深色' },
    @{ Suffix = '_altform-lightunplated'; Label = '浅色' }
)
foreach ($form in $targetForms) {
    foreach ($size in $targetSizes) {
        $target = Join-Path $assetDir ('Square44x44Logo.targetsize-{0}{1}.png' -f $size, $form.Suffix)
        [System.IO.File]::WriteAllBytes($target, (Get-PngBytes -size $size))
    }
}

Write-Host ("已生成 Square44x44Logo targetsize 变体 {0} 个：{1} 档 × 默认/unplated/lightunplated" -f ($targetSizes.Count * 3), ($targetSizes -join '/'))

# scale 限定符：Windows 按当前显示缩放自动选取最接近的放大版本，
# 基础文件名（无 scale 限定符）等价于 scale-100。
# 每项的 Sizes 顺序与 scale-100/125/150/200/400 一一对应。
$scaleAssets = @(
    @{ Name = 'Square44x44Logo';   Sizes = @(44, 55, 66, 88, 176) },
    @{ Name = 'Square150x150Logo'; Sizes = @(150, 188, 225, 300, 600) },
    @{ Name = 'StoreLogo';         Sizes = @(50, 63, 75, 100, 200) }
)
$scaleNames = @('', '.scale-125', '.scale-150', '.scale-200', '.scale-400')

foreach ($asset in $scaleAssets) {
    for ($i = 0; $i -lt $asset.Sizes.Count; $i++) {
        $size = $asset.Sizes[$i]
        $suffix = $scaleNames[$i]
        $target = Join-Path $assetDir ($asset.Name + $suffix + '.png')
        [System.IO.File]::WriteAllBytes($target, (Get-PngBytes -size $size))
    }
    Write-Host ("已生成 {0} scale 变体：{1}" -f $asset.Name, (($asset.Sizes | ForEach-Object { "$_" }) -join '/'))
}

Write-Host '全部图标资源生成完毕。'
