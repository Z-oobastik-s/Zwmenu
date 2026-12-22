param(
  [Parameter(Mandatory = $true)][string]$OutDir,
  [Parameter(Mandatory = $true)][string]$Version
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$src = Join-Path $root "Zwmenu.Editor\Program.cs"
$info = Join-Path $root "Zwmenu.Editor\AssemblyInfo.cs"
$ico = Join-Path $root "Zwmenu\Assets\zwmenu-editor.ico"
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $src)) { throw "Net ishodnika redaktora" }
if (-not (Test-Path -LiteralPath $info)) { throw "Net svedeniy redaktora" }
if (-not (Test-Path -LiteralPath $ico)) { throw "Net ikonki redaktora" }
if (-not (Test-Path -LiteralPath $csc)) { throw "Net kompilyatora redaktora" }
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw "Plokhaya versiya" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding $true
$text = [IO.File]::ReadAllText($info, $utf8).Replace("0.0.0.0", ($Version + ".0"))
$asm = Join-Path $env:TEMP ("zwmenu-editor-asm-" + [guid]::NewGuid().ToString("N") + ".cs")
[IO.File]::WriteAllText($asm, $text, $utf8)

$exe = Join-Path $OutDir "ZwmenuEditor.exe"
& $csc /nologo /target:winexe /optimize+ /platform:x64 /codepage:65001 /win32icon:$ico /out:$exe $src $asm
$code = $LASTEXITCODE
Remove-Item -LiteralPath $asm -Force -ErrorAction SilentlyContinue
if ($code -ne 0) { exit $code }
if (-not (Test-Path -LiteralPath $exe)) { throw "ZwmenuEditor.exe ne sobralsya" }
