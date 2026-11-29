<#
  Gera o pacote de distribuição do Monitex PC (o mesmo que o GitHub Actions publica nos releases).

  Uso:  pwsh scripts/Empacotar.ps1 [-Versao 0.1.0]
  Saída: artefatos\Monitex-PC-<versao>-win-x64.zip, com:
     Monitex.Configurador.exe (+ dlls)   <- o usuário abre este para instalar/configurar
     servico\  agente\                    <- copiados para C:\Program Files\Monitex na instalação
     LEIA-ME.txt, LICENSE
  Requer o .NET 10 SDK. O pacote é "framework-dependent": quem instalar precisa do .NET 10 Desktop Runtime.
#>
param([string]$Versao)
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot -Parent
if (-not $Versao) { $Versao = ([xml](Get-Content (Join-Path $raiz 'Directory.Build.props'))).Project.PropertyGroup.Version }
$Versao = $Versao.TrimStart('v')

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
# Terminais abertos antes da instalação do SDK não têm o dotnet no PATH.
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue)?.Source ?? (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')
if (-not (Test-Path $dotnet)) { throw '.NET SDK não encontrado (winget install Microsoft.DotNet.SDK.10)' }

$artefatos = Join-Path $raiz 'artefatos'
$nome = "Monitex-PC-$Versao-win-x64"
$pasta = Join-Path $artefatos $nome
if (Test-Path $pasta) { Remove-Item $pasta -Recurse -Force }

foreach ($p in @(
        @{ proj = 'src\Monitex.Configurador'; dest = '' },
        @{ proj = 'src\Monitex.Servico'; dest = 'servico' },
        @{ proj = 'src\Monitex.Agente'; dest = 'agente' })) {
    $saida = if ($p.dest) { Join-Path $pasta $p.dest } else { $pasta }
    Write-Host "publicando $($p.proj)..."
    & $dotnet publish (Join-Path $raiz $p.proj) -c Release -r win-x64 --self-contained false -o $saida -p:Version=$Versao -p:DebugType=none --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "falha ao publicar $($p.proj)" }
}

Copy-Item (Join-Path $raiz 'LICENSE'), (Join-Path $raiz 'THIRD-PARTY-NOTICES.md') $pasta
@"
Monitex PC $Versao
==================

1. Instale o .NET 10 Desktop Runtime (x64), se ainda não tiver:
   https://dotnet.microsoft.com/download/dotnet/10.0
   (ou: winget install Microsoft.DotNet.DesktopRuntime.10)
2. Abra Monitex.Configurador.exe e clique em "Instalar" (pede permissão de administrador).
3. O painel fica em http://localhost:47800/ (ou pelo ícone perto do relógio).

Para temperatura e clock real da CPU, instale também o driver PawnIO pelo próprio configurador
(aba Instalação). Desinstalar: pelo configurador ou em Configurações > Aplicativos > Monitex PC.

Código-fonte e documentação: veja o repositório no GitHub.
"@ | Set-Content (Join-Path $pasta 'LEIA-ME.txt') -Encoding utf8

$zip = Join-Path $artefatos "$nome.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $pasta '*') -DestinationPath $zip
Write-Host "Pacote: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
