import { Grafico, el, formatar, bytes } from './grafico.js';

// ------------------------------------------------------------------ infraestrutura

async function api(url) {
  const r = await fetch(url, { cache: 'no-store' });
  if (!r.ok) throw new Error(`${r.status} ${url}`);
  return r.json();
}

const fmtHora = ts => new Date(ts).toLocaleTimeString('pt-BR');
const fmtDataHora = ts => new Date(ts).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' });
const duracao = (ini, fim) => {
  if (!fim || fim <= ini) return '';
  const s = Math.round((fim - ini) / 1000);
  return s < 60 ? `${s} s` : s < 3600 ? `${Math.floor(s / 60)} min ${s % 60} s` : `${(s / 3600).toFixed(1)} h`;
};
const ICONE = { Sintoma: '⛔', Condicao: '⚠' };

/** Tarefa periódica que pausa com a aba do navegador oculta (não gasta recursos à toa). */
class Periodico {
  constructor(fn, ms) { this.fn = fn; this.ms = ms; this.id = null; this.ativo = false; }
  iniciar() { if (this.ativo) return; this.ativo = true; this.rodar(); }
  parar() { this.ativo = false; clearTimeout(this.id); }
  async rodar() {
    if (!this.ativo) return;
    if (!document.hidden) { try { await this.fn(); } catch (e) { console.warn(e); } }
    this.id = setTimeout(() => this.rodar(), this.ms);
  }
}

const estadoGlobal = { estado: null };

// ------------------------------------------------------------------ barra de status

const status = new Periodico(async () => {
  const s = document.getElementById('status');
  try {
    const e = await api('/api/estado');
    estadoGlobal.estado = e;
    const inativas = e.fontes.filter(f => !f.ativa).length;
    s.replaceChildren();
    const ponto = el('span', 'ponto ' + (inativas ? 'aviso' : 'bom'));
    s.append(ponto, document.createTextNode(inativas ? `coletando · ${inativas} fonte(s) indisponível(is)` : 'coletando · todas as fontes ativas'));
    if (e.consumo) {
      s.append(el('br'), document.createTextNode(`o monitor usa ${e.consumo.cpuPct.toFixed(2)}% de CPU e ${e.consumo.memoriaPrivadaMB.toFixed(0)} MB`));
    }
    document.getElementById('rodape').textContent =
      `${e.maquina} · banco ${bytes(e.banco.tamanhoBytes)} · retenção ${e.configuracao?.diasDetalhado ?? '?'} dias (detalhe) / ${e.configuracao?.diasResumo ?? '?'} dias (resumo) · ${e.banco.amostras.toLocaleString('pt-BR')} amostras · ${e.banco.eventos} eventos` +
      (e.banco.primeira ? ` · histórico desde ${fmtDataHora(e.banco.primeira)}` : '') + ' · os diagnósticos indicam correlações, não causas comprovadas.';
  } catch {
    s.replaceChildren(el('span', 'ponto critico'), document.createTextNode('serviço não responde'));
  }
}, 2000);

// ------------------------------------------------------------------ abas

const abas = {};
let abaAtual = null;

function mostrarAba(nome, param) {
  document.querySelectorAll('.abas button').forEach(b => b.setAttribute('aria-selected', String(b.dataset.aba === nome)));
  document.querySelectorAll('.aba').forEach(s => s.classList.toggle('oculto', s.id !== `aba-${nome}`));
  if (abaAtual && abaAtual !== abas[nome]) abaAtual.desativar?.();
  abaAtual = abas[nome];
  abaAtual.ativar(param);
  history.replaceState(null, '', `#${nome}${param ? '/' + param : ''}`);
}

document.querySelectorAll('.abas button').forEach(b => b.addEventListener('click', () => mostrarAba(b.dataset.aba)));

// ------------------------------------------------------------------ Dashboard

function sparkline(canvas, valores) {
  const w = canvas.clientWidth, h = canvas.clientHeight, dpr = devicePixelRatio || 1;
  canvas.width = w * dpr; canvas.height = h * dpr;
  const g = canvas.getContext('2d'); g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, w, h);
  const vs = valores.filter(v => v !== null && v !== undefined);
  if (vs.length < 2) return;
  const max = Math.max(...vs, 1e-9), min = Math.min(...vs, 0);
  const x = i => i / (valores.length - 1) * (w - 6) + 1, y = v => h - 3 - (v - min) / (max - min || 1) * (h - 6);
  g.strokeStyle = '#6b6b6b'; g.lineWidth = 1.5; g.lineJoin = 'round'; g.beginPath();
  let iniciado = false;
  valores.forEach((v, i) => { if (v === null || v === undefined) { iniciado = false; return; } iniciado ? g.lineTo(x(i), y(v)) : g.moveTo(x(i), y(v)); iniciado = true; });
  g.stroke();
  const ult = valores.length - 1;
  if (valores[ult] !== null && valores[ult] !== undefined) { g.fillStyle = '#338ced'; g.beginPath(); g.arc(x(ult), y(valores[ult]), 3, 0, Math.PI * 2); g.fill(); }
}

abas.dashboard = (() => {
  const raiz = document.getElementById('aba-dashboard');
  let montado = false;
  const tiles = {};
  const TILES = [
    { k: 'cpu_util', rot: 'CPU', u: '%', det: e => `${e.amostra.cpu.filaProcessador.toFixed(0)} threads na fila` },
    { k: 'mem_usada_pct', rot: 'RAM em uso', u: '%', det: e => `${((e.amostra.memoria.totalMB - e.amostra.memoria.disponivelMB) / 1024).toFixed(1)} de ${(e.amostra.memoria.totalMB / 1024).toFixed(0)} GB` },
    { k: 'disco_lat_max_ms', rot: 'Tempo de resposta do disco', u: 'ms', det: e => `pior disco · ${Math.max(...e.amostra.discos.map(d => d.ativoPct)).toFixed(0)}% ocupado` },
    { k: 'gpu', rot: 'GPU', u: '%', det: e => e.amostra.gpu ? `VRAM ${formatar(e.amostra.gpu.vramUsadaMB, 'MB')} de ${formatar(e.amostra.gpu.vramTotalMB, 'MB')}` : 'indisponível' },
    { k: 'cpu_temp', rot: 'Temperatura da CPU', u: '°C', det: e => e.amostra.sensores ? `potência ${formatar(e.amostra.sensores.cpuPotenciaW, 'W')}` : 'requer serviço/admin' },
    { k: 'gpu_temp', rot: 'Temperatura da GPU', u: '°C', det: e => e.amostra.gpu ? `clock ${e.amostra.gpu.clockGraficoMHz ?? '—'} MHz` : '' },
    { k: 'atraso_max_ms', rot: 'Responsividade (atraso máx.)', u: 'ms', det: () => 'quanto o sistema demorou para atender' },
    { k: 'dpc_max_ms', rot: 'DPC mais longo (drivers)', u: 'ms', det: e => e.amostra.etw ? (e.amostra.etw.dpcMaxDriver ?? '—') : 'requer serviço/admin' },
  ];
  let heroi, cardFontes, cardConsumo, cardAndamento, cardSensores;

  function montar() {
    heroi = el('div', 'card heroi');
    const grade = el('div', 'grade-tiles');
    for (const t of TILES) {
      const c = el('div', 'card tile');
      const v = el('div', 'valor', '—'), d = el('div', 'detalhe'), cv = el('canvas');
      c.append(el('div', 'rotulo', t.rot), v, d, cv);
      grade.append(c);
      tiles[t.k] = { v, d, cv, t };
    }
    const cards = el('div', 'grade-cards');
    cardAndamento = el('div', 'card'); cardFontes = el('div', 'card'); cardConsumo = el('div', 'card'); cardSensores = el('div', 'card');
    cards.append(cardAndamento, cardSensores, cardFontes, cardConsumo);
    raiz.append(heroi, grade, cards);
    montado = true;
  }

  async function atualizar() {
    const [e, rec, evs] = await Promise.all([
      estadoGlobal.estado ? Promise.resolve(estadoGlobal.estado) : api('/api/estado'),
      api(`/api/recente?segundos=120&m=${TILES.map(t => t.k).join(',')}`),
      api(`/api/eventos?de=${Date.now() - 86400_000}&categoria=Sintoma`),
    ]);
    if (!e.amostra) return;
    for (const { v, d, cv, t } of Object.values(tiles)) {
      v.textContent = formatar(e.amostra.metricas[t.k], t.u);
      try { d.textContent = t.det(e); } catch { d.textContent = ''; }
      sparkline(cv, rec.valores[t.k] || []);
    }

    // herói: engasgos nas últimas 24 h
    heroi.replaceChildren();
    const n = evs.eventos.length;
    const num = el('div', 'valor-heroi', String(n));
    const txt = el('div', 'texto');
    txt.append(el('h2', null, n === 1 ? 'engasgo detectado nas últimas 24 h' : 'engasgos detectados nas últimas 24 h'));
    if (n > 0) {
      const u = evs.eventos[0];
      txt.append(el('p', 'sub', `Último: ${u.titulo.toLowerCase()} em ${fmtDataHora(u.inicio)}.`));
      if (u.resumo) txt.append(el('p', null, u.resumo));
      const b = el('button', 'botao', 'Ver diagnóstico'); b.type = 'button';
      b.addEventListener('click', () => mostrarAba('diagnosticos', u.id));
      txt.append(b);
    } else {
      txt.append(el('p', 'sub', `Nenhum congelamento, janela travada ou marcação manual registrada. Se sentir um engasgo, aperte ${e.configuracao?.atalho ?? 'o atalho do agente'} na hora.`));
    }
    heroi.append(num, txt);

    // em andamento
    const evAnd = await api(`/api/eventos?de=${Date.now() - 600_000}`);
    cardAndamento.replaceChildren(el('h3', null, 'Agora'));
    if (!evAnd.emAndamento.length) cardAndamento.append(el('p', 'sub', 'Nenhum evento em andamento.'));
    for (const x of evAnd.emAndamento) {
      const p = el('p');
      p.append(el('span', null, `${ICONE[x.categoria]} ${x.titulo}`), el('br'), el('span', 'sub', `${x.descricao} · desde ${fmtHora(x.inicio)}`));
      cardAndamento.append(p);
    }

    // sensores
    cardSensores.replaceChildren(el('h3', null, 'Sensores'));
    const s = e.amostra.sensores;
    if (!s) cardSensores.append(el('p', 'sub', 'Sensores indisponíveis (requer o serviço rodando como administrador e o driver PawnIO).'));
    else {
      const dl = el('dl', 'kv');
      const add = (k, v) => { dl.append(el('dt', null, k), el('dd', null, v)); };
      add('CPU (Tctl/Tdie)', formatar(s.cpuTemperaturaC, '°C'));
      s.ccdTemperaturasC.forEach((t, i) => add(`CCD${i + 1}`, formatar(t, '°C')));
      add('Clock médio / efetivo', `${formatar(s.clockMedioMHz, 'MHz')} / ${formatar(s.clockEfetivoMedioMHz, 'MHz')}`);
      add('Potência da CPU', formatar(s.cpuPotenciaW, 'W'));
      s.ventoinhas.forEach(f => add(`Ventoinha ${f.nome.replace('Fan ', '')}`, `${f.valor.toFixed(0)} RPM`));
      s.temperaturasDiscos.forEach(d => add(d.nome, formatar(d.valor, '°C')));
      s.temperaturasPlaca.forEach(t => add(`Placa: ${t.nome}`, formatar(t.valor, '°C')));
      cardSensores.append(dl, el('p', 'sub', 'Os sensores "Placa: Temperature #n" vêm do chip da placa-mãe; o que cada um mede depende do fabricante.'));
    }

    // fontes
    cardFontes.replaceChildren(el('h3', null, 'Fontes de dados'));
    const ul = el('ul', 'fontes');
    for (const f of e.fontes) {
      const li = el('li');
      li.append(el('span', 'ponto ' + (f.ativa ? 'bom' : 'neutro')), el('span', null, f.nome));
      if (f.observacao) li.append(el('span', 'sub', `— ${f.observacao}`));
      ul.append(li);
    }
    cardFontes.append(ul);
    if (!e.admin) cardFontes.append(el('p', 'sub', 'O coletor não está rodando como administrador: temperatura da CPU, DPC por driver e latência por operação de disco ficam indisponíveis.'));

    // consumo
    cardConsumo.replaceChildren(el('h3', null, 'Consumo do próprio monitor'));
    const c = e.consumo;
    const dl = el('dl', 'kv');
    const add = (k, v) => { dl.append(el('dt', null, k), el('dd', null, v)); };
    if (c) {
      add('CPU', `${c.cpuPct.toFixed(2)}%`);
      add('Memória privada', `${c.memoriaPrivadaMB.toFixed(1)} MB`);
      add('Threads', String(c.threads));
      add('Tempo por coleta', `${c.coletaMs.toFixed(1)} ms`);
      add('Ciclos atrasados >2 s', String(c.amostrasAtrasadas));
    }
    add('Banco de dados', bytes(e.banco.tamanhoBytes));
    add('Gravações descartadas', String(e.banco.descartados));
    add('Em execução desde', fmtDataHora(e.iniciadoEm));
    cardConsumo.append(dl);
  }

  const timer = new Periodico(atualizar, 2000);
  return { ativar() { if (!montado) montar(); timer.iniciar(); }, desativar() { timer.parar(); } };
})();

// ------------------------------------------------------------------ Monitoramento (ao vivo)

abas.monitoramento = (() => {
  const raiz = document.getElementById('aba-monitoramento');
  let montado = false;
  let graficos = [];
  let nucleos, subNucleos;
  const DEF = [
    { titulo: 'CPU', u: '%', max: 100, s: [['cpu_util', 'CPU']] , sub: 'como no Gerenciador de Tarefas' },
    { titulo: 'RAM em uso', u: '%', max: 100, s: [['mem_usada_pct', 'RAM']] },
    { titulo: 'Páginas lidas do disco', u: '/s', minMax: 10, s: [['paginas_s', 'páginas/s']], sub: 'alto = falta de RAM ou programas carregando' },
    { titulo: 'Tempo de resposta do disco', u: 'ms', minMax: 5, s: [['disco_lat_max_ms', 'pior disco']], sub: 'média por segundo do pior disco' },
    { titulo: 'Disco: leitura e escrita', u: 'B/s', minMax: 1048576, s: [['disco_leit_bs', 'Leitura'], ['disco_escr_bs', 'Escrita']] },
    { titulo: 'Rede', u: 'B/s', minMax: 102400, s: [['rede_rx_bs', 'Recebido'], ['rede_tx_bs', 'Enviado']] },
    { titulo: 'GPU', u: '%', max: 100, s: [['gpu', 'GPU']] },
    { titulo: 'VRAM em uso', u: '%', max: 100, s: [['vram_pct', 'VRAM']] },
    { titulo: 'Temperaturas', u: '°C', minMax: 100, s: [['cpu_temp', 'CPU'], ['gpu_temp', 'GPU']] },
    { titulo: 'Responsividade do sistema', u: 'ms', minMax: 20, s: [['atraso_max_ms', 'atraso máx.']], sub: 'atraso para acordar uma tarefa de 10 ms' },
    { titulo: 'Drivers: DPC e interrupções', u: 'ms', minMax: 0.5, s: [['dpc_max_ms', 'DPC mais longo'], ['isr_max_ms', 'Interrupção mais longa']] },
    { titulo: 'Clock médio da CPU', u: 'MHz', minMax: 5000, s: [['cpu_clock', 'clock']] },
  ];

  function montar() {
    raiz.append(el('p', 'sub', 'Últimos 2 minutos, atualizado a cada segundo.'));
    const nota = el('div', 'nota-faixas');
    nota.append(document.createTextNode('Faixas:'), el('span', 'faixa sintoma'), document.createTextNode('⛔ sintoma (travou)'), el('span', 'faixa condicao'), document.createTextNode('⚠ condição (recurso sob pressão)'));
    raiz.append(nota);
    const grade = el('div', 'grade-cards');
    const cardNucleos = el('section', 'card');
    cardNucleos.append(el('h3', null, 'Uso por processador lógico'), subNucleos = el('div', 'sub', 'agora'));
    nucleos = el('div', 'nucleos');
    cardNucleos.append(nucleos);
    graficos = DEF.map(d => new Grafico(grade, { titulo: d.titulo, unidade: d.u, max: d.max, minMax: d.minMax, subtitulo: d.sub, series: d.s.map(([chave, nome]) => ({ chave, nome })) }));
    grade.insertBefore(cardNucleos, grade.children[1]);
    raiz.append(grade);
    montado = true;
  }

  async function atualizar() {
    const chaves = DEF.flatMap(d => d.s.map(s => s[0]));
    const [rec, evs] = await Promise.all([api(`/api/recente?segundos=120&m=${chaves.join(',')}`), api(`/api/eventos?de=${Date.now() - 130_000}`)]);
    const eventos = [...evs.eventos, ...evs.emAndamento.map(e => ({ ...e, fim: e.fim ?? Date.now() }))];
    graficos.forEach(g => g.definir(rec.ts, rec.valores, eventos));
    const e = estadoGlobal.estado;
    if (e?.amostra) {
      nucleos.replaceChildren();
      subNucleos.textContent = `agora; ${e.amostra.cpu.usoPorNucleoPct.length} processadores lógicos`;
      e.amostra.cpu.usoPorNucleoPct.forEach((v, i) => {
        const n = el('div', 'nucleo');
        const b = el('div', 'barra'); b.style.height = `${Math.max(1, v)}%`;
        b.title = `CPU ${i}: ${v.toFixed(0)}%`;
        n.append(b, el('span', 'rot', `${v.toFixed(0)}`));
        nucleos.append(n);
      });
    }
  }

  const timer = new Periodico(atualizar, 1000);
  return { ativar() { if (!montado) montar(); timer.iniciar(); }, desativar() { timer.parar(); } };
})();

// ------------------------------------------------------------------ Processos

abas.processos = (() => {
  const raiz = document.getElementById('aba-processos');
  let montado = false, corpo, busca, agrupar, cabecalhos = [];
  let ordem = { k: 'cpuPct', desc: true };
  const COLS = [
    { k: 'nome', t: 'Programa' }, { k: 'tipo', t: 'Tipo' }, { k: 'pid', t: 'PID', num: true },
    { k: 'cpuPct', t: 'CPU', num: true, f: v => `${v.toFixed(1)}%` },
    { k: 'memoriaPrivadaMB', t: 'Memória', num: true, f: v => formatar(v, 'MB') },
    { k: 'leituraEsBs', t: 'E/S leitura', num: true, f: v => formatar(v, 'B/s') },
    { k: 'escritaEsBs', t: 'E/S escrita', num: true, f: v => formatar(v, 'B/s') },
    { k: 'falhasDurasSeg', t: 'Págs. do disco/s', num: true, f: v => v.toFixed(0) },
    { k: 'threads', t: 'Threads', num: true },
  ];

  function montar() {
    const barra = el('div', 'linha');
    busca = el('input'); busca.type = 'search'; busca.placeholder = 'Filtrar por nome…';
    agrupar = el('button', 'botao', 'Agrupar por programa'); agrupar.type = 'button';
    agrupar.addEventListener('click', () => { agrupar.classList.toggle('ativo'); atualizar(); });
    busca.addEventListener('input', () => atualizar());
    barra.append(busca, agrupar, el('span', 'sub', 'Memória = conjunto de trabalho privado (igual à coluna Memória do Gerenciador). E/S inclui disco, rede e dispositivos.'));
    const card = el('div', 'card');
    const rol = el('div', 'rolagem');
    const t = el('table', 'tabela');
    const tr = el('tr');
    for (const c of COLS) {
      const th = el('th', `ordenavel${c.num ? ' num' : ''}`, c.t);
      th.addEventListener('click', () => { ordem = { k: c.k, desc: ordem.k === c.k ? !ordem.desc : c.num ?? false }; atualizar(); });
      cabecalhos.push([th, c]);
      tr.append(th);
    }
    t.append(el('thead')); t.tHead.append(tr);
    corpo = el('tbody'); t.append(corpo);
    rol.append(t); card.append(rol);
    raiz.append(barra, el('div', 'secao'), card);
    montado = true;
  }

  async function atualizar() {
    let lista = await api('/api/processos');
    const filtro = busca.value.trim().toLowerCase();
    if (filtro) lista = lista.filter(p => p.nome.toLowerCase().includes(filtro));
    if (agrupar.classList.contains('ativo')) {
      const g = new Map();
      for (const p of lista) {
        const a = g.get(p.nome) ?? { nome: p.nome, tipo: '', pid: 0, cpuPct: 0, memoriaPrivadaMB: 0, leituraEsBs: 0, escritaEsBs: 0, falhasDurasSeg: 0, threads: 0 };
        a.pid++; a.cpuPct += p.cpuPct; a.memoriaPrivadaMB += p.memoriaPrivadaMB; a.leituraEsBs += p.leituraEsBs; a.escritaEsBs += p.escritaEsBs;
        a.falhasDurasSeg += p.falhasDurasSeg; a.threads += p.threads; a.tipo = `${a.pid} processo(s)`;
        g.set(p.nome, a);
      }
      lista = [...g.values()];
    }
    lista.sort((a, b) => {
      const x = a[ordem.k] ?? '', y = b[ordem.k] ?? '';
      const r = typeof x === 'number' ? x - y : String(x).localeCompare(String(y), 'pt-BR');
      return ordem.desc ? -r : r;
    });
    for (const [th, c] of cabecalhos) {
      th.classList.toggle('ordenado', c.k === ordem.k);
      th.textContent = c.t + (c.k === ordem.k ? (ordem.desc ? ' ↓' : ' ↑') : '');
    }
    const linhas = lista.slice(0, 400).map(p => {
      const tr = el('tr');
      for (const c of COLS) {
        const v = p[c.k];
        const td = el('td', c.num ? 'num' : c.k === 'tipo' ? 'tipo' : null,
          v === null || v === undefined ? '' : c.f ? c.f(v) : (c.k === 'pid' && agrupar.classList.contains('ativo') ? '' : String(v)));
        tr.append(td);
      }
      return tr;
    });
    corpo.replaceChildren(...linhas);
  }

  const timer = new Periodico(atualizar, 2000);
  return { ativar() { if (!montado) montar(); timer.iniciar(); }, desativar() { timer.parar(); } };
})();

// ------------------------------------------------------------------ Diagnósticos

abas.diagnosticos = (() => {
  const raiz = document.getElementById('aba-diagnosticos');
  let montado = false, lista, detalhe, periodo = 7, incluirCondicoes = false, selecionado = null;

  function montar() {
    const barra = el('div', 'linha');
    for (const [d, rot] of [[1, '24 h'], [7, '7 dias'], [30, '30 dias'], [3650, 'tudo']]) {
      const b = el('button', 'botao' + (d === periodo ? ' ativo' : ''), rot); b.type = 'button'; b.dataset.periodo = d;
      b.addEventListener('click', () => { periodo = d; barra.querySelectorAll('[data-periodo]').forEach(x => x.classList.toggle('ativo', +x.dataset.periodo === d)); carregarLista(); });
      barra.append(b);
    }
    const cond = el('button', 'botao', 'Incluir condições'); cond.type = 'button';
    cond.addEventListener('click', () => { incluirCondicoes = !incluirCondicoes; cond.classList.toggle('ativo', incluirCondicoes); carregarLista(); });
    barra.append(cond);
    const grade = el('div', 'duas-colunas');
    lista = el('div', 'lista-eventos');
    detalhe = el('div', 'card');
    detalhe.append(el('div', 'vazio', 'Selecione um evento para ver o diagnóstico.'));
    grade.append(lista, detalhe);
    raiz.append(barra, el('div', 'secao'), grade);
    montado = true;
  }

  async function carregarLista() {
    const r = await api(`/api/eventos?de=${Date.now() - periodo * 86400_000}${incluirCondicoes ? '' : '&categoria=Sintoma'}`);
    lista.replaceChildren();
    if (!r.eventos.length) { lista.append(el('div', 'card vazio', `Nenhum evento no período. Engasgos detectados ou marcados com ${estadoGlobal.estado?.configuracao?.atalho ?? 'o atalho do agente'} aparecem aqui.`)); return; }
    for (const e of r.eventos) {
      const b = el('button', 'evento' + (e.id === selecionado ? ' selecionado' : '')); b.type = 'button';
      b.append(el('span', 'icone', ICONE[e.categoria]));
      const t = el('span'); t.append(el('strong', null, e.titulo));
      if (e.nivelConfianca && e.nivelConfianca !== '—') t.append(document.createTextNode('  '), selo(e.nivelConfianca));
      b.append(t, el('span', 'quando', `${fmtDataHora(e.inicio)}${e.fim && e.fim > e.inicio ? ' · ' + duracao(e.inicio, e.fim) : ''}`));
      b.append(el('span', 'resumo', e.resumo ?? e.descricao));
      b.addEventListener('click', () => abrir(e.id));
      lista.append(b);
    }
  }

  function selo(nivel) {
    const s = el('span', 'selo');
    s.append(el('span', 'ponto ' + (nivel === 'Alta' ? 'critico' : nivel === 'Média' ? 'serio' : 'neutro')), document.createTextNode(`confiança ${nivel.toLowerCase()}`));
    return s;
  }

  async function abrir(id) {
    selecionado = id;
    lista.querySelectorAll('.evento').forEach(b => b.classList.remove('selecionado'));
    const r = await api(`/api/eventos/${id}`);
    const e = r.evento, d = r.diagnostico;
    detalhe.replaceChildren();
    const cab = el('div', 'linha');
    cab.append(el('h2', null, `${ICONE[e.categoria]} ${e.titulo}`));
    detalhe.append(cab, el('p', 'sub', `${fmtDataHora(e.inicio)}${e.fim && e.fim > e.inicio ? ' até ' + fmtHora(e.fim) + ' (' + duracao(e.inicio, e.fim) + ')' : ''}`));
    detalhe.append(el('p', null, `O que aconteceu: ${e.descricao}.`));

    if (!d) {
      detalhe.append(el('p', 'sub', e.categoria === 'Condicao'
        ? 'Esta é uma condição (recurso sob pressão), não um sintoma. Ela é usada como evidência no diagnóstico dos sintomas próximos.'
        : 'Diagnóstico indisponível para este evento.'));
      const b = el('button', 'botao', 'Ver esse horário no Histórico'); b.type = 'button';
      b.addEventListener('click', () => mostrarAba('historico', `momento:${e.inicio}`));
      detalhe.append(b);
      return;
    }

    detalhe.append(el('div', 'aviso-correlacao', '⚠ As causas abaixo são hipóteses por correlação: o recurso estava anormal no mesmo momento do sintoma. Isso não prova que ele causou o problema.'));
    detalhe.append(el('p', null, d.resumo));

    detalhe.append(el('h3', 'secao', 'Possíveis causas'));
    for (const h of d.hipoteses) {
      const box = el('div', 'hipotese');
      const t = el('h4', null, h.titulo);
      if (h.codigo !== 'nenhuma') {
        const m = el('span', 'medidor'); const f = el('span'); f.style.width = `${h.confianca}%`; m.append(f);
        t.append(m, el('span', 'sub', `confiança ${h.nivelConfianca.toLowerCase()} (${h.confianca}/100)`));
      }
      box.append(t, el('p', null, h.explicacao));
      if (h.evidencias.length) { const ul = el('ul', 'evidencias'); h.evidencias.forEach(x => ul.append(el('li', null, x))); box.append(el('div', 'sub', 'Evidências medidas:'), ul); }
      if (h.processos.length) { const ul = el('ul', 'evidencias'); h.processos.forEach(p => ul.append(el('li', null, `${p.nome}${p.tipo ? ' (' + p.tipo + ')' : ''} · PID ${p.pid}: ${p.motivo}`))); box.append(el('div', 'sub', 'Processos envolvidos:'), ul); }
      box.append(el('div', 'investigar', `Como investigar: ${h.comoInvestigar}`));
      detalhe.append(box);
    }

    if (d.processosDestaque.length) {
      detalhe.append(el('h3', 'secao', 'Processos que mais mudaram'));
      const ul = el('ul', 'evidencias');
      d.processosDestaque.forEach(p => ul.append(el('li', null, `${p.nome}${p.tipo ? ' (' + p.tipo + ')' : ''} · PID ${p.pid}: ${p.motivo}`)));
      detalhe.append(ul);
    }

    detalhe.append(el('h3', 'secao', 'Recursos: antes × durante × depois'));
    const t = el('table', 'tabela');
    const tr = el('tr'); ['Métrica', 'Normal', 'Antes', 'Durante (pior)', 'Depois'].forEach((x, i) => tr.append(el('th', i ? 'num' : null, x)));
    t.append(el('thead')); t.tHead.append(tr);
    const tb = el('tbody');
    for (const l of d.comparacao) {
      if (l.durante === null && l.antes === null) continue;
      const r2 = el('tr');
      r2.append(el('td', null, l.metrica), ...[l.normal, l.antes, l.durante, l.depois].map(v => el('td', 'num', formatar(v, l.unidade))));
      tb.append(r2);
    }
    t.append(tb); detalhe.append(t);
    detalhe.append(el('p', 'sub', '"Normal" = mediana da última hora sem eventos (vazio se o monitor tinha pouco histórico). "Antes" = média de ~55 s a 5 s antes; "Depois" = média de 5 s a 30 s depois.'));

    if (r.janela?.length > 1) {
      detalhe.append(el('h3', 'secao', 'Janela do evento'));
      const ts = r.janela.map(j => j.ts);
      const valores = {};
      for (const k of ['cpu', 'mem_usada_pct', 'disco_lat_max_ms', 'atraso_max_ms']) valores[k] = r.janela.map(j => j.m[k]);
      const ev = [{ inicio: e.inicio, fim: e.fim ?? e.inicio, categoria: e.categoria, titulo: e.titulo }];
      const grade = el('div', 'grade-cards');
      [['cpu', 'CPU', '%', 100], ['mem_usada_pct', 'RAM em uso', '%', 100], ['disco_lat_max_ms', 'Tempo de resposta do disco', 'ms'], ['atraso_max_ms', 'Atraso do sistema', 'ms']]
        .forEach(([k, tit, u, max]) => new Grafico(grade, { titulo: tit, unidade: u, max, minMax: u === 'ms' ? 5 : undefined, altura: 110, series: [{ chave: k, nome: tit }] }).definir(ts, valores, ev));
      detalhe.append(grade);
    }

    if (d.condicoesSimultaneas.length) {
      detalhe.append(el('h3', 'secao', 'Condições detectadas no mesmo período'));
      const ul = el('ul', 'evidencias'); d.condicoesSimultaneas.forEach(x => ul.append(el('li', null, x))); detalhe.append(ul);
    }
    if (d.limitacoes.length) {
      detalhe.append(el('h3', 'secao', 'Limitações desta análise'));
      const ul = el('ul', 'limitacoes'); d.limitacoes.forEach(x => ul.append(el('li', null, x))); detalhe.append(ul);
    }
    carregarLista();
  }

  const timer = new Periodico(carregarLista, 15000);
  return {
    ativar(param) { if (!montado) montar(); timer.iniciar(); if (param) abrir(+param); },
    desativar() { timer.parar(); },
  };
})();

// ------------------------------------------------------------------ Histórico

abas.historico = (() => {
  const raiz = document.getElementById('aba-historico');
  let montado = false, faixa = 3600_000, area, linhaTempo, eixo, painelMomento, entradaHora;
  const ESCOLHAS = [
    ['cpu', 'CPU', '%', 100], ['mem_usada_pct', 'RAM em uso', '%', 100], ['disco_lat_max_ms', 'Tempo de resposta do disco', 'ms'],
    ['atraso_max_ms', 'Atraso do sistema', 'ms'], ['gpu', 'GPU', '%', 100], ['vram_pct', 'VRAM', '%', 100], ['cpu_temp', 'Temperatura da CPU', '°C'],
    ['gpu_temp', 'Temperatura da GPU', '°C'], ['paginas_s', 'Páginas lidas do disco', '/s'], ['dpc_max_ms', 'DPC mais longo', 'ms'],
    ['rede_rx_bs', 'Rede: recebido', 'B/s'], ['disco_escr_bs', 'Disco: escrita', 'B/s'], ['cpu_clock', 'Clock da CPU', 'MHz'], ['cpu_pot', 'Potência da CPU', 'W'],
  ];
  const ativos = new Set(['cpu', 'mem_usada_pct', 'disco_lat_max_ms', 'atraso_max_ms', 'cpu_temp', 'gpu']);

  function montar() {
    const barra = el('div', 'linha');
    for (const [ms, rot] of [[3600_000, '1 h'], [6 * 3600_000, '6 h'], [86400_000, '24 h'], [7 * 86400_000, '7 dias'], [30 * 86400_000, '30 dias']]) {
      const b = el('button', 'botao' + (ms === faixa ? ' ativo' : ''), rot); b.type = 'button'; b.dataset.faixa = ms;
      b.addEventListener('click', () => { faixa = ms; barra.querySelectorAll('[data-faixa]').forEach(x => x.classList.toggle('ativo', +x.dataset.faixa === ms)); carregar(); });
      barra.append(b);
    }
    entradaHora = el('input'); entradaHora.type = 'datetime-local'; entradaHora.step = 1;
    const ir = el('button', 'botao', 'Analisar horário'); ir.type = 'button';
    ir.addEventListener('click', () => { if (entradaHora.value) momento(new Date(entradaHora.value).getTime()); });
    barra.append(el('span', 'sub', '  O que aconteceu às'), entradaHora, ir);

    const chips = el('div', 'linha secao');
    chips.append(el('span', 'sub', 'Métricas:'));
    for (const [k, nome] of ESCOLHAS) {
      const c = el('button', 'botao' + (ativos.has(k) ? ' ativo' : ''), nome); c.type = 'button';
      c.addEventListener('click', () => { ativos.has(k) ? ativos.delete(k) : ativos.add(k); c.classList.toggle('ativo', ativos.has(k)); carregar(); });
      chips.append(c);
    }

    const cardTempo = el('div', 'card');
    cardTempo.append(el('h3', null, 'Linha do tempo de eventos'));
    linhaTempo = el('div', 'linha-tempo');
    eixo = el('div', 'eixo-tempo');
    const nota = el('div', 'nota-faixas');
    nota.append(el('span', 'faixa sintoma'), document.createTextNode('⛔ sintomas (raia de cima)'), el('span', 'faixa condicao'), document.createTextNode('⚠ condições (raia de baixo) · clique para analisar'));
    cardTempo.append(linhaTempo, eixo, nota);

    painelMomento = el('div', 'card oculto');
    area = el('div', 'grade-cards');
    raiz.append(barra, chips, cardTempo, el('div', 'secao'), painelMomento, el('div', 'secao'), area,
      el('p', 'sub', 'Cada ponto mostra o pior valor (máximo) do intervalo, para não esconder picos. Até 6 h: amostras de 1 s; acima disso: resumos por minuto.'));
    montado = true;
  }

  async function carregar() {
    const ate = Date.now(), de = ate - faixa;
    const chaves = ESCOLHAS.filter(e => ativos.has(e[0]));
    const [serie, evs] = await Promise.all([
      chaves.length ? api(`/api/serie?de=${de}&ate=${ate}&pontos=500&m=${chaves.map(c => c[0]).join(',')}`) : Promise.resolve({ ts: [], valores: {} }),
      api(`/api/eventos?de=${de}&ate=${ate}`),
    ]);
    area.style.opacity = '1';
    area.replaceChildren();
    for (const [k, nome, u, max] of chaves)
      new Grafico(area, { titulo: nome, unidade: u, max, minMax: u === 'ms' ? 5 : undefined, altura: 130, series: [{ chave: k, nome }] }).definir(serie.ts, serie.valores, evs.eventos);

    // linha do tempo
    linhaTempo.replaceChildren();
    for (const e of evs.eventos) {
      const b = el('button', 'marca-evento ' + (e.categoria === 'Sintoma' ? 'sintoma' : 'condicao')); b.type = 'button';
      const esq = (e.inicio - de) / faixa * 100, larg = Math.max(((e.fim ?? e.inicio) - e.inicio) / faixa * 100, 0.3);
      b.style.left = `${Math.max(0, esq)}%`; b.style.width = `${larg}%`;
      b.title = `${ICONE[e.categoria]} ${e.titulo} · ${fmtDataHora(e.inicio)}\n${e.resumo ?? e.descricao}`;
      b.setAttribute('aria-label', b.title);
      b.addEventListener('click', () => e.categoria === 'Sintoma' ? mostrarAba('diagnosticos', e.id) : momento(e.inicio));
      linhaTempo.append(b);
    }
    eixo.replaceChildren(...[0, 0.25, 0.5, 0.75, 1].map(f => el('span', null, faixa > 86400_000 ? fmtDataHora(de + faixa * f).slice(0, 11) : fmtHora(de + faixa * f))));
  }

  async function momento(ts) {
    const r = await api(`/api/momento?ts=${Math.round(ts)}`);
    painelMomento.classList.remove('oculto');
    painelMomento.replaceChildren(el('h3', null, `O que acontecia em ${fmtDataHora(ts)}`));
    if (r.ts === null) {
      painelMomento.append(el('p', 'sub', 'Sem amostra detalhada nesse horário (fora dos 7 dias de retenção detalhada, ou o monitor não estava rodando).'));
      return;
    }
    const grade = el('div', 'duas-colunas');
    const dl = el('dl', 'kv');
    const add = (k, v) => dl.append(el('dt', null, k), el('dd', null, v));
    const m = r.metricas;
    add('CPU', formatar(m.cpu, '%')); add('RAM em uso', formatar(m.mem_usada_pct, '%')); add('Páginas lidas do disco', formatar(m.paginas_s, '/s'));
    add('Tempo de resposta do disco', formatar(m.disco_lat_max_ms, 'ms')); add('GPU / VRAM', `${formatar(m.gpu, '%')} / ${formatar(m.vram_pct, '%')}`);
    add('Temperatura CPU / GPU', `${formatar(m.cpu_temp, '°C')} / ${formatar(m.gpu_temp, '°C')}`);
    add('Atraso do sistema', formatar(m.atraso_max_ms, 'ms')); add('DPC mais longo', `${formatar(m.dpc_max_ms, 'ms')}${r.detalhe?.dpcDriver ? ' (' + r.detalhe.dpcDriver + ')' : ''}`);
    const esq = el('div'); esq.append(el('div', 'sub', `amostra de ${fmtHora(r.ts)}`), dl);
    if (r.eventos.length) {
      esq.append(el('h3', 'secao', 'Eventos próximos (±2 min)'));
      const ul = el('ul', 'evidencias');
      r.eventos.forEach(e => ul.append(el('li', null, `${ICONE[e.categoria]} ${e.titulo} · ${fmtHora(e.inicio)} · ${e.descricao}`)));
      esq.append(ul);
    }
    const dir = el('div');
    dir.append(el('div', 'sub', r.tsProcessos ? `processos registrados às ${fmtHora(r.tsProcessos)} (média de 5 s)` : 'sem registro de processos próximo'));
    const t = el('table', 'tabela');
    const tr = el('tr'); ['Programa', 'CPU', 'Memória', 'E/S'].forEach((x, i) => tr.append(el('th', i ? 'num' : null, x)));
    t.append(el('thead')); t.tHead.append(tr);
    const tb = el('tbody');
    r.processos.slice(0, 15).forEach(p => {
      const l = el('tr');
      l.append(el('td', null, p.nome + (p.tipo ? ` (${p.tipo})` : '')), el('td', 'num', `${p.cpu.toFixed(1)}%`), el('td', 'num', formatar(p.mem, 'MB')), el('td', 'num', formatar(p.esL + p.esE, 'B/s')));
      tb.append(l);
    });
    t.append(tb); dir.append(t);
    grade.append(esq, dir);
    painelMomento.append(grade);
    painelMomento.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  return {
    ativar(param) {
      if (!montado) montar();
      carregar();
      if (param?.startsWith?.('momento:')) momento(+param.slice(8));
    },
    desativar() {},
  };
})();

// ------------------------------------------------------------------ início

status.iniciar();
const [aba, param] = location.hash.slice(1).split('/');
mostrarAba(abas[aba] ? aba : 'dashboard', param);
