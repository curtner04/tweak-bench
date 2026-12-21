# Windows PowerShell. No real tray registrations, user desktop windows, app instance or updater.
param([string]$Binary = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Tweak Bench.exe'))
$ErrorActionPreference = 'Stop'
$parent = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'build\TrayFixtures'))
$root = Join-Path $parent ([Guid]::NewGuid().ToString('N'))
$oldData = $env:TWEAKBENCH_DATA
$env:TWEAKBENCH_DATA = Join-Path $root 'isolated'
try {
    [void][IO.Directory]::CreateDirectory($env:TWEAKBENCH_DATA)
    Add-Type -AssemblyName PresentationCore,PresentationFramework,WindowsBase,System.Xaml
    $exe = (Resolve-Path -LiteralPath $Binary).Path
    [void][Reflection.Assembly]::LoadFrom($exe)
    # Add-Type interprets paths without a .dll suffix as assembly names.
    $reference = Join-Path $root 'AppReference.dll'
    Copy-Item -LiteralPath $exe -Destination $reference
    $references = @($reference, 'System.dll', 'System.Core.dll', 'System.Xaml.dll', [Windows.Window].Assembly.Location, [Windows.Media.Visual].Assembly.Location, [Windows.Threading.Dispatcher].Assembly.Location)
    Add-Type -Path (Join-Path $PSScriptRoot 'ui\TrayUi.cs') -ReferencedAssemblies $references
    [TrayUi]::Run()
}
finally {
    $env:TWEAKBENCH_DATA = $oldData
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($root)) -eq $parent -and (Test-Path -LiteralPath $root)) {
        Remove-Item -LiteralPath $root -Force -Recurse
    }
}
