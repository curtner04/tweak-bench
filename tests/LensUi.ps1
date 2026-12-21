# Windows PowerShell -STA. Measures the real page without calling Window.Show or querying the computer.
param([string]$Binary = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Tweak Bench.exe'), [string]$Images)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase, System.Xaml
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Binary).Path)
$parent = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'build\StorageFixtures'))
$root = Join-Path $parent ([Guid]::NewGuid().ToString('N'))
$oldData = $env:TWEAKBENCH_DATA
$env:TWEAKBENCH_DATA = Join-Path $root 'isolated'
$flags = [Reflection.BindingFlags]'NonPublic, Instance'
function Get-LensField([string]$Name) {
    return ,$page.GetType().GetField($Name, $flags).GetValue($page)
}
function Set-LensField([string]$Name, $Value) {
    $page.GetType().GetField($Name, $flags).SetValue($page, $Value)
}
function Invoke-LensMethod([string]$Name, [object[]]$Arguments) {
    $page.GetType().GetMethod($Name, $flags).Invoke($page, $Arguments)
}
function Assert-LensUi($Value, [string]$Message) {
    if (-not $Value) { throw $Message }
    Write-Output "Passed $Message"
}
function Update-LensLayout {
    $until = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $shell.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
        if ([DateTime]::UtcNow -gt $until) { throw 'Storage Lens did not return to idle.' }
        if ($window.Ctx.IsBusy) { Start-Sleep -Milliseconds 10 }
    } while ($window.Ctx.IsBusy)
    $shell.Measure([Windows.Size]::new($width, 840))
    $shell.Arrange([Windows.Rect]::new(0,0,$width,840))
    $shell.UpdateLayout()
    $shell.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
    $shell.UpdateLayout()
}
function Save-LensView([string]$Name) {
    if (!$Images) { return }
    [void][IO.Directory]::CreateDirectory($Images)
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($width,840,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($shell)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create((Join-Path $Images ($Name + '.png')))
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}
try {
    $width = 1280
    $tree = Join-Path $root 'Example'
    foreach ($file in @('models\model-a.gguf', 'models\model-b.gguf', 'Temp\emulator.vhdx', 'Downloads\setup.exe', 'Screenshots\crop_1.png', 'CrashDumps\Sample.exe.1234.dmp')) {
        $path = Join-Path $tree $file
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        [IO.File]::WriteAllBytes($path, [byte[]]::new(8192))
    }
    $window = [TweakBench.App.AppWindow]::new([TweakBench.Core.MemorySystem]::Demo(), [TweakBench.Core.AppSettings]@{Theme='dark'}, $true)
    $shell = $window.Window.Content
    $page = $window.Pages | Where-Object Id -eq 'storage'
    $window.SearchFor('storage lens')
    Update-LensLayout
    $searchPage = $window.GetType().GetField('searchPage', $flags).GetValue($window)
    Assert-LensUi ($searchPage.Root.Children[0].Child.Children[2].Content -eq 'Open Storage Lens') 'search result'
    $window.Navigate('storage')
    $list = Get-LensField 'list'
    $tabs = Get-LensField 'tabs'
    Assert-LensUi ($tabs.Count -eq 8 -and $list.ItemTemplate) 'navigation and XAML resources'
    # Replace drive discovery and only allow the page to enumerate this explicit fixture.
    Set-LensField 'drivesLoading' $true
    Set-LensField 'drives' ([TweakBench.Tools.LensDrive[]]@(
        [TweakBench.Tools.LensDrive]@{Root='Q:\'; Total=4TB; Free=215GB; BinBytes=375MB; BinCount=5},
        [TweakBench.Tools.LensDrive]@{Root='R:\'; Total=1TB; Free=660GB; BinBytes=0; BinCount=0}))
    Invoke-LensMethod 'ShowDrives'
    $window.Ctx.IsDemo = $false
    (Get-LensField 'location').Text = $tree
    (Get-LensField 'accurate').IsChecked = $true
    Invoke-LensMethod 'Start'
    Update-LensLayout
    Assert-LensUi ($list.Items.Count -eq 6 -and $list.Items[0].Bytes -eq 49152) 'scan and immediate folders'
    $list.SelectedIndex = 1
    Update-LensLayout
    Assert-LensUi ($null -ne $list.ItemContainerGenerator.ContainerFromIndex(1)) 'virtualized list item'
    Save-LensView 'folders'
    Invoke-LensMethod 'Toggle' @($list.Items[1].Folder)
    Update-LensLayout
    Assert-LensUi ($list.Items.Count -eq 8) 'expanded folder with live file metadata'
    $tabs[1].IsChecked = $true
    Update-LensLayout
    Assert-LensUi ($list.Items.Count -eq 6) 'largest files'
    (Get-LensField 'filter').Text = 'gguf'
    Invoke-LensMethod 'First'
    Assert-LensUi ($list.Items.Count -eq 2) 'name filter'
    $tabs[2].IsChecked = $true
    Assert-LensUi ($list.Items.Count -eq 5) 'file types'
    $tabs[3].IsChecked = $true
    $width = 980
    [TweakBench.App.Theme]::Apply($window.Window.Resources, 'light')
    $list.SelectedIndex = 0
    Update-LensLayout
    Assert-LensUi ($list.Items.Count -ge 5 -and $list.ActualWidth -lt 730) 'narrow review layout'
    Save-LensView 'review'
    Set-LensField 'apps' ([TweakBench.Tools.LensApp[]]@([TweakBench.Tools.LensApp]@{Name='Sample'; Bytes=5GB}))
    $tabs[4].IsChecked = $true
    Assert-LensUi ($list.Items[0].Title -eq 'Sample') 'software inventory'
    $tabs[5].IsChecked = $true
    Assert-LensUi ($list.Items.Count -eq 3) 'searchable models and captures'
    Invoke-LensMethod 'Check' @($false)
    Update-LensLayout
    Assert-LensUi ($list.Items.Count -eq 2) 'hash results'
    # Inject a nonqualifying file into the checkbox view to verify safe preview rejection.
    $candidate = (Get-LensField 'scans')[0].Largest() | Where-Object Name -like '*.dmp'
    Set-LensField 'candidates' ([TweakBench.Tools.LensEntry[]]@($candidate))
    $tabs[6].IsChecked = $true
    Update-LensLayout
    $list.Items[0].Chosen = $true
    $window.Ctx.Engine.WrongUserReason = 'Fixture account mismatch.'
    Invoke-LensMethod 'Preview'
    Assert-LensUi ((Get-LensField 'progress').Text -eq 'Fixture account mismatch.') 'account mismatch guard'
    Set-LensField 'plan' ([TweakBench.Tools.LensCleanup]::Preview([string[]]@($candidate.Path), [Threading.CancellationToken]::None))
    Invoke-LensMethod 'ResetFilters'
    Update-LensLayout
    Assert-LensUi ($list.Items[0].Title -like 'Skip*' -and (Test-Path -LiteralPath $candidate.Path)) 'preview rejects nonstandard locations and preserves the file'
    Assert-LensUi (-not $tabs[0].IsEnabled) 'preview stays separate from browsing'
    Assert-LensUi (-not (Get-LensField 'options').Children[0].Children[1].IsEnabled) 'no removal for skipped items'
    Set-LensField 'plan' $null
    Invoke-LensMethod 'ResetFilters'
    Invoke-LensMethod 'Start'
    Invoke-LensMethod 'Stop'
    Update-LensLayout
    Assert-LensUi (-not $window.Ctx.IsBusy) 'stop returns the app to idle'
    Assert-LensUi (-not $window.Window.IsVisible) 'no window shown'
}
finally {
    $env:TWEAKBENCH_DATA = $oldData
    if ($root -and [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($root)) -eq $parent -and (Test-Path -LiteralPath $root)) {
        Remove-Item -LiteralPath $root -Force -Recurse
    }
}
