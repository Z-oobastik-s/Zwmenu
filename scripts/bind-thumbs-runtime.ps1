param(
    [Parameter(Mandatory = $true)]
    [string] $Dir
)

$ErrorActionPreference = 'Stop'
$app = Join-Path $Dir 'Zwmenu.runtimeconfig.json'
$thumb = Join-Path $Dir 'Zwmenu.Thumbs.runtimeconfig.json'
if (-not (Test-Path -LiteralPath $app) -or -not (Test-Path -LiteralPath $thumb)) {
    return
}

$j = Get-Content -LiteralPath $app -Raw -Encoding UTF8 | ConvertFrom-Json
$ver = $null
foreach ($f in @($j.runtimeOptions.includedFrameworks)) {
    if ($f.name -eq 'Microsoft.NETCore.App') {
        $ver = [string]$f.version
        break
    }
}
if ([string]::IsNullOrWhiteSpace($ver) -and $j.runtimeOptions.framework.name -eq 'Microsoft.NETCore.App') {
    $ver = [string]$j.runtimeOptions.framework.version
}
if ([string]::IsNullOrWhiteSpace($ver)) {
    return
}

$text = @"
{
  "runtimeOptions": {
    "tfm": "net8.0",
    "includedFrameworks": [
      {
        "name": "Microsoft.NETCore.App",
        "version": "$ver"
      }
    ],
    "configProperties": {
      "System.Reflection.Metadata.MetadataUpdater.IsSupported": false,
      "System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization": false,
      "CSWINRT_USE_WINDOWS_UI_XAML_PROJECTIONS": false
    }
  }
}
"@
Set-Content -LiteralPath $thumb -Value $text.TrimEnd() -Encoding utf8
