# Run with pwsh. Count syntax nodes in the working copies of tracked C# files.
param([switch]$ByFile)
$ErrorActionPreference = 'Stop'

# Roslyn нужен для разбора C#. В pwsh 7 он может отсутствовать по умолчанию
# (например, на CI-раннерах): загрузим его явно из $PSHOME или из dotnet SDK.
if (-not ('Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree' -as [type])) {
    $candidates = @()
    if ($env:DOTNET_ROOT) { $candidates += (Get-ChildItem "$env:DOTNET_ROOT/sdk" -Directory -ErrorAction SilentlyContinue) }
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($dotnet) { $candidates += (Get-ChildItem (Join-Path (Split-Path $dotnet.Source) 'sdk') -Directory -ErrorAction SilentlyContinue) }
    $roslynDlls = @(
        foreach ($sdkDir in ($candidates | Sort-Object Name -Descending)) {
            Get-ChildItem (Join-Path $sdkDir.FullName 'Roslyn\bincore') -Filter 'Microsoft.CodeAnalysis*.dll' -ErrorAction SilentlyContinue
        }
    )
    $loaded = $false
    foreach ($dll in @($roslynDlls | Where-Object Name -like 'Microsoft.CodeAnalysis.dll') +
             @($roslynDlls | Where-Object Name -like 'Microsoft.CodeAnalysis.CSharp.dll')) {
        try { Add-Type -Path $dll.FullName; $loaded = $true } catch { }
        if ('Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree' -as [type]) { $loaded = $true; break }
    }
    if (-not $loaded) { throw 'Microsoft.CodeAnalysis.CSharp не найден: установите dotnet SDK или запустите под pwsh с Roslyn' }
}

Push-Location "$PSScriptRoot/.."
try {
    $paths = git ls-files -- 'src/*.cs'
    if ($LASTEXITCODE) { throw 'git ls-files failed' }
    $kinds = 'IfStatement','ConditionalExpression','SwitchStatement','SwitchExpression'
    $rows = foreach ($path in $paths) {
        $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(
            [IO.File]::ReadAllText((Resolve-Path -LiteralPath $path).Path))
        if ($tree.GetRoot().ContainsDiagnostics) { throw "Parse diagnostics in $path" }
        $counts = @{}
        foreach ($node in $tree.GetRoot().DescendantNodes()) {
            $kind = $node.Kind().ToString()
            if ($kind -in $kinds) { $counts[$kind]++ }
        }
        [pscustomobject]@{
            Module = ($path -split '/')[1]
            File = $path
            If = [int]$counts.IfStatement
            Conditional = [int]$counts.ConditionalExpression
            Switch = [int]$counts.SwitchStatement
            SwitchExpr = [int]$counts.SwitchExpression
            Total = [int]($counts.Values | Measure-Object -Sum).Sum
        }
    }
    if ($ByFile) { return $rows | Sort-Object Total -Descending }
    function Get-BranchSummary($name, $items) {
        $summary = [ordered]@{ Module = $name }
        foreach ($property in 'If','Conditional','Switch','SwitchExpr','Total') {
            $summary[$property] = ($items | Measure-Object -Property $property -Sum).Sum
        }
        [pscustomobject]$summary
    }
    foreach ($group in $rows | Group-Object Module) {
        Get-BranchSummary $group.Name $group.Group
    }
    Get-BranchSummary 'Total' $rows
} finally {
    Pop-Location
}
