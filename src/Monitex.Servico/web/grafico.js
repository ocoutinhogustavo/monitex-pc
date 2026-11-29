// Gráfico de linha em canvas: 1 eixo Y, série(s) da mesma unidade, crosshair + tooltip,
// faixas de eventos e alternância para tabela. Sem dependências.

const COR = {
  superficie: '#191919', grade: '#303030', eixo: '#474747', texto: '#efefef', texto2: '#9c9c9c',
  sintoma: '#dc3c3d', condicao: '#fbb315',
};
export const SERIES = ['#338ced', '#e76624']; // validado (modo escuro, superfície #191919)

export function el(tag, cls, texto) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (texto !== undefined && texto !== null) e.textContent = texto;
  return e;
}

export function formatar(v, unidade) {
  if (v === null || v === undefined || Number.isNaN(v)) return '—';
  switch (unidade) {
    case '%': return `${v >= 10 ? v.toFixed(0) : v.toFixed(1)}%`;
    case 'B/s': return bytes(v) + '/s';
    case 'B': return bytes(v);
    case 'MB': return v >= 1024 ? `${(v / 1024).toFixed(1)} GB` : `${v.toFixed(0)} MB`;
    case 'ms': return v >= 100 ? `${v.toFixed(0)} ms` : `${v.toFixed(v >= 10 ? 1 : 2)} ms`;
    case '°C': return `${v.toFixed(0)} °C`;
    case 'MHz': return `${v.toFixed(0)} MHz`;
    case 'W': return `${v.toFixed(1)} W`;
    case '/s': return `${compacto(v)}/s`;
    default: return compacto(v);
  }
}
export function bytes(v) {
  if (v >= 1073741824) return `${(v / 1073741824).toFixed(1)} GB`;
  if (v >= 1048576) return `${(v / 1048576).toFixed(1)} MB`;
  if (v >= 1024) return `${(v / 1024).toFixed(0)} KB`;
  return `${v.toFixed(0)} B`;
}
function compacto(v) {
  if (Math.abs(v) >= 1e6) return `${(v / 1e6).toFixed(1)}M`;
  if (Math.abs(v) >= 1e4) return `${(v / 1e3).toFixed(0)}K`;
  return v >= 10 ? v.toFixed(0) : v.toFixed(1);
}

function hora(ts, comData) {
  const d = new Date(ts);
  const hh = String(d.getHours()).padStart(2, '0'), mm = String(d.getMinutes()).padStart(2, '0'), ss = String(d.getSeconds()).padStart(2, '0');
  return comData ? `${String(d.getDate()).padStart(2, '0')}/${String(d.getMonth() + 1).padStart(2, '0')} ${hh}:${mm}` : `${hh}:${mm}:${ss}`;
}

function passoBonito(max, n) {
  const bruto = max / n, p = Math.pow(10, Math.floor(Math.log10(bruto)));
  const r = bruto / p;
  return (r <= 1 ? 1 : r <= 2 ? 2 : r <= 2.5 ? 2.5 : r <= 5 ? 5 : 10) * p;
}

export class Grafico {
  /**
   * @param {HTMLElement} pai
   * @param {{titulo:string, unidade:string, series:{chave:string,nome:string}[], max?:number, minMax?:number, altura?:number, subtitulo?:string}} cfg
   */
  constructor(pai, cfg) {
    this.cfg = { altura: 150, ...cfg };
    this.ts = []; this.valores = {}; this.eventos = [];
    this.indice = null;

    this.card = el('section', 'card grafico');
    const cab = el('header', 'grafico-cab');
    const tit = el('div');
    tit.append(el('h3', null, cfg.titulo));
    this.sub = el('div', 'sub', cfg.subtitulo || '');
    tit.append(this.sub);
    this.atual = el('div', 'valor-atual');
    const botao = el('button', 'botao-leve', 'Tabela');
    botao.type = 'button';
    botao.addEventListener('click', () => this.alternarTabela(botao));
    cab.append(tit, this.atual, botao);
    this.card.append(cab);

    if (cfg.series.length > 1) {
      const leg = el('div', 'legenda');
      cfg.series.forEach((s, i) => {
        const item = el('span', 'item');
        const chave = el('span', 'chave-linha'); chave.style.background = SERIES[i];
        item.append(chave, document.createTextNode(s.nome));
        leg.append(item);
      });
      this.card.append(leg);
    }

    this.area = el('div', 'grafico-area');
    this.area.style.height = `${this.cfg.altura}px`;
    this.canvas = el('canvas');
    this.canvas.tabIndex = 0;
    this.canvas.setAttribute('role', 'img');
    this.canvas.setAttribute('aria-label', cfg.titulo);
    this.dica = el('div', 'dica');
    this.area.append(this.canvas, this.dica);
    this.tabela = el('div', 'tabela-grafico oculto');
    this.card.append(this.area, this.tabela);
    pai.append(this.card);

    this.canvas.addEventListener('pointermove', e => this.mover(e.offsetX));
    this.canvas.addEventListener('pointerleave', () => { this.indice = null; this.dica.classList.remove('visivel'); this.desenhar(); });
    this.canvas.addEventListener('keydown', e => {
      if (!this.ts.length) return;
      if (e.key === 'ArrowLeft') this.indice = Math.max(0, (this.indice ?? this.ts.length) - 1);
      else if (e.key === 'ArrowRight') this.indice = Math.min(this.ts.length - 1, (this.indice ?? -1) + 1);
      else return;
      e.preventDefault(); this.desenhar(); this.mostrarDica();
    });
    new ResizeObserver(() => this.desenhar()).observe(this.area);
  }

  definir(ts, valores, eventos = []) {
    this.ts = ts; this.valores = valores; this.eventos = eventos;
    const s0 = this.cfg.series[0];
    const serie = valores[s0.chave] || [];
    let ultimo = null;
    for (let i = serie.length - 1; i >= 0; i--) if (serie[i] !== null && serie[i] !== undefined) { ultimo = serie[i]; break; }
    this.atual.textContent = this.cfg.series.length === 1 ? formatar(ultimo, this.cfg.unidade) : '';
    this.desenhar();
    if (!this.tabela.classList.contains('oculto')) this.montarTabela();
  }

  geometria() {
    const w = this.area.clientWidth, h = this.area.clientHeight;
    return { w, h, dir: 12, topo: 8, base: 22 };
  }

  escalaY() {
    // max fixo (ex.: 100 para %) quando definido; senão o maior valor, com piso minMax.
    let dados = 0;
    for (const s of this.cfg.series) for (const v of this.valores[s.chave] || []) if (v !== null && v > dados) dados = v;
    let max = this.cfg.max !== undefined ? Math.max(this.cfg.max, dados) : Math.max(dados, this.cfg.minMax ?? 0);
    if (max <= 0) max = 1;
    // Bytes: passos "redondos" na unidade exibida (KB/MB/GB), não em bytes decimais.
    const div = this.cfg.unidade === 'B/s' || this.cfg.unidade === 'B' ? (max >= 1073741824 ? 1073741824 : max >= 1048576 ? 1048576 : 1024) : 1;
    const passo = passoBonito(max / div, 4) * div;
    return { max: Math.ceil(max / passo) * passo, passo };
  }

  desenhar() {
    const { w, h, dir, topo, base } = this.geometria();
    if (w <= 0) return;
    const dpr = window.devicePixelRatio || 1;
    this.canvas.width = Math.round(w * dpr); this.canvas.height = Math.round(h * dpr);
    this.canvas.style.width = `${w}px`; this.canvas.style.height = `${h}px`;
    const g = this.canvas.getContext('2d');
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, w, h);
    g.font = '11px system-ui, "Segoe UI", sans-serif';
    // Margem esquerda = rótulo mais largo do eixo Y + folga (rótulo nunca cortado).
    const escala = this.escalaY();
    let esq = 30;
    for (let v = 0; v <= escala.max + 1e-9; v += escala.passo) esq = Math.max(esq, g.measureText(formatar(v, this.cfg.unidade)).width + 12);
    esq = Math.ceil(esq);
    const pw = w - esq - dir, ph = h - topo - base;
    const n = this.ts.length;

    if (n < 2) {
      g.fillStyle = COR.texto2; g.textAlign = 'center';
      g.fillText(n === 0 ? 'sem dados no período' : 'aguardando mais amostras…', w / 2, h / 2);
      return;
    }
    const t0 = this.ts[0], t1 = this.ts[n - 1], span = Math.max(t1 - t0, 1);
    const x = t => esq + (t - t0) / span * pw;
    const { max, passo } = escala;
    const y = v => topo + ph - v / max * ph;
    this.x = x; this.esq = esq; this.pw = pw;

    // faixas de eventos (status: vermelho = sintoma, amarelo = condição)
    for (const e of this.eventos) {
      const a = Math.max(e.inicio, t0), b = Math.min(e.fim ?? t1, t1);
      if (b < t0 || a > t1) continue;
      g.fillStyle = e.categoria === 'Sintoma' ? 'rgba(220,60,61,0.22)' : 'rgba(251,179,21,0.12)';
      const xa = x(a), xb = Math.max(x(b), xa + 2);
      g.fillRect(xa, topo, xb - xa, ph);
    }

    // grade e eixo Y
    g.strokeStyle = COR.grade; g.lineWidth = 1; g.fillStyle = COR.texto2; g.textAlign = 'right'; g.textBaseline = 'middle';
    for (let v = 0; v <= max + 1e-9; v += passo) {
      const yy = Math.round(y(v)) + 0.5;
      g.beginPath(); g.moveTo(esq, yy); g.lineTo(w - dir, yy); g.stroke();
      g.fillText(formatar(v, this.cfg.unidade), esq - 6, yy);
    }
    g.strokeStyle = COR.eixo;
    g.beginPath(); g.moveTo(esq, Math.round(y(0)) + 0.5); g.lineTo(w - dir, Math.round(y(0)) + 0.5); g.stroke();

    // eixo X
    const comData = span > 20 * 3600_000;
    g.textAlign = 'center'; g.textBaseline = 'top'; g.fillStyle = COR.texto2;
    const marcas = Math.max(2, Math.floor(pw / 110));
    for (let i = 0; i <= marcas; i++) {
      const t = t0 + span * i / marcas;
      g.textAlign = i === 0 ? 'left' : i === marcas ? 'right' : 'center';
      g.fillText(hora(t, comData), x(t), h - base + 6);
    }

    // séries: área (lavagem 10%) + linha 2px; nulls quebram a linha
    this.cfg.series.forEach((s, i) => {
      const vs = this.valores[s.chave] || [];
      const cor = SERIES[i];
      const trechos = [];
      let atual = [];
      for (let k = 0; k < n; k++) {
        const v = vs[k];
        if (v === null || v === undefined) { if (atual.length) trechos.push(atual); atual = []; }
        else atual.push([x(this.ts[k]), y(Math.min(v, max))]);
      }
      if (atual.length) trechos.push(atual);
      for (const tr of trechos) {
        if (this.cfg.series.length === 1 && tr.length > 1) {
          g.beginPath(); g.moveTo(tr[0][0], y(0));
          for (const [px, py] of tr) g.lineTo(px, py);
          g.lineTo(tr[tr.length - 1][0], y(0)); g.closePath();
          g.globalAlpha = 0.10; g.fillStyle = cor; g.fill(); g.globalAlpha = 1;
        }
        g.beginPath(); g.lineJoin = 'round'; g.lineCap = 'round'; g.lineWidth = 2; g.strokeStyle = cor;
        tr.forEach(([px, py], j) => j ? g.lineTo(px, py) : g.moveTo(px, py));
        if (tr.length === 1) { g.arc(tr[0][0], tr[0][1], 1, 0, Math.PI * 2); }
        g.stroke();
      }
    });

    // crosshair
    if (this.indice !== null && this.indice < n) {
      const cx = Math.round(x(this.ts[this.indice])) + 0.5;
      g.strokeStyle = COR.texto2; g.lineWidth = 1;
      g.beginPath(); g.moveTo(cx, topo); g.lineTo(cx, topo + ph); g.stroke();
      this.cfg.series.forEach((s, i) => {
        const v = (this.valores[s.chave] || [])[this.indice];
        if (v === null || v === undefined) return;
        g.beginPath(); g.arc(cx, y(Math.min(v, max)), 6, 0, Math.PI * 2); g.fillStyle = COR.superficie; g.fill();
        g.beginPath(); g.arc(cx, y(Math.min(v, max)), 4, 0, Math.PI * 2); g.fillStyle = SERIES[i]; g.fill();
      });
    }
  }

  mover(px) {
    if (this.ts.length < 2 || !this.x) return;
    const t0 = this.ts[0], span = this.ts[this.ts.length - 1] - t0;
    const alvo = t0 + (px - this.esq) / this.pw * span;
    let lo = 0, hi = this.ts.length - 1;
    while (hi - lo > 1) { const m = (lo + hi) >> 1; if (this.ts[m] < alvo) lo = m; else hi = m; }
    this.indice = Math.abs(this.ts[lo] - alvo) <= Math.abs(this.ts[hi] - alvo) ? lo : hi;
    this.desenhar(); this.mostrarDica();
  }

  mostrarDica() {
    const i = this.indice;
    if (i === null) return;
    const t = this.ts[i];
    this.dica.replaceChildren();
    this.dica.append(el('div', 'dica-hora', hora(t, this.ts[this.ts.length - 1] - this.ts[0] > 20 * 3600_000) ));
    this.cfg.series.forEach((s, k) => {
      const linha = el('div', 'dica-linha');
      const chave = el('span', 'chave-linha'); chave.style.background = SERIES[k];
      linha.append(chave, el('strong', null, formatar((this.valores[s.chave] || [])[i], this.cfg.unidade)), el('span', 'sub', s.nome));
      this.dica.append(linha);
    });
    for (const e of this.eventos) {
      if (t >= e.inicio - 1000 && t <= (e.fim ?? e.inicio) + 1000) {
        this.dica.append(el('div', 'dica-evento ' + (e.categoria === 'Sintoma' ? 'sintoma' : 'condicao'),
          `${e.categoria === 'Sintoma' ? '⛔ Sintoma' : '⚠ Condição'}: ${e.titulo}`));
      }
    }
    const xx = this.x(t);
    const larg = this.area.clientWidth;
    this.dica.style.left = `${Math.min(Math.max(xx + 12, 0), larg - 190)}px`;
    this.dica.classList.add('visivel');
  }

  alternarTabela(botao) {
    const oculto = this.tabela.classList.toggle('oculto');
    botao.textContent = oculto ? 'Tabela' : 'Gráfico';
    this.area.classList.toggle('oculto', !oculto);
    if (!oculto) this.montarTabela();
  }

  montarTabela() {
    const t = el('table', 'tabela');
    const cab = el('tr');
    cab.append(el('th', null, 'Horário'));
    this.cfg.series.forEach(s => cab.append(el('th', 'num', s.nome)));
    t.append(el('thead')); t.tHead.append(cab);
    const corpo = el('tbody');
    const comData = this.ts.length > 1 && this.ts[this.ts.length - 1] - this.ts[0] > 20 * 3600_000;
    for (let i = this.ts.length - 1; i >= 0; i--) {
      const tr = el('tr');
      tr.append(el('td', null, hora(this.ts[i], comData)));
      this.cfg.series.forEach(s => tr.append(el('td', 'num', formatar((this.valores[s.chave] || [])[i], this.cfg.unidade))));
      corpo.append(tr);
    }
    t.append(corpo);
    this.tabela.replaceChildren(t);
  }
}
