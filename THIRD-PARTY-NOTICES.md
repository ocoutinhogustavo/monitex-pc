# Componentes de terceiros

O Monitex PC é distribuído sob a licença [MIT](LICENSE). Ele usa os componentes abaixo, cada um com a
própria licença. As licenças foram conferidas nos pacotes NuGet de cada componente (versões em uso).

## Bibliotecas incluídas no pacote

| Componente | Versão | Licença | Para que serve | Código-fonte |
|---|---|---|---|---|
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | Temperatura, potência e clock da CPU; ventoinhas; temperatura dos discos | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | Dependência do LibreHardwareMonitor | https://github.com/Blacktempel/BlackSharp |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | Dependência do LibreHardwareMonitor (discos) | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | Dependência do LibreHardwareMonitor (memória) | https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp | 2.6.4 | Apache-2.0 | Dependência do LibreHardwareMonitor (dispositivos USB/HID) | https://software.seekye.com/hidsharp |
| Mono.Posix.NETStandard | 1.0.0 | MIT (licença do projeto Mono, indicada pelo pacote) | Dependência do LibreHardwareMonitor | https://github.com/mono/mono |
| Microsoft.Diagnostics.Tracing.TraceEvent | 4.0.2 | MIT | Leitura de eventos do kernel (ETW): DPC/ISR e latência de disco | https://github.com/microsoft/perfview |
| Microsoft.Diagnostics.NETCore.Client | 0.2.661903 | MIT | Dependência do TraceEvent | https://github.com/dotnet/diagnostics |
| Microsoft.Data.Sqlite | 10.0.15 | MIT | Banco de dados local (histórico) | https://github.com/dotnet/efcore |
| SQLitePCLRaw (bundle_e_sqlite3, core, provider) | 2.1.13 | Apache-2.0 | Ponte entre .NET e o SQLite nativo | https://github.com/ericsink/SQLitePCL.raw |
| SQLite (e_sqlite3) | — | Domínio público | Motor do banco de dados | https://sqlite.org |
| System.ServiceProcess.ServiceController, System.Management, System.IO.Ports, System.CodeDom, System.Diagnostics.EventLog, Microsoft.Extensions.*.Abstractions | 8.x–10.x | MIT | Bibliotecas do .NET (serviço do Windows e dependências) | https://github.com/dotnet/runtime |

Os componentes MPL-2.0 são usados sem modificações; o código-fonte deles está nos links acima.

## Componentes do sistema (NÃO incluídos no pacote)

| Componente | Licença | Como é usado |
|---|---|---|
| .NET 10 Runtime | MIT | Necessário para executar; instalado pelo usuário (https://dotnet.microsoft.com) |
| NVIDIA Management Library (`nvml.dll`) | Parte do driver NVIDIA | Carregada do driver já instalado no Windows, para ler dados da GPU |
| PawnIO (driver) | Proprietária, gratuita (freeware) | Opcional. Instalado pelo winget (`namazso.PawnIO`) somente se o usuário pedir no configurador; necessário para os sensores da CPU. https://pawnio.eu |
| APIs do Windows (PDH, ETW, NtQuerySystemInformation, Win32) | Parte do Windows | Fontes de métricas do sistema |

## Somente para desenvolvimento (não distribuídos)

| Componente | Licença |
|---|---|
| xUnit | Apache-2.0 |
| Microsoft.NET.Test.Sdk, coverlet.collector | MIT |
