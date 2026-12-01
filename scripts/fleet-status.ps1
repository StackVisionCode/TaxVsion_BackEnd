# Estado de la flota local: puerto en escucha, salud (/health/ready), PID, hora de arranque, Release/Debug y memoria.
# Ligero a proposito: una sola consulta de puertos y una sola de procesos para toda la flota, y las sondas de salud
# en paralelo con un HttpClient compartido (sin jobs ni procesos extra).
#
# Uso:
#   powershell -ExecutionPolicy Bypass -File scripts\fleet-status.ps1                 # foto del momento
#   powershell -ExecutionPolicy Bypass -File scripts\fleet-status.ps1 -WaitSeconds 120 # espera a que levante
# start-fleet.ps1 lo llama al terminar con -WaitSeconds y su propia lista de servicios.
param(
  [object[]]$Services,
  [int]$WaitSeconds = 0,
  [int]$PollSeconds = 3,
  [int]$ReadyGraceSeconds = 30
)

$ErrorActionPreference = "Stop"

# Sin -Services se toma la lista de start-fleet.ps1, para no mantener dos listas.
function Get-FleetFromStartScript {
  $path = Join-Path $PSScriptRoot "start-fleet.ps1"
  $text = Get-Content $path -Raw
  $list = New-Object System.Collections.Generic.List[object]
  foreach ($m in [regex]::Matches($text, 'n\s*=\s*"([^"]+)";[^\r\n]*?p\s*=\s*(\$null|\d+)')) {
    $port = $null
    if ($m.Groups[2].Value -ne '$null') { $port = [int]$m.Groups[2].Value }
    $list.Add(@{ n = $m.Groups[1].Value; p = $port })
  }
  return $list
}

if (-not $Services -or $Services.Count -eq 0) { $Services = Get-FleetFromStartScript }

# Ruta de salud por servicio: el grabador de Node expone /health; el resto, /health/ready.
function Get-HealthPath($name) {
  if ($name -eq "CommunicationRecorder") { return "/health" }
  return "/health/ready"
}

# Una sola llamada: puerto -> PID de todo lo que escucha en la maquina.
function Get-ListeningPorts {
  $map = @{}
  foreach ($c in (Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue)) {
    if (-not $map.ContainsKey([int]$c.LocalPort)) { $map[[int]$c.LocalPort] = [int]$c.OwningProcess }
  }
  return $map
}

$expected = @($Services | Where-Object { $_.p } | ForEach-Object { [int]$_.p })

# Espera a que los puertos escuchen, revisando cada $PollSeconds con una sola consulta.
if ($WaitSeconds -gt 0) {
  $deadline = (Get-Date).AddSeconds($WaitSeconds)
  while ($true) {
    $listening = Get-ListeningPorts
    $up = @($expected | Where-Object { $listening.ContainsKey($_) }).Count
    Write-Progress -Activity "Esperando a la flota" -Status "$up de $($expected.Count) puertos escuchando" `
      -PercentComplete ([int](100 * $up / [math]::Max(1, $expected.Count)))
    if ($up -ge $expected.Count -or (Get-Date) -ge $deadline) { break }
    Start-Sleep -Seconds $PollSeconds
  }
  Write-Progress -Activity "Esperando a la flota" -Completed
}

$listening = Get-ListeningPorts

# Una sola consulta de procesos: los PID que escuchan y los node.exe (el worker de transcripcion no tiene puerto).
$pids = @($Services | Where-Object { $_.p -and $listening.ContainsKey([int]$_.p) } |
  ForEach-Object { $listening[[int]$_.p] } | Sort-Object -Unique)
$filter = "Name='node.exe'"
if ($pids.Count -gt 0) { $filter += " OR " + (($pids | ForEach-Object { "ProcessId=$_" }) -join " OR ") }
$procs = @{}
$nodeProcs = @()
foreach ($p in (Get-CimInstance Win32_Process -Filter $filter -ErrorAction SilentlyContinue)) {
  $procs[[int]$p.ProcessId] = $p
  if ($p.Name -eq "node.exe") { $nodeProcs += $p }
}

# Sondas de salud en paralelo (solo a lo que escucha), con un tope de tiempo por intento.
Add-Type -AssemblyName System.Net.Http
$handler = New-Object System.Net.Http.HttpClientHandler
$client = New-Object System.Net.Http.HttpClient($handler)
$client.Timeout = [TimeSpan]::FromSeconds(3)

function Test-Ready($targets) {
  $result = @{}
  if ($targets.Count -eq 0) { return $result }
  $tasks = @{}
  foreach ($s in $targets) { $tasks[$s.n] = $client.GetAsync("http://localhost:$($s.p)$(Get-HealthPath $s.n)") }
  try { [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($tasks.Values), 4000) | Out-Null } catch { }
  foreach ($k in $tasks.Keys) {
    $t = $tasks[$k]
    $result[$k] = ($t.Status -eq "RanToCompletion" -and $t.Result.IsSuccessStatusCode)
    if ($t.Status -eq "RanToCompletion") { $t.Result.Dispose() }
  }
  return $result
}

$probe = @($Services | Where-Object { $_.p -and $listening.ContainsKey([int]$_.p) })
$ready = Test-Ready $probe

# Con espera: unos segundos mas solo para los que escuchan pero aun no estan listos (migraciones, calentamiento).
if ($WaitSeconds -gt 0) {
  $graceEnd = (Get-Date).AddSeconds($ReadyGraceSeconds)
  while ((Get-Date) -lt $graceEnd) {
    $pending = @($probe | Where-Object { -not $ready[$_.n] })
    if ($pending.Count -eq 0) { break }
    Start-Sleep -Seconds 5
    $again = Test-Ready $pending
    foreach ($k in $again.Keys) { $ready[$k] = $again[$k] }
  }
}
$client.Dispose()

$rows = foreach ($s in $Services) {
  $proc = $null
  $status = "DOWN"
  if ($s.p) {
    if ($listening.ContainsKey([int]$s.p)) { $status = "UP"; $proc = $procs[$listening[[int]$s.p]] }
  } else {
    $proc = $nodeProcs | Where-Object { $_.CommandLine -match [regex]::Escape($s.n) } | Select-Object -First 1
    if ($proc) { $status = "UP" }
  }
  $build = ""
  if ($proc -and $proc.CommandLine -match '\\bin\\(Debug|Release)\\') { $build = $Matches[1] }
  elseif ($proc -and $proc.Name -eq "node.exe") { $build = "node" }
  $readyText = "-"
  if ($s.p -and $status -eq "UP") { if ($ready[$s.n]) { $readyText = "OK" } else { $readyText = "FAIL" } }
  [pscustomobject]@{
    Service = $s.n
    Port    = $s.p
    Status  = $status
    Ready   = $readyText
    PID     = if ($proc) { $proc.ProcessId } else { $null }
    Started = if ($proc -and $proc.CreationDate) { $proc.CreationDate.ToString("HH:mm:ss") } else { "" }
    Build   = $build
    MemMB   = if ($proc) { [math]::Round($proc.WorkingSetSize / 1MB) } else { $null }
  }
}

$rows | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
$upCount = @($rows | Where-Object { $_.Status -eq "UP" }).Count
$readyCount = @($rows | Where-Object { $_.Ready -eq "OK" }).Count
$probed = @($rows | Where-Object { $_.Ready -ne "-" }).Count
$down = @($rows | Where-Object { $_.Status -eq "DOWN" } | ForEach-Object { $_.Service })
$failing = @($rows | Where-Object { $_.Ready -eq "FAIL" } | ForEach-Object { $_.Service })
$color = "Green"
if ($down.Count -gt 0 -or $failing.Count -gt 0) { $color = "Yellow" }
Write-Host ("Flota: {0}/{1} arriba, {2}/{3} listos (/health/ready)." -f $upCount, $rows.Count, $readyCount, $probed) -ForegroundColor $color
if ($down.Count -gt 0) { Write-Host ("Abajo: " + ($down -join ", ") + "  (logs\<servicio>.err.log; relanzar: scripts\restart-down.ps1)") -ForegroundColor Yellow }
if ($failing.Count -gt 0) { Write-Host ("Escuchan pero no estan listos: " + ($failing -join ", ")) -ForegroundColor Yellow }
