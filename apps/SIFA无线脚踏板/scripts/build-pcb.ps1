# SIFA Wireless - regenerate the JLC carrier board (hardware/pcb) and all fabrication outputs.
# Re-runnable.  Needs KiCad 10 (portable copy in D:\Agent\Apps\kicad, override with $env:SIFA_KICAD).
#   pwsh scripts/build-pcb.ps1
# Steps: footprints -> schematic -> ERC -> netlist -> PCB -> DRC (with schematic parity) -> JLC footprint
#        check -> Gerber/drill zip, BOM, CPL, PDFs, renders.  Any ERC/DRC error stops the script.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pcb = Join-Path $root 'hardware\pcb'
$kicad = if ($env:SIFA_KICAD) { $env:SIFA_KICAD } else { 'D:\Agent\Apps\kicad' }
$py = Join-Path $kicad 'bin\python.exe'
$cli = Join-Path $kicad 'bin\kicad-cli.exe'
if (-not (Test-Path $cli)) { throw "找不到 $cli（KiCad 10）" }
# keep KiCad settings off C: and give the CLI the standard library tables
if (-not $env:KICAD_CONFIG_HOME) { $env:KICAD_CONFIG_HOME = 'D:\Agent\Apps\kicad-config' }
$cfg = Join-Path $env:KICAD_CONFIG_HOME '10.0'
New-Item -ItemType Directory -Force $cfg | Out-Null
foreach ($t in 'sym-lib-table', 'fp-lib-table') {
    if (-not (Test-Path (Join-Path $cfg $t))) { Copy-Item (Join-Path $kicad "share\kicad\template\$t") $cfg }
}
$out = Join-Path $pcb 'output'
$jlc = Join-Path $out 'jlc'
New-Item -ItemType Directory -Force $out, $jlc | Out-Null
$name = 'sifa_pedal_jlc'
Push-Location $pcb
try {
    function Run($what, [scriptblock]$cmd) {
        Write-Host "=== $what"
        & $cmd
        if ($LASTEXITCODE -ne 0) { throw "$what 失败 (exit $LASTEXITCODE)" }
    }
    Run 'footprints' { & $py tools\make_footprints.py }
    Run 'schematic' { & $py tools\make_schematic.py }
    Run 'ERC' { & $cli sch erc --severity-all --exit-code-violations --format report -o output\erc.rpt "$name.kicad_sch" }
    Run 'netlist' { & $cli sch export netlist --format kicadsexpr -o "output\$name.net" "$name.kicad_sch" }
    Run 'PCB' { & $py tools\make_pcb.py }
    Run 'DRC' { & $cli pcb drc --schematic-parity --severity-all --exit-code-violations --format report -o output\drc.rpt "$name.kicad_pcb" }
    Run 'JLC footprint check' { & $py tools\check_vs_jlc.py | Out-Null }
    if (Select-String output\jlc-footprint-check.txt -Pattern '-> CHECK|PIN MISMATCH' -CaseSensitive -Quiet) { throw 'jlc-footprint-check.txt 有 CHECK/MISMATCH' }

    $g = Join-Path $out 'gerber'
    if (Test-Path $g) { Remove-Item $g -Recurse -Force }
    New-Item -ItemType Directory $g | Out-Null
    Run 'gerbers' { & $cli pcb export gerbers --no-x2 --use-drill-file-origin --layers 'F.Cu,B.Cu,F.Paste,B.Paste,F.Silkscreen,B.Silkscreen,F.Mask,B.Mask,Edge.Cuts' -o $g "$name.kicad_pcb" }
    Run 'drill' { & $cli pcb export drill --format excellon --excellon-units mm --excellon-zeros-format decimal --generate-map --map-format gerberx2 --drill-origin plot --excellon-separate-th -o "$g\" "$name.kicad_pcb" }
    $zip = Join-Path $jlc "$name-gerbers.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Compress-Archive -Path "$g\*" -DestinationPath $zip
    Run 'positions' { & $cli pcb export pos --side front --format csv --units mm --use-drill-file-origin -o "output\$name-pos.csv" "$name.kicad_pcb" }
    Run 'BOM/CPL' { & $py tools\jlc_bom_cpl.py "$name.kicad_pcb" "output\$name-pos.csv" $jlc }
    Run 'schematic PDF' { & $cli sch export pdf -o "output\$name-schematic.pdf" "$name.kicad_sch" }
    Run 'board PDF' { & $cli pcb export pdf --layers 'F.Cu,F.Silkscreen,F.Mask,Edge.Cuts' --mode-single -o "output\$name-top.pdf" "$name.kicad_pcb" }
    Run 'render' { & $cli pcb render --side top --width 1600 --height 1000 --quality high -o output\render-top.png "$name.kicad_pcb" }
    Run 'render' { & $cli pcb render --side bottom --width 1600 --height 1000 -o output\render-bottom.png "$name.kicad_pcb" }
    Get-ChildItem $jlc | Format-Table Name, Length
} finally { Pop-Location }
