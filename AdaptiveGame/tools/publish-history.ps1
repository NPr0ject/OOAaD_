<#
.SYNOPSIS
    Собирает историю коммитов и систему веток AdaptiveGame в клоне репозитория
    прошлого семестра и (по желанию) публикует ветки на GitHub для PR.

.DESCRIPTION
    Скрипт переносит ГОТОВОЕ дерево `AdaptiveGame` (и `AGENTS.md`) в отдельный
    git-worktree клона `repo_last_semester` и раскладывает его по этапам
    (stage/00-foundation … stage/09-final). Каждый этап — кумулятивная ветка:
    её вершина содержит все предыдущие этапы и обязана собираться.

    Раскладка задаётся таблицей $stages ниже. Порядок этапов подобран так,
    чтобы на вершине каждой ветки `dotnet build GameEngine.sln` был зелёным:
    сначала контракты, затем инфраструктура, затем приложения, затем тесты.

    Ветка `main` (архив прошлого семестра) не изменяется. Промежуточная
    ветка `adaptive/develop` создаётся из `main` и остаётся нетронутой: этапы
    вливаются в неё через pull request на GitHub, в порядке номеров.

.PARAMETER SourceRoot
    Корень рабочего дерева-источника. По умолчанию определяется подъёмом от
    скрипта до каталога, содержащего и `AdaptiveGame`, и `AGENTS.md`.

.PARAMETER Worktree
    Путь к git-worktree клона. По умолчанию `C:\stud\5 sem\OOAIP\_publish`.

.PARAMETER Clone
    Путь к клону `repo_last_semester`.

.PARAMETER BaseBranch
    Ветка-архив, от которой отводятся этапы. По умолчанию `main`.

.PARAMETER IntegrationBranch
    Ветка для PR. По умолчанию `adaptive/develop`.

.PARAMETER Verify
    После раскладки пересобрать и протестировать вершину каждого этапа.

.PARAMETER Push
    Отправить `adaptive/develop` и все `stage/*` в удалённый репозиторий.

.PARAMETER Remote
    URL (или имя remote) для публикации. По умолчанию — SSH-адрес репозитория:
    https-remote без настроенного credential helper упирается в запрос логина,
    а SSH-ключ уже настроен.

.PARAMETER Reset
    Пересоздать worktree с нуля (удалить незакоммиченные изменения и ветки этапов).

.EXAMPLE
    pwsh -File AdaptiveGame\tools\publish-history.ps1 -Verify
    pwsh -File AdaptiveGame\tools\publish-history.ps1 -Push
#>
[CmdletBinding()]
param(
    [string]$SourceRoot,
    [string]$Worktree = 'C:\stud\5 sem\OOAIP\_publish',
    [string]$Clone = 'C:\stud\5 sem\OOAIP\repo_last_semester',
    [string]$BaseBranch = 'main',
    [string]$IntegrationBranch = 'adaptive/develop',
    [string]$Remote = 'git@github.com:NPr0ject/OOAaD_.git',
    [switch]$Verify,
    [switch]$Push,
    [switch]$Reset
)

$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------
# Раскладка по этапам. Каждый коммит — набор путей относительно SourceRoot.
# Каталог копируется целиком (без bin/obj/TestResults/.vs), файл — поштучно.
# ---------------------------------------------------------------------------
$stages = @(
    @{
        Branch = 'stage/00-foundation'
        Tag    = 'v0.1-contracts'
        Commits = @(
            @{
                Message = 'chore(repo): add AdaptiveGame workspace and requirements'
                Paths   = @(
                    @{ Source = 'AGENTS.md'; Target = 'AdaptiveGame/AGENTS.md' },
                    'AdaptiveGame/.gitignore', 'AdaptiveGame/.gitattributes',
                    'AdaptiveGame/.editorconfig', 'AdaptiveGame/README.md', 'AdaptiveGame/HANDOFF.md',
                    'AdaptiveGame/docs')
            },
            @{
                Message = 'feat(abstractions): define world, item, command and definition contracts'
                Paths   = @('AdaptiveGame/src/GameEngine.Abstractions')
            }
        )
    },
    @{
        Branch = 'stage/01-ioc-scopes'
        Tag    = 'v0.2-ioc'
        Commits = @(
            @{
                Message = 'chore(deps): add professor IoC assemblies'
                Paths   = @('AdaptiveGame/lib')
            },
            @{
                Message = 'feat(ioc): adapt professor core/scopes with scopes and thread-local context'
                Paths   = @('AdaptiveGame/src/GameEngine.IoC')
            }
        )
    },
    @{
        Branch = 'stage/02-adapters'
        Commits = @(
            @{
                Message = 'feat(adapters): generate DispatchProxy adapters with property strategies'
                Paths   = @('AdaptiveGame/src/GameEngine.Adapters')
            }
        )
    },
    @{
        Branch = 'stage/03-commands'
        Commits = @(
            @{
                Message = 'feat(commands): add generic event-storming commands and macro composition'
                Paths   = @('AdaptiveGame/src/GameEngine.Commands')
            },
            @{
                Message = 'feat(policies): keep SpaceArena vocabulary in a separate policy library'
                Paths   = @('AdaptiveGame/src/GameEngine.Policies.SpaceArena')
            }
        )
    },
    @{
        Branch = 'stage/04-dsl'
        Tag    = 'v0.3-dsl'
        Commits = @(
            @{
                Message = 'feat(dsl): add lexer, parser, validator and runtime for .game files'
                Paths   = @('AdaptiveGame/src/GameEngine.Dsl')
            }
        )
    },
    @{
        Branch = 'stage/05-runtime'
        Tag    = 'v0.5-runtime'
        Commits = @(
            @{
                Message = 'feat(runtime): add builder, bounded queue, tick loop, rules and metrics'
                Paths   = @('AdaptiveGame/src/GameEngine.Runtime')
            },
            @{
                Message = 'feat(hosting): integrate DSL with the runtime without a core dependency'
                Paths   = @('AdaptiveGame/src/GameEngine.Hosting')
            }
        )
    },
    @{
        Branch = 'stage/06-serialization'
        Commits = @(
            @{
                Message = 'feat(serialization): add snapshots, deltas and cold/hot migration'
                Paths   = @('AdaptiveGame/src/GameEngine.Serialization')
            }
        )
    },
    @{
        Branch = 'stage/07-apps'
        Tag    = 'v1.0-must'
        Commits = @(
            @{
                Message = 'feat(demo): run starships, tanks and chess in isolated scopes'
                Paths   = @('AdaptiveGame/src/GameEngine.Demo', 'AdaptiveGame/games')
            },
            @{
                Message = 'feat(http): expose a minimal Kestrel host over GameHost'
                Paths   = @('AdaptiveGame/src/GameEngine.Http')
            }
        )
    },
    @{
        Branch = 'stage/08-acceptance'
        Commits = @(
            @{
                Message = 'test(acceptance): cover FR-01..FR-19, concurrency, migration and architecture'
                # Тесты анализатора подключаются на этапе 09 вместе с самим
                # анализатором: их проект ссылается на src/GameEngine.Analyzers.
                Paths   = @('AdaptiveGame/tests/GameEngine.Tests',
                            'AdaptiveGame/tests/GameEngine.ArchTests')
            }
        )
    },
    @{
        Branch = 'stage/09-final'
        Tag    = 'v1.1-solid'
        Final  = $true
        Commits = @(
            @{
                Message = 'build(analyzers): enforce SOLID rules at compile time'
                Paths   = @('AdaptiveGame/src/GameEngine.Analyzers',
                            'AdaptiveGame/tests/GameEngine.Analyzers.Tests',
                            'AdaptiveGame/src/Directory.Build.props')
            },
            @{
                Message = 'chore(tools): add verification gate, CI workflow and publication scripts'
                Paths   = @('AdaptiveGame/tools',
                            @{ Source = 'AdaptiveGame/tools/github-workflows/adaptive-game-ci.yml';
                               Target = '.github/workflows/adaptive-game-ci.yml' })
            },
            @{
                Message = 'docs: align requirements, SOLID review, architecture and git strategy'
                Paths   = @('AdaptiveGame/docs', 'AdaptiveGame/README.md', 'AdaptiveGame/HANDOFF.md', 'AGENTS.md')
            }
        )
    }
)

# ---------------------------------------------------------------------------
# Вспомогательные функции
# ---------------------------------------------------------------------------

function Resolve-SourceRoot {
    param([string]$Explicit)
    if ($Explicit) { return (Resolve-Path $Explicit).Path }
    $dir = $PSScriptRoot
    while ($dir) {
        if ((Test-Path (Join-Path $dir 'AdaptiveGame')) -and (Test-Path (Join-Path $dir 'AGENTS.md'))) { return $dir }
        $parent = Split-Path $dir -Parent
        if ($parent -eq $dir) { break }
        $dir = $parent
    }
    throw 'Не найден корень рабочего дерева (каталог с AdaptiveGame/ и AGENTS.md).'
}

$excluded = '\\(bin|obj|TestResults|\.vs|\.git)(\\|$)'

function Sync-Entry {
    param($Entry, [string]$From, [string]$To)
    # Запись — либо строка (путь зеркалится один в один), либо хэш-таблица
    # @{ Source = <путь в источнике>; Target = <путь в репозитории> }.
    if ($Entry -is [hashtable] -or $Entry -is [System.Collections.IDictionary]) {
        $sourceRel = $Entry.Source
        $targetRel = $Entry.Target
    }
    else {
        $sourceRel = [string]$Entry
        $targetRel = [string]$Entry
    }

    $source = Join-Path $From $sourceRel
    if (-not (Test-Path $source)) { throw "Источник не найден: $source" }
    $item = Get-Item $source

    if ($item.PSIsContainer) {
        $files = @(Get-ChildItem -Path $source -Recurse -File | Where-Object { $_.FullName -notmatch $excluded })
        $targetBase = Join-Path $To $targetRel
        foreach ($file in $files) {
            $rel = $file.FullName.Substring($source.Length).TrimStart('\', '/')
            $target = Join-Path $targetBase $rel
            $targetDir = Split-Path $target -Parent
            if (-not (Test-Path $targetDir)) { New-Item -ItemType Directory -Path $targetDir -Force | Out-Null }
            Copy-Item -LiteralPath $file.FullName -Destination $target -Force
        }
    }
    else {
        $files = @($item)
        $target = Join-Path $To $targetRel
        $targetDir = Split-Path $target -Parent
        if (-not (Test-Path $targetDir)) { New-Item -ItemType Directory -Path $targetDir -Force | Out-Null }
        Copy-Item -LiteralPath $item.FullName -Destination $target -Force
    }

    return $files.Count
}

function New-SolutionFile {
    param([string]$Worktree)
    # Solution пересобирается из фактически присутствующих проектов, чтобы
    # вершина каждого этапа собиралась.
    $slnDir = Join-Path $Worktree 'AdaptiveGame'
    $sln = Join-Path $slnDir 'GameEngine.sln'
    if (Test-Path $sln) { Remove-Item $sln -Force }
    Push-Location $slnDir
    try {
        & dotnet new sln -n GameEngine | Out-Null
        $srcProjects = @(Get-ChildItem -Path (Join-Path $slnDir 'src') -Filter '*.csproj' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch $excluded } | Sort-Object FullName)
        $testProjects = @(Get-ChildItem -Path (Join-Path $slnDir 'tests') -Filter '*.csproj' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch $excluded } | Sort-Object FullName)
        foreach ($p in $srcProjects) { & dotnet sln $sln add $p.FullName --solution-folder src | Out-Null }
        foreach ($p in $testProjects) { & dotnet sln $sln add $p.FullName --solution-folder tests | Out-Null }
    }
    finally { Pop-Location }
}

function Invoke-Git {
    param([string[]]$Arguments, [string]$WorkingDirectory = $Worktree)
    $output = & git -C $WorkingDirectory @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') провалился:`n$($output -join "`n")"
    }
    return $output
}

# ---------------------------------------------------------------------------
# Подготовка
# ---------------------------------------------------------------------------
$SourceRoot = Resolve-SourceRoot -Explicit $SourceRoot
Write-Host "Источник:  $SourceRoot" -ForegroundColor Cyan
Write-Host "Клон:      $Clone"
Write-Host "Worktree:  $Worktree"

if (-not (Test-Path (Join-Path $Clone '.git'))) { throw "Не найден git-репозиторий в $Clone." }

$registered = (& git -C $Clone worktree list --porcelain) -join "`n"
if ($registered -notmatch [regex]::Escape(($Worktree -replace '\\', '/'))) {
    if (Test-Path $Worktree) { throw "Каталог $Worktree существует, но не является worktree клона." }
    & git -C $Clone worktree add $Worktree -b $IntegrationBranch $BaseBranch | Out-Null
    Write-Host "Создан worktree $Worktree (ветка $IntegrationBranch от $BaseBranch)" -ForegroundColor Green
}

if ($Reset) {
    Write-Host 'Сброс worktree...' -ForegroundColor Yellow
    & git -C $Worktree reset --hard | Out-Null
    & git -C $Worktree clean -fdx | Out-Null
}

# Ветка, на которой строится линейная история этапов.
$historyBranch = 'adaptive/history'
& git -C $Worktree checkout -q -B $historyBranch $BaseBranch 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Не удалось перейти на ветку $historyBranch." }

# ---------------------------------------------------------------------------
# Раскладка этапов
# ---------------------------------------------------------------------------
$createdBranches = [System.Collections.Generic.List[object]]::new()

foreach ($stage in $stages) {
    Write-Host ''
    Write-Host "=== $($stage.Branch) ===" -ForegroundColor Cyan
    foreach ($commit in $stage.Commits) {
        $copied = 0
        foreach ($path in $commit.Paths) {
            $copied += (Sync-Entry -Entry $path -From $SourceRoot -To $Worktree)
        }
        & git -C $Worktree add -A | Out-Null
        $staged = (& git -C $Worktree diff --cached --name-only) -join "`n"
        if ([string]::IsNullOrWhiteSpace($staged)) {
            Write-Host "  (пусто, коммит пропущен) $($commit.Message)" -ForegroundColor DarkGray
            continue
        }
        & git -C $Worktree commit -q -m $commit.Message | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Коммит не создан: $($commit.Message)" }
        Write-Host ("  + {0}  ({1} файлов)" -f $commit.Message, $copied) -ForegroundColor Green
    }

    # Solution синхронизируется с фактическим составом проектов этапа.
    New-SolutionFile -Worktree $Worktree

    # На последнем этапе состав проектов окончательный, поэтому solution берётся
    # канонический — ровно тот, что лежит в рабочем дереве. Промежуточные этапы
    # получают пересобранный solution: он содержит только существующие проекты.
    if ($stage.ContainsKey('Final') -and $stage.Final) {
        $canonicalSolution = Join-Path (Join-Path $SourceRoot 'AdaptiveGame') 'GameEngine.sln'
        if (Test-Path $canonicalSolution) {
            Copy-Item -LiteralPath $canonicalSolution -Destination (Join-Path $Worktree 'AdaptiveGame\GameEngine.sln') -Force
        }
    }

    & git -C $Worktree add -A | Out-Null
    $slnStaged = (& git -C $Worktree diff --cached --name-only) -join "`n"
    if (-not [string]::IsNullOrWhiteSpace($slnStaged)) {
        & git -C $Worktree commit -q --amend --no-edit | Out-Null
    }

    $sha = (& git -C $Worktree rev-parse HEAD).Trim()
    & git -C $Worktree branch -f $stage.Branch $sha | Out-Null
    if ($stage.Tag) { & git -C $Worktree tag -f $stage.Tag $sha | Out-Null }
    $createdBranches.Add([pscustomobject]@{ Branch = $stage.Branch; Tag = $stage.Tag; Sha = $sha.Substring(0, 8) })
    Write-Host "  ветка $($stage.Branch) -> $($sha.Substring(0, 8))" -ForegroundColor Green

    if ($Verify) {
        Write-Host '  проверка: dotnet build...' -ForegroundColor DarkCyan
        $slnPath = Join-Path $Worktree 'AdaptiveGame\GameEngine.sln'
        & dotnet build $slnPath -v:quiet --nologo | Out-Null
        $ok = $LASTEXITCODE -eq 0
        $tests = Get-ChildItem -Path (Join-Path $Worktree 'AdaptiveGame\tests') -Filter '*.csproj' -Recurse -ErrorAction SilentlyContinue
        foreach ($t in $tests) {
            & dotnet test $t.FullName --nologo -v:quiet | Out-Null
            if ($LASTEXITCODE -ne 0) { $ok = $false }
        }
        if (-not $ok) { Write-Host "  ВНИМАНИЕ: этап $($stage.Branch) не собирается/не проходит тесты" -ForegroundColor Red }
        else { Write-Host '  ok' -ForegroundColor Green }
    }
}

# ---------------------------------------------------------------------------
# Возврат интеграционной ветки в исходное состояние и публикация
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '--- Итог ---' -ForegroundColor Cyan
$createdBranches | Format-Table -AutoSize
Write-Host 'Вершина полной истории (adaptive/history):' -ForegroundColor Cyan
& git -C $Worktree log --oneline -20

# adaptive/develop обязан оставаться на main: этапы вливаются в него PR-ами, а не
# заранее. Worktree оставляем на вершине последнего этапа, чтобы готовое дерево
# было видно и проверяемо (ветка adaptive/develop при этом указывает на main).
$finalBranch = $stages[-1].Branch
& git -C $Worktree checkout -q $finalBranch
& git -C $Worktree branch -f $IntegrationBranch $BaseBranch

if ($Push) {
    Write-Host "Публикация веток: $Remote" -ForegroundColor Yellow
    & git -C $Worktree push -u $Remote $IntegrationBranch
    if ($LASTEXITCODE -ne 0) { throw "Не удалось отправить $IntegrationBranch в $Remote." }
    foreach ($b in $createdBranches) {
        & git -C $Worktree push -u $Remote $b.Branch
        if ($LASTEXITCODE -ne 0) { throw "Не удалось отправить $($b.Branch) в $Remote." }
    }
    foreach ($t in ($createdBranches | Where-Object { $_.Tag })) {
        & git -C $Worktree push $Remote $t.Tag
    }

    # Ссылки для создания pull request'ов: GitHub откроет форму с уже выбранными
    # базовой и сравниваемой ветками.
    $repository = $Remote `
        -replace '^git@github\.com:', 'https://github.com/' `
        -replace '\.git$', ''
    Write-Host ''
    Write-Host 'Открой PR по порядку (каждый следующий — после слияния предыдущего):' -ForegroundColor Green
    foreach ($b in $createdBranches) {
        $compare = "$repository/compare/$IntegrationBranch...$($b.Branch)?expand=1"
        Write-Host ("  {0,-22} {1}" -f $b.Branch, $compare)
    }
}
else {
    Write-Host 'Ветки созданы локально. Для публикации: -Push' -ForegroundColor Yellow
}
