// Diálogos modais (<dialog> nativo: foco preso, Esc fecha, o foco volta ao gatilho).
// A resposta é entregue direto pelos botões (e pelo evento "close" só no Esc):
// não depende da ordem de entrega do evento "close" do navegador.

import { h } from './dom.js';

function modal({ wide, labelledBy, build }) {
  return new Promise((resolve) => {
    const opener = document.activeElement;
    let done = false;
    const finish = (value) => {
      if (done) return;
      done = true;
      if (dialog.open) dialog.close();
      dialog.remove();
      if (opener?.isConnected) opener.focus({ preventScroll: true });
      resolve(value);
    };
    const dialog = h('dialog', { class: `modal${wide ? ' wide' : ''}`, 'aria-labelledby': labelledBy }, build(finish));
    dialog.addEventListener('cancel', (e) => { e.preventDefault(); finish(undefined); });
    dialog.addEventListener('close', () => finish(undefined));
    document.body.append(dialog);
    dialog.showModal();
    (dialog.querySelector('[data-confirm]') ?? dialog.querySelector('button, input'))?.focus();
  });
}

/** Pergunta de confirmação. Resolve true no botão de confirmar. */
export async function confirmDialog({ title, body, confirmLabel = 'Confirmar', danger = false }) {
  const answer = await modal({
    labelledBy: 'confirm-title',
    build: (finish) => [
      h('div', { class: 'modal-body' }, h('h2', { id: 'confirm-title' }, title), body && h('p', {}, body)),
      h('div', { class: 'modal-actions' },
        h('button', { type: 'button', 'data-cancel': '', onclick: () => finish(false) }, 'Cancelar'),
        h('button', { type: 'button', class: `primary${danger ? ' danger' : ''}`, 'data-confirm': '', onclick: () => finish(true) }, confirmLabel)),
    ],
  });
  return answer === true;
}

/**
 * Diálogo com conteúdo próprio. render(close) devolve { body, actions } (nós);
 * resolve com o valor passado a close(valor) (undefined se cancelado).
 */
export function openDialog({ title, wide = false, render }) {
  return modal({
    wide,
    labelledBy: 'dialog-title',
    build: (finish) => {
      const { body, actions } = render((value) => finish(value));
      return [
        h('div', { class: 'modal-body' }, h('h2', { id: 'dialog-title' }, title), body),
        h('div', { class: 'modal-actions' }, actions),
      ];
    },
  });
}
