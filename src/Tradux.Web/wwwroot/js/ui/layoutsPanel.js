// Painel "Layouts" (ADR-0030): versões de layout do template — rótulo de origem e de destino,
// condições que identificam a versão no XML (uma ou várias tags), ordem de tentativa, exigir
// identificação, editar outra versão e criar uma nova a partir da atual. Só h()/textContent.

import { h, select } from './dom.js';
import { icon } from './icons.js';
import { searchSelect } from './searchSelect.js';
import { PATH_EXAMPLES, MATCH_PRESENT, MATCH_VALUE, matchOf, tagOptions, pathLabel, defaultCondition } from '../model/layouts.js';

/**
 * props: {
 *   layouts (null = template de um layout só), problems: string[],
 *   sourceTreeOf(index) → árvore do XSD de origem da versão (null se ainda não carregada),
 *   onEnable(label, target), onChange(mutate(layouts), redraw), onSwitch(index), onClone(label, target),
 *   onMove(index, delta), onRemove(index), onDisable(),
 * }
 */
export function layoutsPanel({ layouts, problems, sourceTreeOf = () => null, onEnable, onChange, onSwitch, onClone, onMove, onRemove, onDisable }) {
  if (!layouts) {
    return h('div', { class: 'stack', id: 'layouts-panel' },
      h('p', { class: 'hint' },
        'Um template pode aceitar várias versões do mesmo layout (ex.: 1.01 e 1.04), cada uma com o próprio XSD de origem, DE-PARA e XSD de destino. ',
        'O serviço lê a versão declarada no XML (por uma ou várias tags) e converte com a versão certa.'),
      labelForm('layouts-enable', 'Ativar versões de layout', 'A edição atual vira a primeira versão.', onEnable));
  }

  // redraw: mudança de estrutura (condição nova/removida, opção); digitação só atualiza o estado.
  const update = (mutate, redraw = false) => onChange((l) => { mutate(l); return l; }, redraw);
  return h('div', { class: 'stack', id: 'layouts-panel' },
    h('p', { class: 'hint' },
      'O XML é convertido pelas versões cujas condições ele atende, nesta ordem: vale a primeira que valida ',
      '(duas versões podem aceitar o mesmo valor, ex.: notas técnicas com o mesmo versao). ',
      'Versão declarada que nenhuma aceita é recusada; XML sem versão declarada tenta todas nesta ordem.'),
    h('label', { class: 'check' },
      h('input', { type: 'checkbox', id: 'layouts-require', checked: layouts.require, onchange: (e) => update((l) => { l.require = e.target.checked; }, true) }),
      ' Exigir identificação (recusar XML sem versão declarada)'),
    h('ol', { class: 'layout-list' }, layouts.variants.map((v, i) => variantCard(v, i, layouts, update, sourceTreeOf(i), { onSwitch, onMove, onRemove }))),
    problems.length > 0 && h('ul', { class: 'problems', role: 'alert' }, problems.map((p) => h('li', {}, p))),
    labelForm('layouts-clone', 'Nova versão a partir da atual',
      `Copia o DE-PARA da versão ${layouts.variants[layouts.active].label}. Depois troque os XSDs: as mudanças do destino aparecem para remapear.`, onClone),
    h('button', { type: 'button', class: 'link danger', onclick: onDisable, disabled: layouts.variants.length > 1 },
      layouts.variants.length > 1 ? 'Para desativar, remova as outras versões' : 'Desativar versões de layout'));
}

function variantCard(v, i, layouts, update, sourceTree, { onSwitch, onMove, onRemove }) {
  const tags = tagOptions(sourceTree);
  const active = i === layouts.active;
  const id = `layout-${i}`;
  return h('li', { class: `layout-card${active ? ' active' : ''}`, id },
    h('div', { class: 'row' },
      h('strong', {}, `${i + 1}. `, v.label || '(sem rótulo)', active ? ' — em edição' : ''),
      !active && h('button', { type: 'button', class: 'sm', onclick: () => onSwitch(i) }, 'Editar'),
      h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': `Subir ${v.label}`, disabled: i === 0, onclick: () => onMove(i, -1) }, icon('arrowUp', 'sm')),
      h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': `Descer ${v.label}`, disabled: i === layouts.variants.length - 1, onclick: () => onMove(i, 1) }, icon('arrowDown', 'sm')),
      !active && h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': `Remover ${v.label}`, onclick: () => onRemove(i) }, icon('x', 'sm'))),
    h('div', { class: 'grid-2' },
      h('label', {}, 'Versão de origem',
        h('input', { id: `${id}-label`, value: v.label, oninput: (e) => update((l) => { l.variants[i].label = e.target.value.trim(); }) })),
      h('label', {}, 'Versão de destino',
        h('input', { id: `${id}-target`, value: v.target, placeholder: 'opcional', oninput: (e) => update((l) => { l.variants[i].target = e.target.value.trim(); }) }))),
    h('fieldset', { class: 'conditions' },
      h('legend', {}, 'Identificar no XML quando (todas valem)'),
      v.conditions.length === 0 && h('p', { class: 'muted' }, 'Sem condição: só é usada quando o XML não declara a versão.'),
      v.conditions.map((c, k) => conditionRow(v, i, c, k, tags, update)),
      h('button', { type: 'button', class: 'link', onclick: () => update((l) => { l.variants[i].conditions.push({ ...defaultCondition(sourceTree, ''), values: '' }); }, true) }, '+ condição'),
      h('datalist', { id: 'layout-path-examples' }, PATH_EXAMPLES.map(([path, label]) => h('option', { value: path }, label)))));
}

// Uma condição: a tag (escolhida no XSD de origem desta versão), o modo ("tem o valor" ou "existe")
// e os valores aceitos. O caminho escrito fica em "caminho" para casos que a árvore não cobre
// (namespace, "*" para qualquer raiz).
function conditionRow(v, i, c, k, tags, update) {
  const n = `${k + 1} de ${v.label}`;
  const match = matchOf(c);
  const path = c.path.trim();
  const options = tags.some((t) => t.value === path) ? tags : [{ value: path, label: pathLabel(path) || '(escolha a tag)' }, ...tags];
  const setPath = (value) => update((l) => { l.variants[i].conditions[k].path = value; }, true);
  return h('div', { class: 'condition' },
    h('div', { class: 'condition-row' },
      tags.length > 0
        ? searchSelect({ class: 'tag', 'aria-label': `Tag da condição ${n}`, onchange: (e) => setPath(e.target.value) }, options, path, { placeholder: 'Buscar tag…' })
        : h('span', { class: 'tag muted', title: 'Carregue o XSD de origem desta versão para escolher a tag.' }, pathLabel(path) || '(sem tag)'),
      select({
        class: 'match', 'aria-label': `Modo da condição ${n}`,
        onchange: (e) => update((l) => { l.variants[i].conditions[k].match = e.target.value; }, true),
      }, [{ value: MATCH_VALUE, label: 'tem o valor' }, { value: MATCH_PRESENT, label: 'existe' }], match),
      match === MATCH_VALUE
        ? h('input', {
          class: 'values', value: c.values, placeholder: 'valores aceitos, separados por vírgula', 'aria-label': `Valores aceitos da condição ${n}`,
          oninput: (e) => update((l) => { l.variants[i].conditions[k].values = e.target.value; }),
        })
        : h('span', { class: 'muted' }, 'no XML (qualquer conteúdo)'),
      h('button', {
        type: 'button', class: 'quiet icon-only', 'aria-label': `Remover condição ${n}`,
        onclick: () => update((l) => { l.variants[i].conditions.splice(k, 1); }, true),
      }, icon('x', 'sm'))),
    h('details', { class: 'condition-path' },
      h('summary', {}, 'caminho: ', h('code', {}, path || '(vazio)')),
      h('input', {
        class: 'path', value: c.path, list: 'layout-path-examples', 'aria-label': `Caminho da condição ${n}`,
        title: 'Sintaxe restrita: /elemento/elemento[/@atributo|/#namespace]; * = qualquer elemento.',
        onchange: (e) => setPath(e.target.value),
      })));
}

function labelForm(id, submitLabel, hint, onSubmit) {
  return h('form', {
    class: 'stack', id,
    onsubmit: (e) => {
      e.preventDefault();
      const label = e.target.elements.namedItem('label').value.trim();
      const target = e.target.elements.namedItem('target').value.trim();
      if (label) onSubmit(label, target);
    },
  },
  h('p', { class: 'muted' }, hint),
  h('div', { class: 'grid-2' },
    h('label', {}, 'Versão de origem', h('input', { name: 'label', placeholder: 'ex.: 1.04', required: true })),
    h('label', {}, 'Versão de destino', h('input', { name: 'target', placeholder: 'opcional' }))),
  h('button', { type: 'submit' }, submitLabel));
}
