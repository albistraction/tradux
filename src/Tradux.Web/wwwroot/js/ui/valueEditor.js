// Editor de uma expressão de valor (ValueSpec), lido de cima para baixo:
// valor inicial (campo de origem, constante ou bloco) e depois as etapas
// ("então maiúsculas", "então remover acentos"). Operadores com várias
// entradas de mesmo peso (juntar textos, somar, escolher conforme o valor,
// primeira condição verdadeira, agregações) são blocos com encaixes
// rotulados. Nunca aceita código — só escolhas do catálogo.
// Lê e grava pela lente (lens.js): todo evento usa o valor atual do estado.

import { h, select, nextId } from './dom.js';
import { icon } from './icons.js';
import { prop, item } from './lens.js';
import { openPicker } from './popover.js';
import { searchSelect } from './searchSelect.js';
import {
  field, literal, operator, parameterAt, parameterName, initialArguments, initialArgument, fieldKey, fieldFromKey,
} from '../model/ruleNodes.js';
import {
  isChainable, valueOperators, byCategory, searchOperators, operatorLabel, groupLayout, addGroup, removeGroup, toggleFallback,
  isConditionParameter, isLiteralParameter,
} from '../model/operatorCatalog.js';
import { toChain, appendStep, removeStep, replaceHead, replaceStep } from '../model/pipeline.js';
import { group, toValueSpec, fromValueSpec } from '../model/conditions.js';

const MAX_DEPTH = 5;
export const DRAG_MIME = 'application/x-tradux-source-path';

const KIND_OPTIONS = [
  { value: 'field', label: 'Campo de origem' },
  { value: 'literal', label: 'Constante' },
  { value: 'param', label: 'Parâmetro da requisição' },
  { value: 'operator', label: 'Transformação' },
];

const PARAM = 'param';
const PARAM_NAME = /^[A-Za-z0-9_]{1,64}$/;

/** Tipo do valor como o autor o escolhe: o operador param aparece como "Parâmetro da requisição". */
const kindOf = (spec) => (spec?.kind === 'operator' && spec.name === PARAM ? 'param' : spec?.kind ?? 'field');

// O editor de condições usa este módulo e vice-versa: injetado por rulePanel para evitar ciclo de import.
let conditionEditorImpl = null;
export const useConditionEditor = (impl) => { conditionEditorImpl = impl; };

const opByName = (props, name) => props.operators.find((o) => o.name === name);

/**
 * props: { lens, fields: [{ path, label, scope? }], listFields, itemFieldsOf(collectionField) → fields,
 *          operators (catálogo normalizado), lookupTableNames, referenceTables [{ name, columns }],
 *          label, depth?, argumentKind? }
 */
export function valueEditor(allProps) {
  // "Sem origem", "Omitir" e "Nulo" valem só para o seletor do valor principal: nunca descem
  // para os argumentos de uma transformação (escolher "Omitir" num argumento omitiria a tag toda).
  const { extraKinds, onExtraKind, ...props } = allProps;
  const { lens, label = 'Valor', depth = 0 } = props;
  const isChain = (name) => isChainable(opByName(props, name));
  const { head, steps } = toChain(lens.get(), isChain);
  const headLens = {
    get: () => toChain(lens.get(), isChain).head,
    set: (value) => lens.set(replaceHead(lens.get(), isChain, value)),
  };

  // "Transformar o valor" fica no valor principal (e onde já há etapas), para não poluir cada encaixe.
  const canStep = depth < MAX_DEPTH && (depth === 0 || steps.length > 0) && head?.kind !== undefined && !(head.kind === 'operator' && !head.name);
  return h('div', { class: `value-editor depth-${Math.min(depth, 3)}` },
    headEditor({ ...props, lens: headLens, label }, head, depth === 0 && extraKinds ? { extraKinds, onExtraKind } : null),
    steps.map((step, i) => stepEditor(props, isChain, step, i, steps.length)),
    canStep && h('div', {},
      h('button', {
        type: 'button', class: 'link sm', 'aria-label': `${label}: adicionar etapa`,
        onclick: (e) => pickOperator(e.currentTarget, props, chainableOperators(props), `${label}: nova etapa`, (name) => {
          const op = opByName(props, name);
          lens.set(appendStep(lens.get(), name, initialArguments(op, tableNames(props)).slice(1)));
        }),
      }, icon('plus', 'sm'), steps.length ? 'outra etapa' : 'transformar o valor (etapa)')));
}

const chainableOperators = (props) => valueOperators(props.operators).filter(isChainable);

const tableNames = (props) => [...new Set([...(props.lookupTableNames ?? []), ...(props.referenceTables ?? []).map((t) => t.name)])];

function headEditor(props, spec, extras = null) {
  const { lens, label, depth = 0 } = props;
  const kindId = nextId('kind');
  const kind = kindOf(spec);
  const base = depth >= MAX_DEPTH ? KIND_OPTIONS.filter((o) => o.value !== 'operator') : KIND_OPTIONS;
  // Valor principal da regra: as escolhas "sem origem", "omitir" e "nulo" ficam no mesmo seletor (props.extraKinds).
  const kindOptions = extras ? [...base, ...extras.extraKinds] : base;
  const changeKind = (newKind) => {
    if (extras?.extraKinds.some((o) => o.value === newKind)) extras.onExtraKind(newKind);
    else if (newKind === 'field') lens.set(field(''));
    else if (newKind === 'literal') lens.set(literal(''));
    else if (newKind === 'param') lens.set(operator(PARAM, [literal('')]));
    else lens.set(operator('', []));
  };

  return h('div', { class: 'value-head' },
    h('div', { class: 'value-row' },
      h('label', { for: kindId, class: 'sr-label' }, label),
      select({ id: kindId, onchange: (e) => changeKind(e.target.value), 'aria-label': `${label}: tipo` }, kindOptions, kind),
      kind === 'field' && fieldPicker(props, spec),
      kind === 'literal' && literalEditor(props, spec),
      kind === 'param' && paramNameInput(props, spec),
      kind === 'operator' && operatorTrigger(props, spec, `${label}: operador`, valueOperators(props.operators), (name) => {
        const op = opByName(props, name);
        lens.set(op ? operator(name, initialArguments(op, tableNames(props))) : operator('', []));
      })),
    kind === 'param' && paramDetails(props, spec),
    kind === 'operator' && spec?.name && operatorArgs(props, lens, spec));
}

// ---------------------------------------------------------------- parâmetro da requisição

// param(nome[, padrão]): o integrador envia ?param.nome=valor junto com o XML, na mesma chamada.
const paramParts = (spec) => ({
  name: spec?.args?.[0]?.kind === 'literal' ? String(spec.args[0].value ?? '') : '',
  fallback: spec?.args?.[1]?.kind === 'literal' ? String(spec.args[1].value ?? '') : null,
});

const setParam = (lens, name, fallback) =>
  lens.set(operator(PARAM, fallback === null ? [literal(name)] : [literal(name), literal(fallback)]));

function paramNameInput(props, spec) {
  const { lens, label } = props;
  const { name, fallback } = paramParts(spec);
  const listId = 'request-parameter-names';
  const known = (props.requestParameters ?? []).map(([n]) => n).filter(Boolean);
  return [
    h('input', {
      type: 'text', class: 'param-name', value: name, placeholder: 'nome, ex.: ChaveSeguranca', spellcheck: 'false', list: listId,
      'aria-label': `${label}: nome do parâmetro`, onchange: (e) => setParam(lens, e.target.value.trim(), fallback),
    }),
    h('datalist', { id: listId }, known.map((n) => h('option', { value: n }))),
  ];
}

function paramDetails(props, spec) {
  const { lens, label } = props;
  const { name, fallback } = paramParts(spec);
  const valid = PARAM_NAME.test(name);
  const testValue = (props.requestParameters ?? []).find(([n]) => n === name)?.[1] ?? '';
  return h('div', { class: 'param-details' },
    name && !valid && h('p', { class: 'warning' }, 'Nome: letras sem acento, dígitos e _ (até 64).'),
    valid && h('p', { class: 'hint' }, 'O integrador envia junto com o XML: ', h('code', {}, `…/convert?param.${name}=valor`)),
    h('div', { class: 'inline param-fallback' }, h('span', {}, 'Se não vier'),
      select({
        'aria-label': `${label}: se o parâmetro não vier`,
        onchange: (e) => setParam(lens, name, e.target.value === 'fail' ? null : e.target.value === 'empty' ? '' : (fallback || ' ').trim() || 'padrão'),
      }, [
        { value: 'fail', label: 'recusar a conversão' },
        { value: 'empty', label: 'deixar a tag vazia' },
        { value: 'value', label: 'usar o valor' },
      ], fallback === null ? 'fail' : fallback === '' ? 'empty' : 'value'),
      fallback !== null && fallback !== '' && h('input', {
        type: 'text', value: fallback, spellcheck: 'false', 'aria-label': `${label}: valor padrão do parâmetro`,
        onchange: (e) => setParam(lens, name, e.target.value),
      })),
    valid && props.onRequestParameter && h('label', { class: 'inline' }, 'Valor para teste',
      h('input', {
        type: 'text', value: testValue, placeholder: 'usado ao testar no editor', spellcheck: 'false',
        'aria-label': `${label}: valor do parâmetro para teste`,
        onchange: (e) => props.onRequestParameter(name, e.target.value),
      })));
}

function stepEditor(props, isChain, step, index, total) {
  const { lens, label = 'Valor' } = props;
  const op = opByName(props, step.name);
  const stepLabel = `${label}: etapa ${index + 1}`;
  // Lente do operador da etapa com o 1º argumento (o valor anterior) fixo.
  const PREVIOUS = literal('(valor anterior)');
  const opLens = {
    get: () => {
      const current = toChain(lens.get(), isChain).steps[index];
      return current ? operator(current.name, [PREVIOUS, ...current.args]) : operator(step.name, [PREVIOUS]);
    },
    set: (node) => lens.set(replaceStep(lens.get(), isChain, index, { name: node.name, args: (node.args ?? []).slice(1) })),
  };

  return h('div', { class: 'step', role: 'group', 'aria-label': stepLabel },
    h('div', { class: 'step-head' },
      h('span', { class: 'then' }, index === 0 ? 'então' : 'e então'),
      operatorTrigger(props, { name: step.name }, stepLabel, chainableOperators(props), (name) => {
        const next = opByName(props, name);
        lens.set(replaceStep(lens.get(), isChain, index, { name, args: initialArguments(next, tableNames(props)).slice(1) }));
      }),
      h('button', {
        type: 'button', class: 'quiet icon-only', 'aria-label': `Remover a etapa ${index + 1} (${op ? operatorLabel(op) : step.name})`,
        title: 'Remover etapa', onclick: () => lens.set(removeStep(lens.get(), isChain, index)),
      }, icon('x', 'sm')),
      total > 1 && h('span', { class: 'visually-hidden' }, `etapa ${index + 1} de ${total}`)),
    op && operatorArgs({ ...props, label: stepLabel }, opLens, opLens.get(), 1));
}

// ---------------------------------------------------------------- seletor de operador

function operatorItems(operators) {
  return byCategory(operators).flatMap(({ category, operators: ops }) =>
    ops.map((o) => ({ value: o.name, label: operatorLabel(o), description: o.description, group: category })));
}

function pickOperator(anchor, props, operators, label, onPick) {
  const items = operatorItems(operators);
  openPicker({
    anchor,
    label,
    placeholder: 'Buscar transformação (ex.: maiúsculas, somar, data)…',
    items,
    search: (all, query) => {
      if (!query.trim()) return all;
      const found = new Set(searchOperators(operators, query).map((o) => o.name));
      const order = searchOperators(operators, query).map((o) => o.name);
      return all.filter((i) => found.has(i.value)).sort((a, b) => order.indexOf(a.value) - order.indexOf(b.value)).map((i) => ({ ...i, group: undefined }));
    },
    onPick,
    emptyText: 'Nenhuma transformação com esse nome.',
  });
}

function operatorTrigger(props, spec, label, operators, onPick) {
  const current = spec?.name ? opByName(props, spec.name) : null;
  return h('button', {
    type: 'button', class: 'op-trigger sm', 'aria-label': label, 'aria-haspopup': 'listbox', 'data-operator': spec?.name ?? '',
    title: current?.description ?? null,
    onclick: (e) => pickOperator(e.currentTarget, props, operators, label, onPick),
  },
  h('span', {}, current ? operatorLabel(current) : spec?.name ? `${spec.name} (fora do catálogo)` : 'escolha a transformação'),
  current && h('span', { class: 'cat' }, current.category),
  icon('chevronDown', 'sm'));
}

// ---------------------------------------------------------------- argumentos de um operador

/**
 * Argumentos do operador `spec` (lente `opLens`), a partir de `from` (1 nas etapas:
 * o 1º argumento é o valor anterior). Grupos repetidos (switch, cond) viram casos.
 */
function operatorArgs(props, opLens, spec, from = 0) {
  const op = opByName(props, spec.name);
  if (!op) return h('p', { class: 'warning' }, `Transformação "${spec.name}" não existe no catálogo carregado.`);
  const argsLens = prop(opLens, 'args');
  const args = spec.args ?? [];
  const layout = groupLayout(op, args.length);
  if (layout && from === 0) return casesBlock(props, op, argsLens, args, layout);

  const max = op.maxArguments ?? Infinity;
  const params = op.parameters ?? [];
  const canAddRepeat = op.repeatsLastParameter && args.length < max;
  const canAddOptional = !op.repeatsLastParameter && args.length < Math.min(params.length, max);
  const canRemove = (i) => args.length > op.minArguments && (op.repeatsLastParameter || i === args.length - 1);
  const shown = args.map((arg, i) => i).filter((i) => i >= from);

  return h('div', { class: from === 0 ? 'block' : 'step-args' },
    h('ol', { class: 'args' },
      shown.map((i) => {
        const argLabel = parameterName(op, i);
        return h('li', { class: 'argument' },
          h('span', { class: 'arg-name', title: parameterAt(op, i).description ?? '' },
            argLabel,
            i >= op.minArguments && h('span', { class: 'muted' }, '(opcional)'),
            canRemove(i) && h('button', {
              type: 'button', class: 'quiet icon-only', 'aria-label': `Remover ${argLabel}`, title: `Remover ${argLabel}`,
              onclick: () => argsLens.set((argsLens.get() ?? []).filter((_, j) => j !== i)),
            }, icon('x', 'sm'))),
          argumentEditor(props, op, i, item(argsLens, i), args));
      })),
    (canAddRepeat || canAddOptional) && h('div', {},
      h('button', {
        type: 'button', class: 'link',
        onclick: () => argsLens.set([...(argsLens.get() ?? []), initialArgument(parameterAt(op, args.length), tableNames(props))]),
      }, `+ ${parameterAt(op, args.length).name}`)));
}

/** switch: "conforme [valor] / quando [caso] → [resultado] / caso contrário"; cond: "se [condição] → [valor] / senão". */
function casesBlock(props, op, argsLens, args, layout) {
  const isCond = op.name === 'cond' || isConditionParameter(op, parameterAt(op, layout.groups[0]?.[0] ?? 0));
  const make = (param) => initialArgument(param, tableNames(props));
  const editor = (i) => argumentEditor(props, op, i, item(argsLens, i), args);
  return h('div', { class: 'block cases-block' },
    layout.head.map((i) => h('div', { class: 'argument' },
      h('span', { class: 'arg-name' }, isCond ? parameterName(op, i) : `conforme ${parameterName(op, i)}`), editor(i))),
    h('div', { class: 'cases' },
      layout.groups.map(([a, b], g) => h('div', { class: `case${isCond ? ' cond' : ''}`, role: 'group', 'aria-label': `${isCond ? 'Condição' : 'Caso'} ${g + 1}` },
        h('span', { class: 'kw' }, isCond ? (g === 0 ? 'se' : 'senão, se') : 'quando'),
        isCond ? h('div', { class: 'case-body' }, editor(a), h('span', { class: 'kw' }, 'então'), editor(b)) : editor(a),
        !isCond && h('span', { class: 'kw' }, 'resulta'),
        !isCond && editor(b),
        layout.groups.length > 1 && h('button', {
          type: 'button', class: 'quiet icon-only', 'aria-label': `Remover ${isCond ? 'condição' : 'caso'} ${g + 1}`,
          onclick: () => argsLens.set(removeGroup(op, argsLens.get() ?? [], g)),
        }, icon('x', 'sm')))),
      layout.fallback != null && h('div', { class: 'case cond', role: 'group', 'aria-label': 'Caso contrário' },
        h('span', { class: 'kw' }, 'caso contrário'),
        h('div', { class: 'case-body' }, editor(layout.fallback),
          h('button', { type: 'button', class: 'link danger', onclick: () => argsLens.set(toggleFallback(op, argsLens.get() ?? [], make)) }, 'sem valor padrão (falhar se nada servir)')))),
    h('div', { class: 'row' },
      h('button', { type: 'button', class: 'link', onclick: () => argsLens.set(addGroup(op, argsLens.get() ?? [], make)) }, isCond ? '+ condição' : '+ caso'),
      layout.fallback == null && h('button', { type: 'button', class: 'link', onclick: () => argsLens.set(toggleFallback(op, argsLens.get() ?? [], make)) }, '+ caso contrário')));
}

/** Índice do último argumento antes de `index` com o tipo `kind`. */
const previousOfKind = (op, args, index, kind) => {
  for (let j = index - 1; j >= 0; j--) if (parameterAt(op, j).kind === kind) return j;
  return -1;
};

function argumentEditor(props, op, i, argLens, args) {
  const param = parameterAt(op, i);
  const argLabel = parameterName(op, i);
  const depth = (props.depth ?? 0) + 1;
  const arg = args[i];

  switch (param.kind) {
    case 'LookupTable': {
      const local = props.lookupTableNames ?? [];
      const reference = (props.referenceTables ?? []).map((t) => t.name).filter((n) => !local.includes(n));
      const options = [{ value: '', label: local.length || reference.length ? '— escolha a tabela —' : '(nenhuma tabela: crie em Tabelas de referência)' },
        ...reference.map((n) => ({ value: n, label: n, group: 'Tabelas de referência' })),
        ...local.map((n) => ({ value: n, label: n, group: 'Tabelas deste template' }))];
      if (arg?.value && !options.some((o) => o.value === arg.value)) options.push({ value: arg.value, label: `${arg.value} (não encontrada)` });
      return searchSelect({ 'aria-label': `${argLabel}: tabela`, onchange: (e) => argLens.set(literal(e.target.value)) }, options, arg?.value ?? '');
    }
    case 'TableColumn': {
      const tableIndex = previousOfKind(op, args, i, 'LookupTable');
      const table = (props.referenceTables ?? []).find((t) => t.name === args[tableIndex]?.value);
      const columns = table?.columns?.slice(1) ?? [];
      if (columns.length === 0) return literalText(argLens, arg, `${argLabel}: coluna`, 'nome da coluna');
      const options = [{ value: '', label: '— coluna —' }, ...columns.map((c) => ({ value: c, label: c }))];
      if (arg?.value && !columns.includes(arg.value)) options.push({ value: arg.value, label: `${arg.value} (não existe)` });
      return searchSelect({ 'aria-label': `${argLabel}: coluna`, onchange: (e) => argLens.set(literal(e.target.value)) }, options, arg?.value ?? '');
    }
    case 'Collection': {
      const lists = props.listFields ?? [];
      const current = arg?.kind === 'field' ? fieldKey(arg) : '';
      const options = [{ value: '', label: lists.length ? '— lista de origem —' : '(nenhuma lista neste escopo)' }, ...lists.map((f) => ({ value: fieldKey(f), label: f.label }))];
      if (current && !options.some((o) => o.value === current)) options.push({ value: current, label: `${current} (fora do escopo)` });
      return searchSelect({ 'aria-label': `${argLabel}: lista`, onchange: (e) => argLens.set(fieldFromKey(e.target.value)) }, options, current);
    }
    case 'ItemRule': {
      const listIndex = previousOfKind(op, args, i, 'Collection');
      const list = args[listIndex];
      if (!list?.path) return h('p', { class: 'hint' }, 'Escolha a lista primeiro: os campos vêm de cada item dela.');
      const itemFields = props.itemFieldsOf?.(list) ?? [];
      const itemProps = { ...props, fields: itemFields, depth, label: argLabel };
      return h('div', { class: 'item-scope' },
        h('p', { class: 'hint' }, icon('repeat', 'sm'), ` Calculado em cada item de ${list.path}.`),
        isConditionParameter(op, param) ? conditionArgument(itemProps, argLens, argLabel) : valueEditor({ ...itemProps, lens: argLens }));
    }
    case 'Boolean':
      return conditionArgument({ ...props, depth, label: argLabel }, argLens, argLabel);
    default:
      if (isLiteralParameter(param)) return literalText(argLens, arg, `${argLabel}: constante`, param.description ?? '');
      return valueEditor({ ...props, lens: argLens, label: argLabel, depth, argumentKind: param.kind });
  }
}

function literalText(argLens, arg, ariaLabel, placeholder) {
  return h('input', {
    type: 'text', value: arg?.kind === 'literal' ? String(arg.value ?? '') : '', 'aria-label': ariaLabel, placeholder, spellcheck: 'false',
    oninput: (e) => argLens.set(literal(e.target.value)),
  });
}

/** Argumento booleano no construtor de condições (o que ele não representa cai no editor de valor). */
function conditionArgument(props, argLens, title) {
  const toGroup = (spec) => (spec ? fromValueSpec(spec) : group());
  try {
    toGroup(argLens.get());
  } catch {
    return valueEditor({ ...props, lens: argLens, operators: props.operators });
  }

  if (!conditionEditorImpl) return h('p', { class: 'warning' }, 'Editor de condições indisponível.');
  const groupLens = {
    get: () => {
      try {
        return toGroup(argLens.get());
      } catch {
        return group();
      }
    },
    set: (g) => argLens.set(toValueSpec(g) ?? null),
  };
  return conditionEditorImpl({ ...props, lens: groupLens, title });
}

// ---------------------------------------------------------------- campo de origem e constante

/**
 * Seletor de campo de origem que também aceita arrastar da árvore de origem.
 * fields: [{ path, label, scope? }] — scope 'root' = campo da raiz dentro de um "for each" (ADR-0020).
 */
export function fieldPicker({ lens, fields, label }, spec, toSpec = field) {
  const current = fieldKey(spec);
  const options = [{ value: '', label: '— escolha um campo —' }, ...fields.map((f) => ({ value: fieldKey(f), label: f.label }))];
  if (current && !fields.some((f) => fieldKey(f) === current)) options.push({ value: current, label: `${current} (fora dos campos de origem)` });

  const picker = searchSelect({
    'aria-label': `${label ?? 'Valor'}: campo de origem`,
    class: 'drop-target',
    onchange: (e) => {
      const chosen = fieldFromKey(e.target.value);
      lens.set(toSpec(chosen.path, chosen.scope));
    },
  }, options, current);

  picker.addEventListener('dragover', (e) => {
    if (e.dataTransfer.types.includes(DRAG_MIME)) {
      e.preventDefault();
      picker.classList.add('drop-hover');
    }
  });
  picker.addEventListener('dragleave', () => picker.classList.remove('drop-hover'));
  picker.addEventListener('drop', (e) => {
    e.preventDefault();
    picker.classList.remove('drop-hover');
    const key = e.dataTransfer.getData(DRAG_MIME);
    if (key) {
      const chosen = fieldFromKey(key);
      lens.set(toSpec(chosen.path, chosen.scope));
    }
  });
  return picker;
}

const literalType = (value) => (value === null ? 'null' : typeof value === 'number' ? 'number' : typeof value === 'boolean' ? 'boolean' : 'text');

function convert(newType, raw) {
  switch (newType) {
    case 'number': {
      const n = Number(String(raw ?? '').replace(',', '.'));
      return literal(Number.isFinite(n) ? n : 0);
    }
    case 'boolean':
      return literal(raw === true || raw === 'true');
    case 'null':
      return literal(null);
    default:
      return literal(raw === null || raw === undefined ? '' : String(raw));
  }
}

function literalEditor({ lens, label, argumentKind }, spec) {
  const value = spec?.value ?? '';
  const type = literalType(spec?.value ?? '');
  const typeOptions = [
    { value: 'text', label: 'Texto' },
    { value: 'number', label: 'Número' },
    { value: 'boolean', label: 'Sim/Não' },
    { value: 'null', label: 'Nulo' },
  ];

  const input = type === 'boolean'
    ? select({ 'aria-label': `${label ?? 'Valor'}: constante`, onchange: (e) => lens.set(literal(e.target.value === 'true')) },
      [{ value: 'true', label: 'Sim' }, { value: 'false', label: 'Não' }], String(value))
    : type === 'null'
      ? h('span', { class: 'muted' }, 'nulo')
      : h('input', {
        type: type === 'number' ? 'number' : 'text',
        step: type === 'number' ? 'any' : null,
        value: String(value),
        placeholder: argumentKind === 'Integer' ? '0' : 'valor fixo',
        'aria-label': `${label ?? 'Valor'}: constante`,
        oninput: (e) => lens.set(convert(literalType(lens.get()?.value ?? ''), e.target.value)),
      });

  return [
    select({
      'aria-label': `${label ?? 'Valor'}: tipo da constante`,
      onchange: (e) => lens.set(convert(e.target.value, lens.get()?.value)),
    }, typeOptions, type),
    input,
  ];
}
