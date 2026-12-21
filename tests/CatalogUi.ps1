# Windows PowerShell -STA. Lay out the actual app pages with demo data, without showing a window.
param([string]$Binary = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Tweak Bench.exe'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,PresentationFramework,WindowsBase,System.Xaml,UIAutomationProvider
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Binary).Path)
$parent = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'build\CatalogFixtures'))
$root = Join-Path $parent ([Guid]::NewGuid().ToString('N'))
$oldData = $env:TWEAKBENCH_DATA
$env:TWEAKBENCH_DATA = Join-Path $root 'data'
function Get-CatalogField($Object, $Name) {
    return ,$Object.GetType().GetField($Name, [Reflection.BindingFlags]'Instance, NonPublic').GetValue($Object)
}
function Assert-Catalog($Condition, $Label) {
    if (!$Condition) { throw "Catalog check failed - $Label" }
}
function Update-CatalogLayout([int]$Width, [int]$Height) {
    $shell.Measure([Windows.Size]::new($Width, $Height))
    $shell.Arrange([Windows.Rect]::new(0, 0, $Width, $Height))
    $shell.UpdateLayout()
    $shell.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
    $shell.UpdateLayout()
}
function Toggle-CatalogChoice($Box) {
    $peer = [Windows.Automation.Peers.CheckBoxAutomationPeer]::new($Box)
    $peer.GetPattern([Windows.Automation.Peers.PatternInterface]::Toggle).Toggle()
}
try {
    [void][IO.Directory]::CreateDirectory($env:TWEAKBENCH_DATA)
    $settings = [TweakBench.Core.AppSettings]@{Theme='dark'; CheckForUpdates=$false}
    $system = [TweakBench.Core.MemorySystem]::Demo()
    $window = [TweakBench.App.AppWindow]::new($system, $settings, $true)
    $window.SkipAutoRefresh = $true
    $shell = $window.Window.Content
    $scroll = Get-CatalogField $window 'scroll'
    $origin = [Windows.Point]::new(0, 0)
    foreach ($id in 'install','apps') {
        $window.Navigate($id)
        $page = $window.Pages | Where-Object Id -eq $id
        $rows = Get-CatalogField $page 'rows'
        foreach ($width in 1280,980,1920) {
            $theme = if ($width -eq 980) { 'light' } else { 'dark' }
            [TweakBench.App.Theme]::Apply($window.Window.Resources, $theme)
            $height = if ($width -eq 980) { 640 } else { 840 }
            Update-CatalogLayout $width $height
            $visible = @()
            foreach ($row in $rows) {
                $cell = $row.Container
                $pos = $cell.TranslatePoint($origin, $scroll)
                Assert-Catalog ($cell.ActualWidth -gt 0 -and $pos.X -ge 0 -and $pos.X + $cell.ActualWidth -le $scroll.ActualWidth) "$id fits at $width"
                Assert-Catalog ($row.Box.Content.ActualHeight -le $cell.ActualHeight -and $row.Box.IsTabStop) "$id label fits and has a keyboard target"
                if ($pos.Y -ge 0 -and $pos.Y + $cell.ActualHeight -le $scroll.ViewportHeight) { $visible += $row.App }
            }
            $columns = @($rows | Where-Object { $_.Container.TranslatePoint($origin, $scroll).Y -eq $rows[0].Container.TranslatePoint($origin, $scroll).Y }).Count
            $minColumns = @{980=2;1280=3;1920=5}
            Assert-Catalog ($columns -ge $minColumns[$width]) "$id column count at $width"
            if ($width -eq 1280) {
                Assert-Catalog ($visible.Count -ge 12) "$id default layout"
                if ($id -eq 'install') {
                    Assert-Catalog (($visible.Category -contains 'Utilities') -and ($visible.Category -contains 'Browsers')) 'both first groups in view'
                }
            }
            Write-Output "$id at $width x $height client area - $columns columns, $($visible.Count) fully visible"
        }

        if ($id -eq 'install') {
            $button = Get-CatalogField $page 'installButton'
            $search = $page.HeaderActions
            Assert-Catalog (!$button.IsEnabled -and !$rows[0].Box.IsEnabled -and $rows[1].Box.IsEnabled) 'installed apps disabled'
            Toggle-CatalogChoice $rows[1].Box
            $scroll.ScrollToEnd()
            Update-CatalogLayout 1280 840
            $search.Text = 'Opera.OperaGX'
            Update-CatalogLayout 1280 840
            $shown = @($rows | Where-Object { $_.Container.Visibility -eq 'Visible' })
            Assert-Catalog ($shown.Count -eq 1 -and $shown[0].Box.ToolTip -eq 'Opera.OperaGX') 'package ID filter'
            Assert-Catalog ($shown[0].Container.TranslatePoint($origin, $scroll).X -lt 60 -and $scroll.VerticalOffset -lt 5) 'filter reflows to upper left'
            Assert-Catalog ($button.IsEnabled -and $settings.PendingInstall -contains 'Mozilla.Firefox') 'hidden selection kept'
            $search.Text = 'no such package'
            Assert-Catalog ((Get-CatalogField $page 'noMatches').Visibility -eq 'Visible') 'no results'
            $search.Clear()
            Update-CatalogLayout 1280 840
            Assert-Catalog ($rows[1].Box.IsChecked -and $rows[1].Container.TranslatePoint($origin, $scroll).X -gt 300) 'clear restores layout and selection'
            Toggle-CatalogChoice $rows[1].Box
            Assert-Catalog (!$button.IsEnabled -and !$settings.PendingInstall.Count) 'clearing install selection'
        } else {
            $button = Get-CatalogField $page 'removeButton'
            $provision = Get-CatalogField $page 'provisionedBox'
            Assert-Catalog (!$button.IsEnabled -and $rows[0].Box.IsEnabled -and !$rows[3].Box.IsEnabled) 'only installed apps selectable'
            Assert-Catalog (!$provision.IsChecked -and $provision.IsEnabled) 'new accounts opt-in'
            foreach ($row in $rows) {
                Assert-Catalog ($row.Box.Content.Children[2].Text -eq ('Keep it if you ' + $row.App.KeepIf)) 'inline removal guidance'
            }
            $system.IsElevated = $false
            Toggle-CatalogChoice $rows[0].Box
            Assert-Catalog (!$provision.IsEnabled -and $button.IsEnabled -and $settings.PendingRemove -contains 'Clipchamp.Clipchamp') 'standard account scope'
            Toggle-CatalogChoice $rows[0].Box
            Assert-Catalog (!$button.IsEnabled -and !$settings.PendingRemove.Count) 'clearing remove selection'
        }
    }
    $window.Navigate('features')
    Update-CatalogLayout 1920 840
    $features = $window.Pages | Where-Object Id -eq 'features'
    Assert-Catalog ($features.Root.ActualWidth -le 960 -and (Get-CatalogField $window 'actionsHost').ActualWidth -eq 0) 'ordinary page width restored'
    Assert-Catalog (!$window.Window.IsVisible) 'no desktop window'
    Write-Output 'Catalog UI passed.'
}
finally {
    if ($window) { $window.ForceClose() }
    $env:TWEAKBENCH_DATA = $oldData
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($root)) -eq $parent -and (Test-Path -LiteralPath $root)) {
        Remove-Item -LiteralPath $root -Force -Recurse
    }
}
