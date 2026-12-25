// Construtor de condições no formato de consulta do Azure DevOps: uma grade com uma
// cláusula por linha — E/OU | Campo | Operador | Valor — e grupos marcados por um
// colchete à esquerda. A primeira linha de cada grupo diz "Onde" ou "Onde não"
// (negação do grupo); as seguintes, "E" ou "OU" (o combinador do grupo). Lê e grava
// pela lente (lens.js); o modelo (conditions.js) não muda.

import { h, select } from './dom.js';
import { icon } from './icons.js';
import { prop, item } from './lens.js';
import { valueEditor, fieldPicker, useConditionEditor } from './valueEditor.js';
import { clause, group } from '../model/conditions.js';
import { OPERATOR, isUnary, clauseOperatorsFor } from '../model/operators.js';
import { field, literal } from '../model/ruleNodes.js';

const MAX_GROUP_DEPTH = 4;

/** props: { lens (Group), fields, operators, lookupTableNames, title } */
export function conditionEditor(props) {
  const node = props.lens.get() ?? group();
  return h('div', { class: 'query', role: 'group', 'aria-label': props.title ?? 'Condição' },
    node.children.length > 0 && h('div', { class: 'qrow qhead', 'aria-hidden': 'true' },
      h('span', {}, 'E/OU'), h('span', {}, 'Campo'), h('span', {}, 'Operador'), h('span', {}, 'Valor'), h('span', {})),
    groupRows({ ...props, depth: 0 }));
}

useConditionEditor(conditionEditor);

/**
 * Linhas de um grupo, achatadas: todas usam as mesmas colunas; o grupo aninhado aparece como
 * colchete na coluna E/OU (um traço por nível). `lead` = o que a 1ª linha do grupo diz sobre
 * a ligação com o anterior ({ lens do pai, índice }), para grupos aninhados.
 */
function groupRows(props, lead = null) {
  const { lens, depth } = props;
  const node = lens.get() ?? group();
  const children = prop(lens, 'children');
  const patch = (target, values) => target.set({ ...(target.get() ?? group()), ...values });
  const remove = (i) => children.set((children.get() ?? []).filter((_, j) => j !== i));

  // Célula E/OU da linha i deste grupo. 1ª linha: "Onde"/"Onde não" (raiz) ou, num grupo
  // aninhado, a ligação com o irmão anterior ("E", "OU", "E não"…), que também nega o grupo.
  const joinCell = (i) => {
    if (i > 0) {
      return select({ class: 'qjoin', 'aria-label': 'Combinar com a linha anterior', onchange: (e) => patch(lens, { combinator: e.target.value }) },
        [{ value: OPERATOR.and, label: 'E' }, { value: OPERATOR.or, label: 'OU' }], node.combinator === OPERATOR.or ? OPERATOR.or : OPERATOR.and);
    }

    if (!lead || lead.index === 0) {
      return select({ class: 'qjoin', 'aria-label': 'Negar o grupo', onchange: (e) => patch(lens, { negated: e.target.value === 'not' }) },
        [{ value: 'where', label: 'Onde' }, { value: 'not', label: 'Onde não' }], node.negated ? 'not' : 'where');
    }

    const parent = lead.parent.get() ?? group();
    const current = `${parent.combinator === OPERATOR.or ? OPERATOR.or : OPERATOR.and}${node.negated ? '-not' : ''}`;
    return select({
      class: 'qjoin', 'aria-label': 'Combinar o grupo com a linha anterior',
      onchange: (e) => {
        const [combinator, not] = e.target.value.split('-');
        patch(lead.parent, { combinator });
        patch(lens, { negated: not === 'not' });
      },
    }, [{ value: 'and', label: 'E' }, { value: 'or', label: 'OU' }, { value: 'and-not', label: 'E não' }, { value: 'or-not', label: 'OU não' }], current);
  };

  const rows = node.children.flatMap((child, i) => (child.kind === 'group'
    ? groupRows({ ...props, lens: item(children, i), depth: depth + 1 }, { parent: lens, index: i, remove: () => remove(i) })
    : [clauseRow({ ...props, lens: item(children, i) }, joinCell(i), () => remove(i))]));
  if (node.children.length === 0 && lead) rows.push(h('div', { class: 'qrow' }, joinCell(0), h('span', { class: 'muted qspan' }, 'grupo vazio')));

  const actions = h('div', { class: 'qactions' },
    h('button', { type: 'button', class: 'link', onclick: () => children.set([...(children.get() ?? []), clause()]) }, icon('plus', 'sm'), depth === 0 ? 'Adicionar cláusula' : 'Cláusula neste grupo'),
    depth < MAX_GROUP_DEPTH && h('button', {
      type: 'button', class: 'link',
      onclick: () => children.set([...(children.get() ?? []), group(node.combinator === OPERATOR.and ? OPERATOR.or : OPERATOR.and, [clause()])]),
    }, icon('plus', 'sm'), depth === 0 ? 'Grupo' : 'Subgrupo'),
    lead && h('button', { type: 'button', class: 'link danger', onclick: lead.remove }, 'Desfazer grupo'));

  // Colchete: um traço por nível de grupo, na coluna E/OU.
  const bracket = (row) => {
    if (depth > 0 && !row.dataset.depth) { // o nível mais interno vale
      row.dataset.depth = String(depth);
      row.style.setProperty('--qdepth', String(depth));
      if (node.negated) row.classList.add('qnegated');
    }
    return row;
  };
  return [...rows.map(bracket), bracket(actions)];
}

const removeButton = (onclick, label) => h('button', { type: 'button', class: 'quiet icon-only qremove', 'aria-label': label, title: label, onclick }, icon('x', 'sm'));

function clauseRow(props, join, onRemove) {
  const { lens } = props;
  const node = lens.get();

  const left = fieldPicker({ ...props, lens: prop(lens, 'left'), label: 'Campo da condição' }, node.left, field);
  left.setAttribute('aria-label', 'Campo da condição');

  const operators = clauseOperatorsFor(props.operators);
  const options = operators.map((o) => ({ value: o.name, label: o.text ?? o.label }));
  if (!options.some((o) => o.value === node.operator)) options.push({ value: node.operator, label: node.operator });
  const operatorSelect = select({
    'aria-label': 'Operador da condição',
    onchange: (e) => {
      const name = e.target.value;
      const currentNode = lens.get();
      lens.set({ ...currentNode, operator: name, right: isUnary(name) ? null : currentNode.right ?? literal('') });
    },
  }, options, node.operator);

  return h('div', { class: 'qrow' },
    join,
    h('div', { class: 'qcell' }, left),
    h('div', { class: 'qcell' }, operatorSelect),
    h('div', { class: 'qcell' }, isUnary(node.operator) ? h('span', { class: 'muted' }, '—') : valueCell(props, node)),
    removeButton(onRemove, 'Remover a cláusula'));
}

/** Campo numérico? (o rótulo do seletor de campos termina em "(número)"). */
const isNumberField = (props, left) => (props.fields ?? []).some((f) => f.path === left?.path && /\(número\)$/.test(f.label ?? ''));

/**
 * Valor da cláusula, como no ADO: um texto digitado (constante) ou, pelo botão ao lado,
 * outro campo de origem. Número vira constante numérica quando o campo comparado é número.
 */
function valueCell(props, node) {
  const lens = props.lens;
  const right = node.right ?? literal('');
  const setRight = (v) => lens.set({ ...lens.get(), right: v });

  if (right.kind === 'field') {
    const picker = fieldPicker({ ...props, lens: { get: () => lens.get()?.right, set: setRight }, label: 'Valor da condição' }, right, field);
    return h('div', { class: 'qvalue' }, picker,
      h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': 'Digitar um valor', title: 'Digitar um valor', onclick: () => setRight(literal('')) }, icon('pen', 'sm')));
  }

  if (right.kind !== 'literal') {
    return valueEditor({ ...props, lens: { get: () => lens.get()?.right ?? literal(''), set: setRight }, label: 'Valor da condição', depth: 4 });
  }

  const toLiteral = (text) => {
    const numeric = /^-?\d+(?:[.,]\d+)?$/.test(text.trim());
    const previous = lens.get()?.right?.value;
    if (typeof previous === 'boolean' && /^(true|false)$/i.test(text.trim())) return literal(text.trim().toLowerCase() === 'true');
    const wasNumber = typeof previous === 'number';
    return numeric && (wasNumber || isNumberField(props, lens.get()?.left)) ? literal(Number(text.trim().replace(',', '.'))) : literal(text);
  };
  return h('div', { class: 'qvalue' },
    h('input', {
      type: 'text', value: right.value === null || right.value === undefined ? '' : String(right.value), placeholder: 'valor', spellcheck: 'false',
      'aria-label': 'Valor da condição: constante', oninput: (e) => setRight(toLiteral(e.target.value)),
    }),
    h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': 'Comparar com outro campo', title: 'Comparar com outro campo', onclick: () => setRight(field('')) }, icon('search', 'sm')));
}
