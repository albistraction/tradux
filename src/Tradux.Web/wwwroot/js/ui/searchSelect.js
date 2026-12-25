// Seletor com busca para listas longas (campos de origem de XSDs grandes, colunas,
// listas). Até SEARCH_THRESHOLD opções continua um <select> nativo; acima disso
// vira um botão com cara de seletor que abre a lista com busca (popover), aceita
// digitar direto para buscar e mantém o mesmo contrato: `value` e onchange(e) com
// e.target.value — quem usa não muda.

import { h, select } from './dom.js';
import { openPicker } from './popover.js';

export const SEARCH_THRESHOLD = 12;

const fold = (text) => String(text ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();

/**
 * Filtra por todas as palavras da busca (sem acento, sem caixa) no rótulo ou no valor,
 * e ordena: começa com a busca → contém no último segmento do caminho → resto.
 */
export function searchOptions(options, query) {
  const words = fold(query).split(/[\s/]+/).filter(Boolean);
  if (words.length === 0) return options;
  const scored = [];
  for (const option of options) {
    const label = fold(option.label);
    const value = fold(option.value);
    const hay = `${label} ${value}`;
    if (!words.every((w) => hay.includes(w))) continue;
    const last = value.split(/[.:/]/).pop() ?? value;
    const score = label.startsWith(words[0]) || last.startsWith(words[0]) ? 0 : last.includes(words[0]) ? 1 : 2;
    scored.push([score, option]);
  }

  return scored.sort((a, b) => a[0] - b[0]).map(([, option]) => option);
}

/** Mesmo contrato de dom.select(attrs, options, selectedValue), com busca quando a lista é longa. */
export function searchSelect(attrs, options, selectedValue, { threshold = SEARCH_THRESHOLD, placeholder = 'Buscar…' } = {}) {
  if (options.length <= threshold) return select(attrs, options, selectedValue);

  const { onchange, class: className, ...rest } = attrs;
  const labelOf = (value) => options.find((o) => o.value === value)?.label ?? options[0]?.label ?? '';
  const text = h('span', { class: 'select-like-text' }, labelOf(selectedValue ?? ''));
  const button = h('button', {
    ...rest,
    type: 'button',
    class: `select-like${className ? ` ${className}` : ''}`,
    'aria-haspopup': 'listbox',
    'data-search-select': '',
    title: `${options.length} opções — digite para buscar`,
  }, text, h('span', { class: 'select-like-caret', 'aria-hidden': 'true' }, '▾'));
  button.value = selectedValue ?? '';

  const pick = (value) => {
    if (!options.some((o) => o.value === value)) return false;
    button.value = value;
    text.textContent = labelOf(value);
    onchange?.({ target: button, currentTarget: button });
    return true;
  };
  // Usado pelos testes de navegador (mesmo efeito de escolher na lista).
  button.pick = pick;

  const open = (initialQuery = '') => openPicker({
    anchor: button,
    label: attrs['aria-label'] ?? 'Escolher',
    placeholder,
    initialQuery,
    items: options.map((o) => ({ value: o.value, label: o.label, group: o.group, description: o.value && o.value !== o.label ? o.value : undefined })),
    search: searchOptions,
    onPick: (value) => { pick(value); button.focus({ preventScroll: true }); },
    emptyText: 'Nenhuma opção com esse texto.',
  });

  button.addEventListener('click', () => open());
  button.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowDown' || e.key === 'F4' || (e.altKey && e.key === 'ArrowDown')) {
      e.preventDefault();
      open();
    } else if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey && e.key !== ' ') {
      e.preventDefault();
      open(e.key);
    }
  });
  return button;
}
