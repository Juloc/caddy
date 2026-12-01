// <b-chart>: what a chart does with script (CODE-06). The picture is already drawn by the server; this adds the dashed cursor and the dark tip with every value of a place, that follow the pointer
// (a mouse), a tap and the arrow keys (Home, End, Escape). The values are read from the hidden table the server wrote (already formatted, in the language of the page), so no number is computed here.
import { h } from './dom.js';

class BChart extends HTMLElement {
  #plot = null;
  #rows = [];
  #head = [];
  #cursor = null;
  #tip = null;
  #at = -1;
  #outside = (e) => { if (this.#plot && !this.#plot.contains(e.target)) this.#hide(); };

  connectedCallback() {
    this.#plot = this.querySelector('.ch-plot');
    const table = this.querySelector('table.ch-data');
    if (!this.#plot || !table) return;
    this.#head = [...table.tHead.rows[0].cells].slice(1).map((c) => ({ label: c.textContent, s: c.dataset.s ?? null, total: c.hasAttribute('data-total') }));
    this.#rows = [...table.tBodies[0].rows].map((r) => ({ title: r.cells[0].dataset.title || r.cells[0].textContent, values: [...r.cells].slice(1).map((c) => c.textContent) }));
    if (!this.#rows.length) return;
    this.#cursor = h('div', { class: 'ch-cursor', hidden: true });
    this.#tip = h('div', { class: 'ch-tip', hidden: true, role: 'status' });
    this.#plot.append(this.#cursor, this.#tip);
    this.#plot.setAttribute('tabindex', '0');                                   // only a plot that can show its tip is a stop of the keyboard
    this.#plot.addEventListener('pointermove', (e) => this.#show(this.#indexAt(e)));
    this.#plot.addEventListener('pointerdown', (e) => this.#show(this.#indexAt(e)));
    this.#plot.addEventListener('pointerleave', (e) => { if (e.pointerType === 'mouse') this.#hide(); });
    this.#plot.addEventListener('keydown', (e) => this.#key(e));
    this.#plot.addEventListener('blur', () => this.#hide());
    document.addEventListener('pointerdown', this.#outside);                    // a tap elsewhere closes the box
  }

  disconnectedCallback() {
    document.removeEventListener('pointerdown', this.#outside);
    if (this.#cursor) { this.#cursor.remove(); this.#tip.remove(); this.#cursor = this.#tip = null; }
  }

  #indexAt(e) {
    const r = this.#plot.getBoundingClientRect();
    return Math.round(((e.clientX - r.left) / r.width) * (this.#rows.length - 1));
  }

  #key(e) {
    const last = this.#rows.length - 1;
    if (e.key === 'Escape') { this.#hide(); return; }
    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) return;
    e.preventDefault();
    this.#show(e.key === 'Home' ? 0 : e.key === 'End' ? last : (this.#at < 0 ? last : this.#at) + (e.key === 'ArrowRight' ? 1 : -1));
  }

  #show(i) {
    const last = this.#rows.length - 1;
    this.#at = Math.max(0, Math.min(last, i));
    const row = this.#rows[this.#at];
    const pct = last === 0 ? 50 : (this.#at / last) * 100;
    this.#cursor.hidden = false;
    this.#cursor.style.left = pct + '%';
    const lines = [];
    let total = null;
    for (let k = this.#head.length - 1; k >= 0; k--) {                          // the top layer first, as it stands on the picture; the total goes last
      const column = this.#head[k];
      if (column.total) { total = h('div', { class: 'ch-tip-row total' }, h('span', { text: column.label }), h('span', { text: row.values[k] })); continue; }
      lines.push(h('div', { class: 'ch-tip-row' }, h('i', { class: 'ch-swatch ch-s' + column.s }), h('span', { text: column.label }), h('span', { text: row.values[k] })));
    }
    if (total) lines.push(total);
    this.#tip.replaceChildren(h('b', { text: row.title }), ...lines);
    this.#tip.hidden = false;
    this.#tip.style.left = pct > 55 ? 'auto' : `calc(${pct}% + 14px)`;
    this.#tip.style.right = pct > 55 ? `calc(${100 - pct}% + 14px)` : 'auto';
  }

  #hide() {
    this.#at = -1;
    if (this.#cursor) { this.#cursor.hidden = true; this.#tip.hidden = true; }
  }
}

customElements.define('b-chart', BChart);
