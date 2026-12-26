# Run with pwsh. Count syntax nodes in the working copies of tracked C# files.
param([switch]$ByFile)
$ErrorActionPreference = 'Stop'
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
