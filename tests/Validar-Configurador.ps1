<#
  Validação ponta a ponta do configurador (EXIGE ADMINISTRADOR). Instala de verdade.
  Uso (terminal elevado):  pwsh tests/Validar-Configurador.ps1 -Pacote artefatos\Monitex-PC-<versao>-win-x64 [-Saida resultado.txt]
  Sequência: instalar -> mudar configuração e aplicar -> conferir porta/atalho/retenção -> restaurar padrões
             -> desinstalar (mantendo dados) -> conferir remoção -> reinstalar.
#>
param([Parameter(Mandatory)][string]$Pacote, [string]$Saida)
$ErrorActionPreference = 'Stop'
$exe = Join-Path (Resolve-Path $Pacote) 'Monitex.Configurador.exe'
$cfgArq = Join-Path $env:ProgramData 'Monitex\config.json'
$resultados = [System.Collections.Generic.List[object]]::new()
function Registrar($t, $ok, $d) { $resultados.Add([pscustomobject]@{ Teste = $t; Resultado = $(if ($ok) { 'PASSOU' } else { 'FALHOU' }); Detalhe = $d }) }
function Rodar([string[]]$a) { $p = Start-Process $exe -ArgumentList $a -Wait -PassThru -WindowStyle Hidden; $p.ExitCode }
function Estado { $f = New-TemporaryFile; & $exe --estado --log $f.FullName | Out-Null; Start-Sleep -Milliseconds 300; $j = (Get-Content $f.FullName -Raw) -replace '^\S+ ', ''; Remove-Item $f; $j | ConvertFrom-Json }
function Api($porta) { try { Invoke-RestMethod "http://localhost:$porta/api/estado" -TimeoutSec 3 } catch { $null } }
function EsperarApi($porta) { for ($i = 0; $i -lt 30; $i++) { if ($r = Api $porta) { return $r }; Start-Sleep 1 }; $null }
Add-Type -Namespace TesteCfg -Name Teclas -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool RegisterHotKey(System.IntPtr h, int id, uint mods, uint vk);
[DllImport("user32.dll")] public static extern bool UnregisterHotKey(System.IntPtr h, int id);
'@
# true = livre (conseguimos registrar), false = em uso (por exemplo, pelo agente)
function AtalhoLivre([uint32]$vk) { $ok = [TesteCfg.Teclas]::RegisterHotKey([IntPtr]::Zero, 77, 3, $vk); if ($ok) { [void][TesteCfg.Teclas]::UnregisterHotKey([IntPtr]::Zero, 77) }; $ok }

$legadoAntes = [bool](Get-Service MonitorPC -ErrorAction SilentlyContinue)

# ---------- 1. instalar
$c = Rodar @('--instalar')
$e = Estado
Registrar 'Instalar' ($c -eq 0 -and $e.Instalado -and $e.ServicoRodando -and $e.ServicoAutomatico -and $e.AgenteNoLogin) "exit $c, serviço $($e.StatusServico), automático=$($e.ServicoAutomatico), agente no login=$($e.AgenteNoLogin)"
Registrar 'Instalação antiga removida' (-not (Get-Service MonitorPC -ErrorAction SilentlyContinue) -and -not (Test-Path "$env:ProgramFiles\MonitorPC")) "havia legado: $legadoAntes"
Registrar 'Dados migrados' (Test-Path "$env:ProgramData\Monitex\monitex.db") 'monitex.db presente'
Registrar 'Entrada em Aplicativos instalados' (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Monitex') ''
$desk = [Environment]::GetFolderPath('DesktopDirectory')
Registrar 'Atalhos na área de trabalho' ((Test-Path "$desk\Monitex PC.url") -and (Test-Path "$desk\Monitex PC - Configurações.lnk")) $desk
Registrar 'Atalhos no menu Iniciar' ((Get-ChildItem "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Monitex PC" -ErrorAction SilentlyContinue).Count -eq 2) ''
$api = EsperarApi 47800
Registrar 'Painel responde na porta padrão' ($null -ne $api) "retenção $($api.configuracao.diasDetalhado) dias"
Start-Sleep 4
Registrar 'Agente segura o atalho padrão' (-not (AtalhoLivre 0x7B)) 'Ctrl+Alt+F12 em uso'

# ---------- 2. mudar configuração e aplicar
$cfg = Get-Content $cfgArq -Raw | ConvertFrom-Json
$cfg.porta = 47801; $cfg.atalho = 'Ctrl+Alt+F11'; $cfg.diasDetalhado = 10
$cfg | ConvertTo-Json -Depth 5 | Set-Content $cfgArq -Encoding utf8
$c = Rodar @('--aplicar')
$api = EsperarApi 47801
Registrar 'Aplicar: porta nova' ($c -eq 0 -and $null -ne $api -and $null -eq (Api 47800)) "47801 responde=$($null -ne $api)"
Registrar 'Aplicar: retenção nova' ($api.configuracao.diasDetalhado -eq 10) "$($api.configuracao.diasDetalhado) dias"
Start-Sleep 4
Registrar 'Agente recarregou o atalho' ((-not (AtalhoLivre 0x7A)) -and (AtalhoLivre 0x7B)) 'F11 em uso, F12 livre'

# ---------- 3. restaurar padrões
$cfg.porta = 47800; $cfg.atalho = 'Ctrl+Alt+F12'; $cfg.diasDetalhado = 7
$cfg | ConvertTo-Json -Depth 5 | Set-Content $cfgArq -Encoding utf8
$c = Rodar @('--aplicar')
Registrar 'Padrões restaurados' ($c -eq 0 -and $null -ne (EsperarApi 47800)) ''

# ---------- 4. desinstalar mantendo dados
$c = Rodar @('--desinstalar')
Start-Sleep 2
Registrar 'Desinstalar' ($c -eq 0 -and -not (Get-Service Monitex -ErrorAction SilentlyContinue) -and -not (Test-Path "$env:ProgramFiles\Monitex") -and -not (Get-Process Monitex.Agente -ErrorAction SilentlyContinue)) "exit $c"
Registrar 'Desinstalar manteve os dados' (Test-Path "$env:ProgramData\Monitex\monitex.db") ''
Registrar 'Desinstalar limpou registro e atalhos' (-not (Test-Path "$desk\Monitex PC.url") -and -not (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Monitex') -and -not (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Monitex PC") -and $null -eq (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'Monitex.Agente' -ErrorAction SilentlyContinue)) ''

# ---------- 5. reinstalar
$c = Rodar @('--instalar')
Registrar 'Reinstalar' ($c -eq 0 -and $null -ne (EsperarApi 47800)) "exit $c"

$texto = $resultados | Format-Table -AutoSize -Wrap | Out-String -Width 200
if ($Saida) { $texto | Set-Content $Saida -Encoding utf8 } else { $texto }
if ($resultados.Resultado -contains 'FALHOU') { exit 1 }
