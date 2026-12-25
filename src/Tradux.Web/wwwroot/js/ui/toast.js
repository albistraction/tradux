// Avisos passageiros (sucesso, desfazer). Erros nunca vão para cá: ficam na
// tela, junto do que falhou.

import { h } from './dom.js';
import { icon } from './icons.js';

/** toast({ text, action?: { label, run }, timeout? }) */
export function toast({ text, action, timeout = 6000 }) {
  const host = document.getElementById('toasts');
  if (!host) return;
  let timer;
  const element = h('div', { class: 'toast', role: 'status' },
    icon('check'),
    h('span', { class: 'grow' }, text),
    action && h('button', { type: 'button', class: 'link', onclick: () => { close(); action.run(); } }, action.label),
    h('button', { type: 'button', class: 'link', 'aria-label': 'Fechar aviso', onclick: () => close() }, icon('x')));
  function close() {
    clearTimeout(timer);
    element.remove();
  }

  const arm = () => { timer = setTimeout(close, timeout); };
  element.addEventListener('mouseenter', () => clearTimeout(timer));
  element.addEventListener('mouseleave', arm);
  element.addEventListener('focusin', () => clearTimeout(timer));
  host.append(element);
  while (host.children.length > 3) host.firstElementChild.remove();
  arm();
}
