<#
  Validação da Etapa 1: compara o coletor com cargas conhecidas e fontes independentes.
  Uso:  pwsh tests/Validar-Etapa1.ps1   (com o projeto já compilado em Release)
  Não exige admin. Cria arquivos temporários em $env:TEMP e os apaga ao final.
#>
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $raiz 'src\Monitex.Coletor\bin\Release\net10.0-windows\Monitex.Coletor.exe'
$tmp = Join-Path $env:TEMP "monitorpc-validacao"
New-Item -ItemType Directory -Force $tmp | Out-Null
$inv = [Globalization.CultureInfo]::InvariantCulture
function Num($s) { if ([string]::IsNullOrEmpty($s)) { $null } else { [double]::Parse($s, $inv) } }
function Media($xs) { ($xs | Measure-Object -Average).Average }
$resultados = @()
function Registrar($teste, $ok, $detalhe) {
    $script:resultados += [pscustomobject]@{ Teste = $teste; Resultado = $(if ($ok) { 'PASSOU' } else { 'FALHOU' }); Detalhe = $detalhe }
}

# ---------------------------------------------------------------- T1: memória por processo
# Fonte independente: Get-Process (GetProcessMemoryInfo, via handle de cada processo).
$dump = Join-Path $tmp 'processos.csv'
& $exe --dump-processos $dump
$gp = @{}; Get-Process | ForEach-Object { $gp[$_.Id] = $_ }
$nosso = Import-Csv $dump -Delimiter ';'
$comparados = 0; $wsOk = 0; $commitOk = 0
foreach ($p in $nosso) {
    $o = $gp[[int]$p.pid]
    if (-not $o -or $o.WorkingSet64 -lt 20MB) { continue }   # ignora processos minúsculos (variação relativa grande)
    $comparados++
    $ws = (Num $p.ws_mb) * 1MB; $cm = (Num $p.commit_mb) * 1MB
    if ([math]::Abs($ws - $o.WorkingSet64) / $o.WorkingSet64 -lt 0.05) { $wsOk++ }
    if ([math]::Abs($cm - $o.PrivateMemorySize64) / [math]::Max($o.PrivateMemorySize64, 1) -lt 0.05) { $commitOk++ }
}
Registrar 'Memória por processo (working set)' ($wsOk / $comparados -ge 0.9) "$wsOk de $comparados processos (>20 MB) com diferença < 5% para Get-Process"
Registrar 'Memória por processo (commit privado)' ($commitOk / $comparados -ge 0.9) "$commitOk de $comparados processos com diferença < 5%"
Registrar 'Contagem de processos' ([math]::Abs($nosso.Count - $gp.Count) -le 5) "coletor: $($nosso.Count) | Get-Process: $($gp.Count) (o coletor exclui o processo Idle)"

# ---------------------------------------------------------------- T2: CPU com carga conhecida
# Uma thread em loop infinito, presa no processador lógico 5 -> esperado cpu5 ~100% e total +~8,3% (1/12).
$base = Join-Path $tmp 'cpu_base.csv'; $carga = Join-Path $tmp 'cpu_carga.csv'
& $exe --csv $base --segundos 6
$q = Start-Process pwsh -ArgumentList '-NoProfile', '-Command', 'while($true){}' -PassThru -WindowStyle Hidden
Start-Sleep -Milliseconds 500
$q.ProcessorAffinity = [IntPtr]0x20
Start-Sleep -Seconds 1
& $exe --csv $carga --segundos 8
$dumpCarga = Join-Path $tmp 'processos_carga.csv'
& $exe --dump-processos $dumpCarga
Stop-Process -Id $q.Id -Force
$cpuProcCarga = Num ((Import-Csv $dumpCarga -Delimiter ';' | Where-Object pid -eq $q.Id).cpu)
Registrar 'CPU do processo em loop (1 thread)' ($cpuProcCarga -ge 7.8 -and $cpuProcCarga -le 8.6) ("medido {0:F2}% (esperado 100/12 = 8,33%)" -f $cpuProcCarga)
$base2 = Join-Path $tmp 'cpu_base2.csv'
Start-Sleep -Seconds 1
& $exe --csv $base2 --segundos 6
# Linha de base = média de antes E depois da carga, para reduzir o efeito do ruído de fundo.
$b = @(Import-Csv $base -Delimiter ';') + @(Import-Csv $base2 -Delimiter ';'); $c = Import-Csv $carga -Delimiter ';'
$nucleo5 = Media ($c | ForEach-Object { Num $_.cpu5_uso })
$deltaTotal = (Media ($c | ForEach-Object { Num $_.cpu_tempo })) - (Media ($b | ForEach-Object { Num $_.cpu_tempo }))
"  [info] CPU total: base {0:F1}% | com carga {1:F1}%" -f (Media ($b | % { Num $_.cpu_tempo })), (Media ($c | % { Num $_.cpu_tempo }))
Registrar 'CPU: núcleo 5 com carga 100%' ($nucleo5 -ge 90) ("média medida no núcleo 5: {0:F1}%" -f $nucleo5)
"  [info] aumento do total com 1 thread: {0:F1} pontos (esperado ~8,3; varia com a carga de fundo, por isso não é critério)" -f $deltaTotal
# Verificação cruzada entre fontes independentes, amostra a amostra:
#   total PDH (% Processor Time)  ≈  soma da CPU dos processos (NtQuerySystemInformation) + DPC + interrupções
$todasCpu = @($b) + @($c)
$difs = $todasCpu | Select-Object -Skip 1 | ForEach-Object {
    [math]::Abs((Num $_.cpu_tempo) - ((Num $_.proc_cpu_soma) + (Num $_.cpu_dpc) + (Num $_.cpu_int)))
}
$difMedia = Media $difs
Registrar 'CPU: total PDH vs soma dos processos' ($difMedia -le 2) ("diferença média {0:F2} pontos em {1} amostras" -f $difMedia, $difs.Count)

# ---------------------------------------------------------------- T3: disco com gravação conhecida
# Grava 1 GiB com WriteThrough no disco do TEMP (C:) e integra a taxa medida pelo coletor.
$discoCsv = Join-Path $tmp 'disco.csv'
$col = Start-Process $exe -ArgumentList '--csv', $discoCsv, '--segundos', '20' -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 3
$arq = Join-Path $tmp 'carga.bin'
$buf = New-Object byte[] (4MB); (New-Object Random 42).NextBytes($buf)
$fs = [IO.FileStream]::new($arq, 'Create', 'Write', 'None', 4MB, [IO.FileOptions]::WriteThrough)
for ($i = 0; $i -lt 256; $i++) { $fs.Write($buf, 0, $buf.Length) }
$fs.Dispose()
$col.WaitForExit()
Remove-Item $arq -Force
$d = Import-Csv $discoCsv -Delimiter ';'
$colC = ($d[0].PSObject.Properties.Name | Where-Object { $_ -match '^disco_\d+_C_escr_bs$' })
$totalGravado = ($d | ForEach-Object { Num $_.$colC } | Measure-Object -Sum).Sum   # amostras de ~1 s
$razao = $totalGravado / 1GB
Registrar 'Disco C: gravação de 1 GiB' ($razao -ge 0.95 -and $razao -le 1.3) ("medido {0:F2} GiB (esperado ≥1,00; o excedente é atividade de fundo)" -f $razao)

# ---------------------------------------------------------------- T4: GPU vs nvidia-smi
# Obs.: "nvidia-smi -l -f" mantém o log em buffer e fica vazio se encerrado à força;
# por isso consultas avulsas a cada ~1 s, em paralelo ao coletor.
$gpuCsv = Join-Path $tmp 'gpu.csv'
$smiJob = Start-Job {
    1..10 | ForEach-Object {
        nvidia-smi '--query-gpu=temperature.gpu,utilization.gpu,memory.used' '--format=csv,noheader,nounits'
        Start-Sleep -Milliseconds 1000
    }
}
& $exe --csv $gpuCsv --segundos 10
$linhasSmi = Receive-Job $smiJob -Wait; Remove-Job $smiJob
$g = Import-Csv $gpuCsv -Delimiter ';'
$s = $linhasSmi | Where-Object { $_ -match '^\d' } | ForEach-Object { $x = $_ -split ',\s*'; [pscustomobject]@{ t = [double]$x[0]; u = [double]$x[1]; m = [double]$x[2] } }
if (-not $s) { throw 'nvidia-smi não retornou dados; teste de GPU inválido' }
$dt = [math]::Abs((Media ($g | % { Num $_.gpu_temp })) - (Media $s.t))
$dm = [math]::Abs((Media ($g | % { Num $_.gpu_vram_mb })) - (Media $s.m))
$du = [math]::Abs((Media ($g | % { Num $_.gpu_uso })) - (Media $s.u))
Registrar 'GPU: temperatura vs nvidia-smi' ($dt -le 2) ("diferença média {0:F1} °C" -f $dt)
Registrar 'GPU: VRAM usada vs nvidia-smi' ($dm -le 50) ("diferença média {0:F0} MB" -f $dm)
Registrar 'GPU: uso vs nvidia-smi' ($du -le 10) ("diferença média {0:F1} pontos (amostras não simultâneas)" -f $du)

# ---------------------------------------------------------------- T5: consumo do próprio monitor
$todas = @($b) + @($c) + @($g)
$cpuProprio = Media ($todas | % { Num $_.proprio_cpu })
$memProprio = ($todas | % { Num $_.proprio_mem_mb } | Measure-Object -Maximum).Maximum
$coleta = Media ($todas | % { Num $_.coleta_ms })
Registrar 'Consumo do monitor' ($cpuProprio -lt 1 -and $memProprio -lt 60) ("CPU média {0:F2}% | memória privada máx {1:F1} MB | coleta média {2:F1} ms" -f $cpuProprio, $memProprio, $coleta)

Remove-Item $tmp -Recurse -Force
$resultados | Format-Table -AutoSize -Wrap
if ($resultados.Resultado -contains 'FALHOU') { exit 1 }
