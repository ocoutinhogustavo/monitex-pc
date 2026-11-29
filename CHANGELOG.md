# Histórico de versões

## 0.1.2

- Configurador: opção "Criar atalhos na área de trabalho" (marcada por padrão; desmarcar remove os atalhos).

## 0.1.1

- Logo do Monitex PC nos executáveis, no ícone da bandeja, na janela do configurador e no painel (favicon).
- Resumo do diagnóstico preserva siglas ("CPU sobrecarregada" em vez de "cpu sobrecarregada").

## 0.1.0 — primeira versão

- Coleta contínua (1 amostra/s): CPU (total e por núcleo, DPC, interrupções, fila), memória, discos,
  rede, GPU NVIDIA, processos (Chrome/Edge separados por tipo), sensores (temperatura, potência e clock
  real da CPU, ventoinhas) e eventos do kernel (DPC/ISR por driver, latência por operação de disco).
- Detecção de engasgos: sonda de responsividade, janelas "Não respondendo" e marcação manual por atalho.
- Condições: CPU saturada, memória sob pressão, disco lento, VRAM cheia, driver segurando a CPU,
  temperatura alta.
- Diagnóstico por correlação (antes × durante × depois × normal), com nível de confiança limitado a
  90/100, evidências, processos envolvidos e como investigar.
- Painel web local: Dashboard, Monitoramento, Processos, Diagnósticos e Histórico.
- Configurador com janela: instalação, retenção, início automático, porta, atalho, fontes e limites.
