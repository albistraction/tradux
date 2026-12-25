// Lista com busca num popover ancorado (combobox): seletor de operador, de
// campo de origem ("Mapear de…") e outros. Vive fora dos painéis (no body),
// então sobrevive aos redesenhos; fecha com Esc, clique fora ou escolha.

import { h } from './dom.js';

let current = null;

export function closePopover() {
  current?.close();
}

/**
 * openPicker({ anchor, label, placeholder, items: [{ value, label, description?, group? }],
 *              search(items, query) → items, onPick(value), emptyText, initialQuery? })
 */
export function openPicker({ anchor, label, placeholder = 'Buscar…', items, search, onPick, emptyText = 'Nada encontrado.', initialQuery = '' }) {
  closePopover();
  const listId = `pick-${Math.random().toString(36).slice(2, 8)}`;
  let shown = items;
  let active = 0;

  const input = h('input', {
    type: 'search', placeholder, role: 'combobox', 'aria-expanded': 'true', 'aria-controls': listId, 'aria-autocomplete': 'list',
    'aria-label': label, autocomplete: 'off', spellcheck: 'false', class: 'picker-search',
  });
  if (initialQuery) {
    input.value = initialQuery;
    shown = search ? search(items, initialQuery) : items;
  }

  const list = h('div', { class: 'listbox', role: 'listbox', id: listId, 'aria-label': label });
  const pop = h('div', { class: 'popover', role: 'dialog', 'aria-label': label },
    h('div', { class: 'popover-search' }, input), list);

  function draw() {
    list.replaceChildren();
    if (shown.length === 0) {
      list.append(h('div', { class: 'none' }, emptyText));
      input.removeAttribute('aria-activedescendant');
      return;
    }

    let lastGroup = null;
    shown.forEach((item, i) => {
      if (item.group && item.group !== lastGroup) {
        list.append(h('div', { class: 'group-label', role: 'presentation' }, item.group));
        lastGroup = item.group;
      }

      list.append(h('div', {
        class: 'option', role: 'option', id: `${listId}-${i}`, 'aria-selected': i === active ? 'true' : 'false', 'data-value': item.value,
        onmousedown: (e) => e.preventDefault(),
        onclick: () => choose(i),
      }, h('span', { class: 'label' }, item.label), item.description && h('span', { class: 'desc' }, item.description)));
    });
    input.setAttribute('aria-activedescendant', `${listId}-${active}`);
    list.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: 'nearest' });
  }

  function choose(i) {
    const item = shown[i];
    if (!item) return;
    close(true);
    onPick(item.value);
  }

  input.addEventListener('input', () => {
    shown = search ? search(items, input.value) : items;
    active = 0;
    draw();
  });
  input.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowDown') { active = Math.min(shown.length - 1, active + 1); draw(); e.preventDefault(); }
    else if (e.key === 'ArrowUp') { active = Math.max(0, active - 1); draw(); e.preventDefault(); }
    else if (e.key === 'Enter') { choose(active); e.preventDefault(); }
    else if (e.key === 'Escape') { close(); e.preventDefault(); e.stopPropagation(); }
    else if (e.key === 'Tab') close();
  });

  const outside = (e) => { if (!pop.contains(e.target)) close(); };
  function reposition() {
    const r = anchor.getBoundingClientRect();
    const left = Math.max(8, Math.min(r.left, window.innerWidth - pop.offsetWidth - 8));
    const below = window.innerHeight - r.bottom;
    pop.style.left = `${left}px`;
    if (below < 280 && r.top > below) {
      pop.style.top = '';
      pop.style.bottom = `${window.innerHeight - r.top + 4}px`;
    } else {
      pop.style.bottom = '';
      pop.style.top = `${r.bottom + 4}px`;
    }
  }

  function close(picked = false) {
    if (current?.pop !== pop) return;
    document.removeEventListener('mousedown', outside, true);
    window.removeEventListener('resize', reposition);
    pop.remove();
    current = null;
    if (!picked && anchor.isConnected) anchor.focus({ preventScroll: true });
  }

  document.body.append(pop);
  current = { pop, close };
  reposition();
  draw();
  input.focus();
  input.setSelectionRange(input.value.length, input.value.length);
  document.addEventListener('mousedown', outside, true);
  window.addEventListener('resize', reposition);
  return close;
}

export const isPickerOpen = () => current !== null;
