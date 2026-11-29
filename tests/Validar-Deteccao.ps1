<#
  Validação ponta a ponta do detector, com o serviço e o agente rodando.
  Provoca 3 sintomas conhecidos e confere se viram eventos com o diagnóstico esperado:
   1. janela que para de responder por 15 s        -> ProgramaNaoRespondendo (processo = o da janela)
   2. atalho Ctrl+Alt+F12 sintetizado              -> MarcacaoManual
   3. CPU saturada por threads de prioridade alta  -> AtrasoSistema, hipótese principal "cpu", processo de teste citado
  ATENÇÃO: o cenário 3 deixa o PC travado por ~5 s, de propósito.
  Uso: pwsh tests/Validar-Deteccao.ps1 [-Porta 47800]
#>
param([int]$Porta = 47800)
$ErrorActionPreference = 'Stop'
$base = "http://localhost:$Porta"
$inicio = [DateTimeOffset]::Now.ToUnixTimeMilliseconds()
function Agora { [DateTimeOffset]::Now.ToUnixTimeMilliseconds() }
function Esperar([int]$ms) { [Threading.Thread]::Sleep($ms) }

# ---------- 1. janela travada
Write-Host '[1] abrindo janela que trava por 15 s...'
# Minimized, não Hidden: com Hidden o Windows aplica SW_HIDE à primeira janela do processo (o formulário)
# e o agente ignora janelas invisíveis (verificado).
$janela = Start-Process pwsh -PassThru -WindowStyle Minimized -ArgumentList '-NoProfile', '-Command', @'
Add-Type -AssemblyName System.Windows.Forms
$f = New-Object Windows.Forms.Form
$f.Text = 'Monitex-Teste-Travado'
$f.Add_Shown({ [Threading.Thread]::Sleep(15000); $f.Close() })
[Windows.Forms.Application]::Run($f)
'@
Esperar 40000

# ---------- 2. atalho sintetizado
Write-Host '[2] enviando Ctrl+Alt+F12...'
Add-Type -Namespace Teste -Name Teclado -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, System.UIntPtr extra);'
$tMarcacao = Agora
foreach ($vk in 0x11, 0x12, 0x7B) { [Teste.Teclado]::keybd_event($vk, 0, 0, [UIntPtr]::Zero) }
foreach ($vk in 0x7B, 0x12, 0x11) { [Teste.Teclado]::keybd_event($vk, 0, 2, [UIntPtr]::Zero) }
Esperar 40000

# ---------- 3. congelamento por CPU
Write-Host '[3] saturando a CPU com prioridade alta por ~5 s (o PC vai travar)...'
$carga = Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', @'
# Threads em C#: scriptblocks do PowerShell não rodam em threads sem runspace (verificado).
Add-Type -TypeDefinition 'public static class Carga { public static void Rodar(int s) { var fim = System.DateTime.UtcNow.AddSeconds(s); var ts = new System.Threading.Thread[System.Environment.ProcessorCount]; for (int i = 0; i < ts.Length; i++) { ts[i] = new System.Threading.Thread(() => { while (System.DateTime.UtcNow < fim) { } }); ts[i].Start(); } foreach (var t in ts) t.Join(); } }'
[System.Threading.Thread]::Sleep(8000) # deixa passar o pico de páginas da compilação antes da carga
[System.Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'High'
[Carga]::Rodar(5)
'@
$carga.WaitForExit()
$pidCarga = $carga.Id
Write-Host "    carga encerrada (pid $pidCarga). Aguardando diagnósticos (janela 'depois' de 30 s + gravação em lote)..."

# ---------- espera os 3 sintomas
$limite = (Get-Date).AddSeconds(150)
do {
    Esperar 5000
    $ev = (Invoke-RestMethod "$base/api/eventos?de=$inicio&categoria=Sintoma").eventos
} until ((($ev | Where-Object tipo -eq 'AtrasoSistema').Count -ge 1 -and ($ev | Where-Object tipo -eq 'MarcacaoManual').Count -ge 1 -and ($ev | Where-Object tipo -eq 'ProgramaNaoRespondendo').Count -ge 1) -or (Get-Date) -gt $limite)

$resultados = @()
function Registrar($t, $ok, $d) { $script:resultados += [pscustomobject]@{ Teste = $t; Resultado = $(if ($ok) { 'PASSOU' } else { 'FALHOU' }); Detalhe = $d } }

$nr = $ev | Where-Object tipo -eq 'ProgramaNaoRespondendo' | Select-Object -First 1
Registrar 'Janela travada detectada' ($nr -and $nr.processo -eq 'pwsh.exe' -and $nr.pid -eq $janela.Id) $(if ($nr) { "$($nr.processo) pid $($nr.pid) (esperado $($janela.Id)), duração $([math]::Round(($nr.fim-$nr.inicio)/1000)) s" } else { 'não detectada' })

$mm = $ev | Where-Object tipo -eq 'MarcacaoManual' | Select-Object -First 1
Registrar 'Atalho Ctrl+Alt+F12' ($mm -and [math]::Abs($mm.inicio - $tMarcacao) -lt 3000) $(if ($mm) { "registrada $([math]::Round(($mm.inicio-$tMarcacao)/1000.0,1)) s após o envio" } else { 'não registrada (o agente está rodando?)' })

$at = $ev | Where-Object tipo -eq 'AtrasoSistema' | Sort-Object valorPico -Descending | Select-Object -First 1
if ($at) {
    $d = (Invoke-RestMethod "$base/api/eventos/$($at.id)").diagnostico
    $h = $d.hipoteses[0]
    $citado = ($h.processos | Where-Object pid -eq $pidCarga) -ne $null
    Registrar 'Congelamento detectado' $true "atraso de $([math]::Round($at.valorPico)) ms"
    Registrar 'Hipótese principal = CPU' ($h.codigo -eq 'cpu') "$($h.codigo) - confiança $($h.nivelConfianca) ($($h.confianca))"
    Registrar 'Processo de carga citado' $citado (($h.processos | ForEach-Object { "$($_.nome)/$($_.pid): $($_.motivo)" }) -join ' | ')
    Write-Host "`nResumo do diagnóstico: $($d.resumo)"
} else { Registrar 'Congelamento detectado' $false 'nenhum AtrasoSistema' }

$resultados | Format-Table -AutoSize -Wrap
if ($resultados.Resultado -contains 'FALHOU') { exit 1 }
