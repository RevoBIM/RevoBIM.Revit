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
    @('LsPins.cs', 'one.Key.Insertion = one.Value + off.Value', 'one.Key.Insertion = one.Value'),
    @('LsPins.cs', 'if (found.All(one => LsPins.SamePoint(one.Value + off.Value, one.Key.Pins.Middle)))', 'if (false)'),
    @('LsPins.cs', 'if (found.Any(one => one.Key.Insertion != null && !LsPins.SamePoint(one.Value + off.Value, one.Key.Insertion.Value)))', 'if (false)'),
    @('LsScaler.cs', 'if (held.Key < now.Count) return now[held.Key] + held.Value;', 'if (held.Key < now.Count) return item.Anchor;'),
    @('LsScaler.cs', 'family.Insertion = looks[0].Placements[which];', 'family.Insertion = looks[2].Placements[which];'),
    @('LsScaler.cs', 'looks.All(l => LsPins.Within(l.Box, l.Placements[n.Value], l.Scale))', 'true'),
    @('LsPins.cs', 'Same + 0.1 / LsPlan.Mm * scale', '0'),
    @('LsPins.cs', 'Choose(fromInsertion.X, 0.0, none, 0.0, dotted)', '0.0'),
    @('LsScaler.cs', 'f.Dotted == true && f.Insertion == null', 'false'),
    @('LsScaler.cs', 'if (!items.All(i => IsPlain(before[i.Key]))) return false;', ''),
    @('LsScaler.cs', 'dotted.Values.All(d => d == true) && ', ''),
    @('LsScaler.cs', '&& !before[i.Key].Box.SameSize(after[i.Key].Box)', ''),
    @('LsScaler.cs', 'item.Anchor = was.Placements[0];', 'item.Anchor = now.Placements[0];'),
    @('LsScaler.cs', 'justRead[item.Key] = now.Placements[0];', 'justRead[item.Key] = was.Placements[0];'),
    @('LsScaler.cs', '            justRead.Clear();', ''),
    @('LsScaler.cs', 'if (dotted.Values.All(d => d == true) && ReadDirectly(items, looks[0])) return;', ''),
    @('LsScaler.cs', 'plan.NewOverlaps(atEnd)', 'plan.NewOverlaps()'),
    @('LsScaler.cs', 'view, log, options.Redraw)', 'view, log, false)'),
    @('LsPins.cs', 'if (mine != null) said', 'if (mine != null && one.Key.Dotted != true) said'),
    @('LsPins.cs', 'hints.Count > 0 ?', 'hints.Count > 99 ?'),
    @('LsText.cs', 'if (raw.Substring(0, mark) != "1") return null;', ''),
    @('LsText.cs', 'value > MaxScale', 'false'),
    @('LsText.cs', 'oldScale > newScale ?', 'oldScale < newScale ?'),
    @('LsText.cs', 'for (int n = 2;', 'for (int n = 1;'),
    @('LsText.cs', '.LastOrDefault(', '.FirstOrDefault('),
    @('LsText.cs', 'kept.Add(last);', ''),
    @('LsScaler.cs', 'swapped.ContainsKey(i.Value) ? swapped[i.Value] : i', 'i'),
    @('LsScaler.cs', 'if (node.Pinned) group.Pinned = true;', ''),
    @('LsScaler.cs', 'name = node.Name;', 'name = node.Name + "x";'),
    @('LsScaler.cs', 'if (options.FreeTemplate) view.ViewTemplateId = ElementId.InvalidElementId;
                Probe();', 'Probe();'),
    @('LsScaler.cs', '                Probe();', ''),
    @('LsScaler.cs', 'List<long> pinned = Unpin();', 'var pinned = new List<long>();'),
    @('LsScaler.cs', 'foreach (Action relock in locks) Quiet("locking a dimension", relock);', ''),
    @('LsScaler.cs', 'Quiet("pinning", () =>', 'if (false) Quiet("pinning", () =>'),
    @('LsScaler.cs', '                Restack(order);', ''),
    @('LsScaler.cs', '                Leaders();
                TextWidths', '                TextWidths'),
    @('LsScaler.cs', 'part.RollBack();
            }
            doc.Regenerate();', 'part.Commit();
            }
            doc.Regenerate();'),
    @('LsScaler.cs', 'return told == null ? (bool?)null : told.AsInteger() == 1;', 'return false;'),
    @('LsScaler.cs', 'image.Width * factor', 'image.Width * plan.K'),
    @('LsScaler.cs', 'if (!IsResized(item)) throw', 'if (false) throw'),
    @('LsScaler.cs', '&& !reading.Ids.ContainsKey(o.Id.Value)', '&& false'),
    @('LsScaler.cs', 'if (rescaled.Contains(element.GetTypeId().Value) && IsResized(item)) return;', ''),
    @('LsScaler.cs', 'light > 60 && light < 705', 'false'),
    @('LsScaler.cs', 'LsText.FreeName(name, GroupNames())', 'name'),
    @('LsScaler.cs', '            CopyValues(old, now);', ''),
    @('LsScaler.cs', '            SetEdgeStyles(now, styles);', ''),
    @('LsScaler.cs', 'view.SetElementOverrides(now.Id, view.GetElementOverrides(old.Id));', ''),
    @('LsScaler.cs', 'if (old.IsHidden(view))', 'if (false)'),
    @('LsScaler.cs', 'if (old.IsMasking)', 'if (false)'),
    @('LsScaler.cs', 'probed.TryGetValue(item.Key, out first) && first != null ?', 'probed.TryGetValue(item.Key, out first) && false ?'),
    @('LsScaler.cs', 'double off = gap.X * across.X', 'double off = -gap.X * across.X - 2 * gap.Y * across.Y'),
    @('LsScaler.cs', 'if (elbows.Count > 0 && tag', 'if (false && tag'),
    @('LsScaler.cs', 'if (!optional.Contains(id.Value)) throw new Refused(why);', ''),
    @('LsScaler.cs', 'if (why == null) continue;', ''),
    @('LsScaler.cs', 'if (pinned) port.Pinned = true;', ''),
    @('LsScaler.cs', 'throw new Refused("Revit said: "', 'log.Add("Revit said: "'),
    @('LsScaler.cs', 'if (corners == null) return;', 'return;'),
    @('LsReader.cs', 'new FilteredElementCollector(doc).OwnedByView(view.Id), new', 'new FilteredElementCollector(doc, view.Id), new'),
    @('LsReader.cs', 'foreach (View where in new[] { view, null })', 'foreach (View where in new[] { view })'),
    @('LsReader.cs', 'if (note.LeaderCount == 0)', 'if (true)'),
    @('LsReader.cs', 'return value > 0 && shows ?', 'return value > 0 ?'),
    @('LsReader.cs', 'Math.Abs(solid.Volume) > 1e-9', 'false'),
    @('LsReader.cs', '!ModelGuard.IsSame(shot.Doc, uidoc.Document)', 'false'),
    @('LsReader.cs', '&& !free.Contains(i.Value)', '&& free.Contains(i.Value)'),
    @('LsReader.cs', 'var port = element as Viewport;', 'Viewport port = null;')
)

function Start-Checks($name, $break) {
    $home_ = Join-Path $scratch $name
    $code = Join-Path $home_ 'code'
    New-Item -ItemType Directory -Force $code | Out-Null
    Copy-Item (Join-Path $source 'Ls*.cs') $code
    if ($break) {
        $file = Join-Path $code $break[0]
        $text = [IO.File]::ReadAllText($file).Replace("`r`n", "`n")
        $break = @($break[0], $break[1].Replace("`r`n", "`n"), $break[2])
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
