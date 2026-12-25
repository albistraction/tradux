// Escolha de um conjunto de XSDs (origem ou destino): arquivos (escolher ou
// soltar), arquivo principal e elemento raiz. Só h()/textContent.

import { h, select } from './dom.js';
import { icon } from './icons.js';
import { mergeFiles, removeFile } from '../model/files.js';

/** Estado da escolha, guardado pelo editor entre redesenhos (o <input type="file"> é recriado a cada um). */
export const emptyPicker = () => ({ files: [], entryPoint: null, rootDraft: '', open: false, error: null });

/** Arquivo principal efetivo: o escolhido, se ainda estiver na lista; senão, o primeiro. */
export const entryPointOf = (picker) =>
  (picker.files.some((f) => f.name === picker.entryPoint) ? picker.entryPoint : picker.files[0]?.name ?? null);

/**
 * props: {
 *   idPrefix ('' destino, 'source-' origem — ids estáveis para leitores de tela e o gate e2e),
 *   picker, loaded ({ entryPoint, rootElementName }|null), labels: { title, subtitle, files, load },
 *   onChange(patch), onRootDraft(value) (sem redesenhar), onLoad()
 * }
 */
export function schemaPicker({ idPrefix, picker, loaded, labels, onChange, onRootDraft, onLoad }) {
  const filesId = `${idPrefix}xsd-files`;
  const names = picker.files.map((f) => f.name);
  const addFiles = (list) => onChange({ files: mergeFiles(picker.files, [...list].filter((f) => /\.xsd$/i.test(f.name))), error: null });

  const zone = h('div', { class: 'dropzone' },
    h('label', { for: filesId }, h('strong', {}, labels.files)),
    h('input', { id: filesId, type: 'file', accept: '.xsd', multiple: true, onchange: (e) => addFiles(e.target.files) }),
    h('span', { class: 'hint' }, 'Solte aqui o XSD principal e os que ele inclui ou importa (ex.: xmldsig-core-schema.xsd). Pode escolher em mais de uma vez.'));
  zone.addEventListener('dragover', (e) => {
    if (e.dataTransfer.types.includes('Files')) {
      e.preventDefault();
      zone.classList.add('over');
    }
  });
  zone.addEventListener('dragleave', () => zone.classList.remove('over'));
  zone.addEventListener('drop', (e) => {
    e.preventDefault();
    zone.classList.remove('over');
    addFiles(e.dataTransfer.files);
  });

  return h('div', { class: 'schema-card' },
    h('h3', {}, labels.title, h('small', {}, labels.subtitle)),
    loaded && h('p', { class: 'schema-status', id: `${idPrefix}schema-status` }, icon('checkCircle', 'sm'), `Carregado: ${loaded.entryPoint} → <${loaded.rootElementName}>`),
    zone,
    picker.files.length > 0 && h('ul', { class: 'file-list', 'aria-live': 'polite', 'aria-label': 'Arquivos selecionados' },
      picker.files.map((f) => h('li', {},
        icon('file', 'sm'),
        h('span', { class: 'name' }, f.name),
        names.length > 1 && f.name === entryPointOf(picker) && h('span', { class: 'badge' }, 'principal'),
        h('button', { type: 'button', class: 'link', 'aria-label': `Remover ${f.name}`, onclick: () => onChange({ files: removeFile(picker.files, f.name) }) }, 'remover')))),
    names.length > 1 && h('label', { class: 'field' }, h('span', {}, 'Arquivo principal'),
      select({ id: `${idPrefix}entry-point`, onchange: (e) => onChange({ entryPoint: e.target.value }) }, names.map((n) => ({ value: n, label: n })), entryPointOf(picker))),
    h('label', { class: 'field', for: `${idPrefix}root-element` }, h('span', {}, 'Elemento raiz (opcional)')),
    h('input', {
      id: `${idPrefix}root-element`, type: 'text', placeholder: 'detectado automaticamente', value: picker.rootDraft, spellcheck: 'false',
      oninput: (e) => onRootDraft(e.target.value),
    }),
    h('div', {}, h('button', { type: 'button', class: 'primary', id: `load-${idPrefix}schema`, disabled: picker.busy, 'aria-busy': picker.busy ? 'true' : null, onclick: onLoad }, labels.load)),
    picker.error && h('p', { class: 'banner error', role: 'alert' }, picker.error));
}
