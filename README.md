<div align="center">

<img src="docs/imagens/logo.png" alt="Logo do Monitex PC" width="140">

# Monitex PC

**Descubra _por que_ o seu PC engasgou, e não só _que_ ele engasgou.**

[![CI](https://github.com/ocoutinhogustavo/monitex-pc/actions/workflows/ci.yml/badge.svg)](https://github.com/ocoutinhogustavo/monitex-pc/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/ocoutinhogustavo/monitex-pc?label=vers%C3%A3o)](https://github.com/ocoutinhogustavo/monitex-pc/releases)
[![Licença: MIT](https://img.shields.io/badge/licen%C3%A7a-MIT-blue)](LICENSE)
![Windows 10/11 x64](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D6?logo=windows)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)

<img src="docs/imagens/dashboard.png" alt="Dashboard do Monitex PC" width="900">

</div>

O Monitex PC monitora CPU, memória, disco, rede, GPU, sensores, drivers e processos o tempo todo, com
baixo consumo. Quando o computador congela, um programa para de responder ou você aperta o atalho de
marcação, ele compara o que aconteceu **antes, durante e depois** com o comportamento normal do PC e
monta hipóteses de causa com nível de confiança.

> [!IMPORTANT]
> **Os diagnósticos são correlações, não causas comprovadas.** Cada hipótese mostra as evidências
> medidas para você conferir. Quando nada medido explica o engasgo, o Monitex diz isso, em vez de
> inventar uma causa.

## Sumário
- [Recursos](#recursos)
- [Capturas de tela](#capturas-de-tela)
- [Instalação](#instalação)
- [Configurações](#configurações)
- [Como funciona](#como-funciona)
- [Privacidade](#privacidade)
- [Bibliotecas e componentes usados](#bibliotecas-e-componentes-usados)
- [Limitações](#limitações)
- [Desenvolvimento](#desenvolvimento)

## Recursos

- **Detecção de engasgos:**
  - sonda de responsividade (o sistema congelou por mais de 100 ms);
  - janelas "Não respondendo";
  - marcação manual por atalho de teclado (padrão **Ctrl+Alt+F12**).
- **Condições monitoradas:** CPU saturada, memória sob pressão, disco lento, VRAM cheia, driver
  segurando a CPU (DPC/ISR, com o nome do driver) e temperatura alta / redução de clock.
- **Diagnóstico explicado:** o que aconteceu, quando, quais recursos foram afetados, quais processos
  mudaram, a causa provável, a confiança (nunca 100%) e como investigar.
- **Painel local** com Dashboard, Monitoramento ao vivo, Processos, Diagnósticos e Histórico.
- **Histórico:**
  - 1 amostra por segundo (padrão: 7 dias);
  - resumos por minuto (padrão: 90 dias);
  - eventos guardados para sempre;
  - consulta "o que acontecia às HH:MM".
- **Processos do Chrome/Edge separados por tipo:** abas, extensões, processo de GPU, utilitários.
- **Leve:** ~0,4% de CPU e ~80 MB de RAM no PC de testes. Os gráficos só consomem recursos com o
  painel aberto.
- **Configurador com janela:** instalação, retenção, início automático, porta, atalho, fontes e limites.

## Capturas de tela

| Diagnóstico de um engasgo | Monitoramento ao vivo |
|---|---|
| <img src="docs/imagens/diagnostico.png" alt="Diagnóstico" width="380"> | <img src="docs/imagens/monitoramento.png" alt="Monitoramento" width="560"> |

<details>
<summary><b>Histórico e configurador</b></summary>

<img src="docs/imagens/historico.png" alt="Histórico" width="900">

| Retenção do histórico | Fontes e limites de detecção |
|---|---|
| <img src="docs/imagens/configurador-historico.png" alt="Configurador: histórico" width="420"> | <img src="docs/imagens/configurador-deteccao.png" alt="Configurador: detecção" width="420"> |

</details>

## Instalação

**Requisitos:** Windows 10 ou 11, 64 bits (x64). Testado no Windows 10 22H2. **Só para Windows**:
quase toda a coleta usa recursos exclusivos do sistema.

1. Instale o **.NET 10 Desktop Runtime (x64)**: `winget install Microsoft.DotNet.DesktopRuntime.10`
   ou pelo site https://dotnet.microsoft.com/download/dotnet/10.0
2. Baixe o `.zip` da página [Releases](https://github.com/ocoutinhogustavo/monitex-pc/releases),
   extraia e abra **`Monitex.Configurador.exe`**.
3. Clique em **Instalar**. O Windows pede permissão de administrador.
4. Opcional, mas recomendado: na mesma tela, **"Instalar driver de sensores (PawnIO)"**, para ler a
   temperatura e o clock real da CPU.

Depois de instalado:
- o serviço coleta desde a inicialização do Windows;
- o ícone perto do relógio abre o painel (http://localhost:47800/);
- o configurador fica no menu Iniciar ("Monitex PC - Configurações").

Para desinstalar, use o configurador ou *Configurações > Aplicativos > Monitex PC*. O histórico é
mantido, a menos que você peça para apagar.

<details>
<summary><b>O que a instalação altera no sistema</b></summary>

- Serviço do Windows `Monitex` (roda como LocalSystem: sensores e eventos do kernel exigem administrador).
- Arquivos em `C:\Program Files\Monitex`; dados e configuração em `C:\ProgramData\Monitex`.
- Agente da bandeja na inicialização do usuário (`HKCU\...\Run`), atalhos no menu Iniciar e entrada em
  "Aplicativos instalados".
- O driver PawnIO só é instalado se você pedir. Ele é de terceiros e vem pelo winget; para remover:
  `winget uninstall namazso.PawnIO`.

</details>

## Configurações

| Aba | O que dá para ajustar |
|---|---|
| Histórico | Dias de dados detalhados e de resumos, com estimativa de espaço (~85 MB por dia de detalhe, medido) |
| Inicialização | Iniciar a coleta com o Windows; mostrar o ícone na bandeja ao entrar; atalhos na área de trabalho |
| Painel e atalho | Porta do painel; combinação de teclas para marcar engasgos |
| Detecção | Ligar/desligar sensores e ETW; limites de congelamento, CPU, RAM, disco, DPC, VRAM e temperatura máxima da CPU |

As configurações ficam em `C:\ProgramData\Monitex\config.json`.

## Como funciona

```
[Agente na bandeja]  --HTTP localhost-->  [Serviço Monitex]  -->  SQLite (C:\ProgramData\Monitex)
 atalho, janelas travadas                 coleta 1x/s, detecção,        ^
                                          diagnóstico, painel web  -----+--> navegador
```

| Fonte | Para quê |
|---|---|
| Contadores do Windows (PDH) | CPU, memória, disco, rede, GPU |
| NtQuerySystemInformation | Todos os processos numa única chamada |
| NVML (driver NVIDIA) | Uso, temperatura, clocks e VRAM da GPU |
| LibreHardwareMonitor + PawnIO | Temperatura, potência e clock real da CPU; ventoinhas |
| ETW (eventos do kernel) | Duração de DPCs/interrupções por driver; latência de cada operação de disco |
| Sonda de responsividade | Quanto uma thread comum atrasa para acordar (revela congelamentos) |

O diagnóstico compara, para cada métrica: **antes** (média de ~55 s a 5 s antes), **durante** (pior
valor), **depois** (média de 5 s a 30 s depois) e **normal** (mediana da última hora sem eventos). A
confiança sobe quando o recurso fica anormal *só* durante o engasgo e cai quando ele já estava anormal
antes e depois (condição crônica).

## Privacidade

- **Tudo fica no seu computador.** Nada é enviado para a internet, e não há telemetria nem conta.
- **Sem IA:** o diagnóstico usa regras fixas e abertas (`src/Monitex.Nucleo/Analise`).
- O painel só aceita conexões do próprio computador: escuta apenas em `localhost`, recusa outros hosts
  (proteção contra DNS rebinding) e exige um cabeçalho próprio nas rotas de escrita.

## Bibliotecas e componentes usados

| Componente | Licença | Uso |
|---|---|---|
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | MPL-2.0 | Sensores: temperatura, potência e clock da CPU, ventoinhas, discos |
| [Microsoft.Diagnostics.Tracing.TraceEvent](https://github.com/microsoft/perfview) | MIT | Eventos do kernel (ETW): DPC/ISR e latência de disco |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) + [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) + [SQLite](https://sqlite.org) | MIT / Apache-2.0 / domínio público | Banco de dados local |
| [System.ServiceProcess.ServiceController](https://github.com/dotnet/runtime) | MIT | Serviço do Windows |
| [PawnIO](https://pawnio.eu) (opcional, não incluído) | Freeware proprietário | Driver usado pelo LibreHardwareMonitor; instalado pelo winget só se você pedir |
| NVML (driver NVIDIA, não incluída) | Parte do driver | Dados da GPU NVIDIA |
| [xUnit](https://xunit.net) (só desenvolvimento) | Apache-2.0 | Testes automatizados |

Lista completa, com as dependências indiretas e as versões: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
O painel web não usa bibliotecas externas: HTML, CSS e JavaScript puros, com gráficos próprios.

## Limitações

- Dados de GPU detalhados só em placas NVIDIA (outras aparecem apenas nos contadores do Windows).
- Não mede tempo de quadro em jogos (FPS/frametime).
- Engasgos menores que o limite da sonda (padrão 100 ms) não viram evento; aparecem no gráfico.
- Gravações em disco feitas pelo cache do Windows aparecem como processo "System".
- Testado em um único PC (Ryzen 5 5600, GTX 1050 Ti, Windows 10). Nomes de sensores variam entre placas.

## Desenvolvimento

Requer o [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build Monitex.slnx -c Release
dotnet test tests/Monitex.Testes -c Release
# serviço no terminal (sem admin: sensores e ETW ficam indisponíveis, e isso é informado)
src\Monitex.Servico\bin\Release\net10.0-windows\Monitex.Servico.exe --console --dados .\dados-dev --porta 47801
pwsh scripts/Empacotar.ps1               # gera artefatos\Monitex-PC-<versão>-win-x64.zip
```

<details>
<summary><b>Validações em hardware real</b></summary>

```powershell
pwsh tests/Validar-Etapa1.ps1                        # coleta comparada com cargas conhecidas (~1 min)
pwsh tests/Validar-Deteccao.ps1                      # provoca 3 engasgos e confere o diagnóstico (TRAVA o PC por ~5 s)
pwsh tests/Validar-Configurador.ps1 -Pacote <pasta>  # instala, configura, desinstala e reinstala (admin)
```
</details>

| Projeto | Papel |
|---|---|
| `src/Monitex.Nucleo` | Coleta, detecção, diagnóstico, banco, servidor HTTP |
| `src/Monitex.Servico` | Serviço do Windows + painel web (`web/`) |
| `src/Monitex.Agente` | Ícone na bandeja: atalho e janelas "Não respondendo" |
| `src/Monitex.Configurador` | Instalador/configurador com janela |
| `src/Monitex.Config` | Configuração compartilhada (`config.json`) |
| `src/Monitex.Coletor` | Console de diagnóstico da coleta (CSV) |
| `tests/` | Testes automatizados (xUnit) e validações em hardware real |

**Publicar uma versão:** `git tag v0.1.0 && git push origin v0.1.0`. O GitHub Actions testa, empacota e
cria o release com o `.zip`.

## Licença

[MIT](LICENSE). Componentes de terceiros: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
