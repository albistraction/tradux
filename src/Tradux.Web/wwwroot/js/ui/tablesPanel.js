// Tabelas deste template (DE-PARA de duas colunas, legado do operador
// "traduzir por tabela"). Tabelas compartilhadas e com várias colunas ficam em
// "Tabelas de referência". Só h()/textContent.

import { h } from './dom.js';
import { icon } from './icons.js';
import { duplicateKeys } from '../model/lookupTables.js';

/**
 * props: { tables ({ nome: [[de, para], ...] }), onRows(name, rowsOf(rows) → rows), onDelete(name), onCreate(name), onPromote(name)? }
 */
export function tablesPanel({ tables, onRows, onDelete, onCreate, onPromote }) {
  const names = Object.keys(tables);
  return h('div', { class: 'stack', id: 'tables-panel' },
    h('p', { class: 'hint' }, 'Tabelas DE-PARA guardadas só neste template (código de → código para). Para tabelas compartilhadas, com várias colunas ou atualizadas por outro sistema, use Tabelas de referência.'),
    names.length === 0 && h('p', { class: 'muted' }, 'Nenhuma tabela neste template.'),
    names.map((name) => {
      const rows = tables[name];
      const duplicates = duplicateKeys(rows);
      const setCell = (i, column, value) => onRows(name, (r) => r.map((row, j) => (j === i ? row.map((cell, c) => (c === column ? value : cell)) : row)));
      return h('details', { class: 'lookup-table', open: true },
        h('summary', {}, `${name} (${rows.length})`),
        h('table', {},
          h('thead', {}, h('tr', {}, h('th', {}, 'De'), h('th', {}, 'Para'), h('th', {}, h('span', { class: 'visually-hidden' }, 'Remover')))),
          h('tbody', {}, rows.map(([key, value], i) => h('tr', {},
            h('td', {}, h('input', {
              value: key, 'aria-label': `De (linha ${i + 1})`, class: duplicates.has(key) ? 'invalid' : null, 'aria-invalid': duplicates.has(key) ? 'true' : null,
              oninput: (e) => setCell(i, 0, e.target.value),
            })),
            h('td', {}, h('input', { value, 'aria-label': `Para (linha ${i + 1})`, oninput: (e) => setCell(i, 1, e.target.value) })),
            h('td', {}, h('button', {
              type: 'button', class: 'quiet icon-only', 'aria-label': `Remover linha ${i + 1}`,
              onclick: () => onRows(name, (r) => r.filter((_, j) => j !== i)),
            }, icon('x', 'sm'))))))),
        duplicates.size > 0 && h('p', { class: 'warning' }, icon('alert', 'sm'), ` Chave repetida: ${[...duplicates].join(', ')}.`),
        h('div', { class: 'row' },
          h('button', { type: 'button', class: 'link', onclick: () => onRows(name, (r) => [...r, ['', '']]) }, '+ linha'),
          onPromote && h('button', { type: 'button', class: 'link', onclick: () => onPromote(name) }, 'copiar para Tabelas de referência'),
          h('button', { type: 'button', class: 'link danger', onclick: () => onDelete(name) }, 'excluir tabela')));
    }),
    h('form', {
      class: 'inline-form',
      onsubmit: (e) => {
        e.preventDefault();
        const name = e.target.elements.namedItem('table-name').value.trim();
        if (name && !(name in tables)) onCreate(name);
      },
    },
    h('input', { name: 'table-name', placeholder: 'nome da tabela', 'aria-label': 'Nome da nova tabela DE-PARA' }),
    h('button', { type: 'submit' }, 'Criar tabela')));
}
