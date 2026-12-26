# Breaks a copy of the code on purpose, one way at a time, and expects the checks to notice each. The real files are only read. Several run at once, each on its own copy.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\RevoBIM.Revit\Tools\LegendScaler'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('revobim-selftest-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $scratch | Out-Null

# file | what is there | what it is broken to
$breaks = @(
    @('LsPlan.cs', 'K = New / Old;', 'K = Old / New;'),
    @('LsPlan.cs', 'new LsPoint(whole.X0, whole.Y1)', 'new LsPoint(whole.X0, whole.Y0)'),
    @('LsPlan.cs', '(i.RealSize && !i.Loose)', '(i.RealSize)'),
    @('LsPlan.cs', 'if (box.Contains(p)) return p + Main.Delta;', ''),
    @('LsPlan.cs', 'q.X + push * box.Width', 'q.X - push * box.Width'),
    @('LsPlan.cs', 'if (item.Kind == LsKind.Dim)', 'if (false)'),
    @('LsPlan.cs', 'if (holder != null) return p', 'if (false) return p'),
    @('LsPlan.cs', 'leader.Elbow ? After(item, leader.At) : LeaderEnd(leader.At)', 'LeaderEnd(leader.At)'),
    @('LsPlan.cs', '(Redraw && item.Flat)', 'item.Flat'),
    @('LsPlan.cs', 'return new LsPoint(K, 1.0);', 'return new LsPoint(K, K);'),
    @('LsPlan.cs', 'if (was.Contains(pair)) continue;', ''),
    @('LsPlan.cs', 'box ?? AfterBox(i)', 'AfterBox(i)'),
    @('LsPlan.cs', 'if (turn == LsTurn.Clockwise) return new LsPoint(y, -x);', 'if (turn == LsTurn.Clockwise) return new LsPoint(-y, x);'),
    @('LsPlan.cs', 's * whole.Y1;', 's * whole.Y0;'),
    @('LsPins.cs', 'low - slope * ProbeLow', 'low'),
    @('LsPins.cs', 'if (dotted == false && Agree(pins))', 'if (Agree(pins))'),
    @('LsPins.cs', 'if (dotted == true) return at;', ''),
    @('LsPins.cs', 'return most >= 2 ? best : null;', 'return best;'),
    @('LsPins.cs', '(vote.Certain ? 1 : 0)', '0'),
    @('LsPins.cs', 'one.Value + off.Value', 'one.Value'),
    @('LsPins.cs', 'if (mine != null) said', 'if (mine != null && one.Key.Dotted != true) said'),
    @('LsPins.cs', 'return OnPin(X, at.X) && OnPin(Y, at.Y);', 'return true;'),
    @('LsPins.cs', 'hints.Count > 0 ?', 'hints.Count > 99 ?'),
    @('LsText.cs', 'if (raw.Substring(0, mark) != "1") return null;', ''),
    @('LsText.cs', 'value > MaxScale', 'false'),
    @('LsText.cs', 'oldScale > newScale ?', 'oldScale < newScale ?'),
    @('LsText.cs', 'for (int n = 2;', 'for (int n = 1;'),
    @('LsText.cs', '.LastOrDefault(', '.FirstOrDefault('),
    @('LsText.cs', 'kept.Add(last);', '')
)

function Start-Checks($name, $break) {
    $home_ = Join-Path $scratch $name
    $code = Join-Path $home_ 'code'
    New-Item -ItemType Directory -Force $code | Out-Null
    Copy-Item (Join-Path $source 'Ls*.cs') $code
    if ($break) {
        $file = Join-Path $code $break[0]
        $text = [IO.File]::ReadAllText($file)
        $at = $text.IndexOf($break[1], [StringComparison]::Ordinal)
        if ($at -lt 0) { return [pscustomobject]@{ Break = $break; Process = $null; Log = $null } }
        [IO.File]::WriteAllText($file, $text.Remove($at, $break[1].Length).Insert($at, $break[2]))
    }
    $log = Join-Path $home_ 'log.txt'
    $project = Join-Path $PSScriptRoot 'RevoBIM.Revit.Tests.csproj'
    $arguments = "run --project `"$project`" --artifacts-path `"$(Join-Path $home_ 'out')`" `"-p:LegendScaler=$code`""
    $process = Start-Process dotnet $arguments -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $null = $process.Handle   # or ExitCode stays empty
    [pscustomobject]@{ Break = $break; Process = $process; Log = $log }
}

$missed = 0
$runs = @()
try {
    $clean = Start-Checks 'clean' $null
    $clean.Process.WaitForExit()
    if ($clean.Process.ExitCode -ne 0) { Get-Content $clean.Log; throw 'the checks fail before anything is broken' }
    $atOnce = [Math]::Max(1, [Math]::Min(6, [int][Math]::Floor([Environment]::ProcessorCount / 2)))
    for ($n = 0; $n -lt $breaks.Count; $n++) {
        while (@($runs | Where-Object { $_.Process -and -not $_.Process.HasExited }).Count -ge $atOnce) { Start-Sleep -Milliseconds 100 }
        $runs += Start-Checks "b$n" $breaks[$n]
    }
    foreach ($run in $runs) {
        $what = "$($run.Break[0]): $($run.Break[1])"
        if (-not $run.Process) { Write-Output "NOT FOUND  $what"; $missed++; continue }
        $run.Process.WaitForExit()
        $out = @(Get-Content $run.Log)
        if (-not ($out -match '^\d+ checks, ')) { Write-Output "DID NOT RUN  $what"; $out | Select-Object -Last 3; $missed++ }
        elseif ($run.Process.ExitCode -eq 0) { Write-Output "NOT NOTICED  $what"; $missed++ }
    }
}
finally {
    $runs | Where-Object { $_.Process -and -not $_.Process.HasExited } | ForEach-Object { $_.Process.Kill(); $_.Process.WaitForExit() }
    Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Output "$($breaks.Count) deliberate breaks, $($breaks.Count - $missed) noticed"
if ($missed) { exit 1 }
