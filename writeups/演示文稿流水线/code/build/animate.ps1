# Adds transitions + entrance animations to deck_raw.pptx, embeds fonts, exports PNG renders and a PDF.
#   pwsh -File animate.ps1 -In deck_raw.pptx -Out final.pptx -Pdf final.pdf -Render renderDir
# Shape names (set by build_deck.py):  A<nn>_*  auto fade-in, group nn   ·  *_r  adds a small rise   ·  C<nn>_*  on click
param(
    [Parameter(Mandatory)] [string]$In,
    [Parameter(Mandatory)] [string]$Out,
    [string]$Pdf = "",
    [string]$Render = ""
)
$ErrorActionPreference = "Stop"

$wasRunning = [bool](Get-Process POWERPNT -ErrorAction SilentlyContinue)
$app = New-Object -ComObject PowerPoint.Application
$pres = $app.Presentations.Open($In, 0, 0, 0)   # ReadOnly=false, Untitled=false, WithWindow=false

# timing, in seconds
$FIRST = 0.15      # first group after the slide transition
$STEP = 0.32       # between groups
$DUR = 0.45        # each build
$RISE_BY = "0.028" # fraction of slide height (name must differ from Add-Build's $rise: PowerShell names are case-insensitive)

function Add-Build($seq, $shape, $trigger, $delay, $rise) {
    $eff = $seq.AddEffect($shape, 10, 0, $trigger)        # msoAnimEffectFade
    $eff.Timing.Duration = $DUR
    $eff.Timing.TriggerDelayTime = [single]$delay
    if ($rise) {
        $b = $eff.Behaviors.Add(5)                         # msoAnimTypeProperty
        $b.PropertyEffect.Property = 2                     # msoAnimY
        $p0 = $b.PropertyEffect.Points.Add()
        $p0.Time = 0; $p0.Value = "#ppt_y+$RISE_BY"
        $p1 = $b.PropertyEffect.Points.Add()
        $p1.Time = 1; $p1.Value = "#ppt_y"
        $b.Timing.Duration = $DUR
        $b.Timing.Decelerate = 1.0
    }
}

foreach ($s in $pres.Slides) {
    $t = $s.SlideShowTransition
    $t.EntryEffect = 3849          # ppEffectFadeSmoothly
    $t.Duration = 0.5
    $seq = $s.TimeLine.MainSequence
    while ($seq.Count -gt 0) { $seq.Item(1).Delete() }

    $items = @()
    foreach ($sh in $s.Shapes) {
        if ($sh.Name -match '^([AC])(\d\d)_') {
            $items += [pscustomobject]@{ Shape = $sh; Kind = $Matches[1]; G = [int]$Matches[2]; Rise = $sh.Name.EndsWith("_r") }
        }
    }
    foreach ($it in ($items | Where-Object Kind -eq 'A' | Sort-Object G)) {
        Add-Build $seq $it.Shape 2 ($FIRST + ($it.G - 1) * $STEP) $it.Rise       # with previous
    }
    $clickGroups = $items | Where-Object Kind -eq 'C' | Group-Object G | Sort-Object { [int]$_.Name }
    foreach ($grp in $clickGroups) {
        $firstInGroup = $true
        foreach ($it in $grp.Group) {
            $trig = if ($firstInGroup) { 1 } else { 2 }                          # on click, then with previous
            Add-Build $seq $it.Shape $trig 0 $it.Rise
            $firstInGroup = $false
        }
    }
    Write-Output ("slide {0}: {1} builds" -f $s.SlideIndex, $seq.Count)
}

$pres.SaveAs($Out, 24, -1)          # ppSaveAsOpenXMLPresentation, EmbedTrueTypeFonts
if ($Render) {
    New-Item -ItemType Directory -Force $Render | Out-Null
    foreach ($s in $pres.Slides) {
        $s.Export((Join-Path $Render ("slide-{0:d2}.png" -f $s.SlideIndex)), "PNG", 1920, 1080)
    }
}
if ($Pdf) { $pres.SaveAs($Pdf, 32) }              # ppSaveAsPDF (last step: the open copy now points at the PDF)
$pres.Close()
if (-not $wasRunning) { $app.Quit() }
Write-Output "done"
