// Regra do campo de destino selecionado, lida como frase: "<campo> recebe …",
// "se ficar vazio, usar …", "aplicar somente se …". Blocos repetíveis:
// "para cada item de <lista> … onde … ordenado por … quando a lista estiver
// vazia …". Lê e grava pela lente do mapeamento (lens.js).

import { h, select } from './dom.js';
import { searchSelect } from './searchSelect.js';
import { icon } from './icons.js';
import { prop } from './lens.js';
import { valueEditor } from './valueEditor.js';
import { conditionEditor } from './conditionEditor.js';
import { field, literal, operator, describe } from '../model/ruleNodes.js';
import { group, clause } from '../model/conditions.js';
import { isRepeatable, withCollection } from '../model/draft.js';
import { OPERATOR } from '../model/operators.js';

const modeOf = (entry) => {
  if (!entry?.value) return 'none';
  if (entry.value.kind === 'operator' && entry.value.name === OPERATOR.omit) return 'omit';
  if (entry.value.kind === 'operator' && entry.value.name === OPERATOR.setNull) return 'null';
  return 'value';
};

const SCALAR = { String: 'texto', Decimal: 'decimal', Integer: 'inteiro', Date: 'data', DateTime: 'data e hora', YearMonth: 'ano-mês', Boolean: 'sim/não' };

function facts(node) {
  const list = [];
  if (node.kind === 'Scalar') list.push(SCALAR[node.scalarType] ?? node.scalarType);
  list.push(node.minOccurs >= 1 ? 'obrigatório' : 'opcional');
  if (node.kind === 'Complex' && isRepeatable(node)) list.push(node.maxOccurs == null ? 'repete (0..n)' : `repete (até ${node.maxOccurs})`);
  if (node.nillable) list.push('aceita nulo');
  if (node.defaultValue != null) list.push(`padrão do XSD: ${node.defaultValue}`);
  return h('div', { class: 'facts' }, list.map((f) => h('span', { class: 'badge' }, f)));
}

/**
 * props: { node, lens, onRemoveBlock(), onMapFrom(anchor), fields, listFields, itemFields, itemFieldsOf, operators, lookupTableNames,
 *          referenceTables, scopeLabel, chain, parentBlockMissing, itemScalars [{ path, name, relative }] }
 */
export function rulePanel(props) {
  const { node } = props;
  if (!node) {
    return h('div', { class: 'empty' },
      h('strong', {}, 'Nenhum campo de destino selecionado'),
      h('span', {}, 'Escolha um campo na árvore de destino para ver e montar a regra dele. Use "Só obrigatórios pendentes" para ir direto ao que falta.'));
  }

  const header = h('header', { class: 'rule-header' },
    h('h3', {}, node.name),
    h('code', { class: 'path' }, node.path),
    facts(node),
    props.onAskAssistant && node.mappable !== false && !node.signedByCaller && node.kind !== 'Group'
      && (node.kind === 'Scalar' || props.repeatable)
      && h('button', { type: 'button', class: 'sm quiet ask-claude', id: 'btn-ask-claude', onclick: props.onAskAssistant }, icon('wand', 'sm'), 'Sugerir com o Claude'),
    props.chain?.length > 0 && !props.parentBlockMissing && h('div', { class: 'scope-line', role: 'note' },
      icon('repeat', 'sm'), `Dentro da repetição: os campos são lidos de cada item de ${props.chain[props.chain.length - 1]}.`));

  if (props.parentBlockMissing) {
    return h('div', { class: 'rule-panel' }, header, h('p', { class: 'banner warning' },
      'Este campo está dentro de um bloco repetível que ainda não tem lista de origem. Selecione o bloco acima dele e escolha a lista.'));
  }

  if (node.signedByCaller) {
    return h('div', { class: 'rule-panel' }, header, h('p', { class: 'hint' }, 'Assinatura digital: quem chama o serviço assina o XML convertido. Não entra no DE-PARA.'));
  }

  if (!node.mappable) {
    return h('div', { class: 'rule-panel' }, header, h('p', { class: 'hint' },
      'Conteúdo livre do XSD (ex.: xs:any) ou grupo vazio: o serviço não gera este nó. Ele aparece para consulta.'));
  }

  if (node.kind === 'Group') {
    return h('div', { class: 'rule-panel' }, header, h('p', { class: 'hint' }, `Grupo ${node.contentModel ?? ''} sem elemento próprio: mapeie os campos dentro dele.`));
  }

  if (node.kind === 'Scalar') return h('div', { class: 'rule-panel' }, header, scalarRule(props));
  if (isRepeatable(node)) return h('div', { class: 'rule-panel' }, header, forEachRule(props));

  return h('div', { class: 'rule-panel' }, header, h('p', { class: 'hint' },
    node.minOccurs >= 1
      ? 'Elemento obrigatório que agrupa outros campos: é gerado sempre, com os campos mapeados dentro dele.'
      : 'Elemento opcional que agrupa outros campos: é gerado quando algum campo dentro dele tem origem.'));
}

// Linha da regra no formato de formulário: rótulo à esquerda, conteúdo à direita.
const ruleRow = (label, ...content) => h('div', { class: 'rule-row' }, h('div', { class: 'rule-label' }, label), h('div', { class: 'rule-cell' }, ...content));

const EXTRA_KINDS = (node, mode) => [
  { value: 'none', label: 'Sem origem' },
  // Omitir só faz sentido em tag opcional: numa obrigatória, o XSD de destino reprova.
  ...(node.minOccurs < 1 || mode === 'omit' ? [{ value: 'omit', label: 'Omitir o elemento' }] : []),
  ...(node.nillable || mode === 'null' ? [{ value: 'null', label: 'Nulo (xsi:nil)' }] : []),
];

function scalarRule(props) {
  const { lens, fields, node } = props;
  const entry = lens.get();
  const mode = modeOf(entry);

  const setMode = (newMode) => {
    switch (newMode) {
      case 'none': lens.set(null); break;
      case 'omit': lens.set({ value: operator(OPERATOR.omit) }); break;
      case 'null': lens.set({ value: operator(OPERATOR.setNull) }); break;
      case 'literal': lens.set({ ...(lens.get() ?? {}), value: literal('') }); break;
      case 'param': lens.set({ ...(lens.get() ?? {}), value: operator('param', [literal('')]) }); break;
      case 'operator': lens.set({ ...(lens.get() ?? {}), value: operator('', []) }); break;
      default: lens.set({ ...(lens.get() ?? {}), value: field(fields[0]?.path ?? '') });
    }
  };

  const valueLens = prop(lens, 'value');
  const defaultLens = prop(lens, 'defaultValue');
  const conditionLens = prop(lens, 'condition');
  const extraKinds = EXTRA_KINDS(node, mode);

  if (mode === 'none') {
    return h('div', { class: 'rule' },
      h('div', { class: 'empty' },
        h('strong', {}, `${node.name} ainda não tem origem`),
        h('span', {}, 'Arraste um campo da origem para cá, clique num campo de origem ou pressione M para buscar.'),
        h('div', { class: 'row' },
          h('button', { type: 'button', class: 'primary sm', id: 'btn-map-from', onclick: (e) => props.onMapFrom?.(e.currentTarget) }, icon('search', 'sm'), 'Mapear de…'),
          h('button', { type: 'button', class: 'sm', onclick: () => setMode('value') }, 'Montar uma regra'))));
  }

  const formula = mode === 'value' && entry.value && !(entry.value.kind === 'operator' && !entry.value.name)
    ? describe(entry.defaultValue ? operator(OPERATOR.setDefault, [entry.value, entry.defaultValue]) : entry.value) : null;

  return h('div', { class: 'rule rule-grid' },
    ruleRow('Valor',
      mode === 'value'
        ? valueEditor({ ...props, lens: valueLens, label: 'Valor', extraKinds, onExtraKind: setMode })
        : select({ id: 'rule-mode', 'aria-label': 'Valor: tipo', onchange: (e) => setMode(e.target.value) },
          [{ value: 'field', label: 'Campo de origem' }, { value: 'literal', label: 'Constante' }, { value: 'param', label: 'Parâmetro da requisição' }, { value: 'operator', label: 'Transformação' }, ...extraKinds], mode)),
    mode === 'value' && entry.defaultValue && ruleRow('Se vazio',
      valueEditor({ ...props, lens: defaultLens, label: 'Padrão', depth: 5 }),
      h('button', { type: 'button', class: 'link danger', onclick: () => defaultLens.set(undefined) }, 'remover')),
    entry.condition && ruleRow('Somente se',
      conditionEditor({ ...props, lens: conditionLens, title: 'Condição do mapeamento' }),
      h('button', { type: 'button', class: 'link danger', onclick: () => conditionLens.set(undefined) }, 'remover condição')),
    formula && ruleRow('Fórmula', h('code', { class: 'formula' }, formula)),
    h('div', { class: 'rule-actions' },
      mode === 'value' && !entry.defaultValue && h('button', { type: 'button', class: 'link', onclick: () => defaultLens.set(literal('')) }, icon('plus', 'sm'), 'Valor se vazio'),
      !entry.condition && h('button', { type: 'button', class: 'link', onclick: () => conditionLens.set(group(undefined, [clause()])) }, icon('plus', 'sm'), 'Somente se…'),
      h('span', { class: 'grow' }),
      h('button', { type: 'button', class: 'quiet sm danger-text', title: 'Remover o mapeamento deste campo', onclick: () => lens.set(null) }, icon('trash', 'sm'), 'Remover')));
}

function forEachRule(props) {
  const { lens, listFields, itemFields, node } = props;
  const forEach = lens.get()?.forEach;
  const forEachLens = prop(lens, 'forEach');

  if (!forEach) {
    return h('div', { class: 'rule' },
      h('div', { class: 'empty' },
        h('strong', {}, `${node.name} se repete`),
        h('span', {}, 'Gere um elemento para cada item de uma lista da origem. Também dá para arrastar a lista da árvore de origem até esta linha.'),
        h('button', {
          type: 'button', class: 'primary sm',
          // Lista primeiro; objeto só como objeto único (ADR-0020).
          onclick: () => {
            const first = listFields.find((f) => !f.single) ?? listFields[0];
            lens.set({ forEach: withCollection(null, first?.path ?? '', first?.single) });
          },
        }, icon('repeat', 'sm'), 'Repetir para cada item de uma lista')));
  }

  const collectionOptions = [{ value: '', label: listFields.length ? '— escolha a lista —' : '(nenhuma lista neste escopo)' },
    ...listFields.map((f) => ({ value: f.path, label: f.label }))];
  const chooseCollection = (path) => forEachLens.set(withCollection(forEachLens.get(), path, listFields.find((f) => f.path === path)?.single));
  const filterLens = prop(forEachLens, 'filter');
  const whenEmptyLens = prop(forEachLens, 'whenEmpty');

  return h('div', { class: 'rule rule-grid' },
    ruleRow(h('span', { title: 'Os campos dentro desta repetição são lidos de cada item. "$index" é a posição do item (0, 1, 2…); em lista de valores simples, "$value" é o valor.' }, 'Para cada item de'),
      searchSelect({ id: 'collection-path', 'aria-label': 'Coleção de origem', onchange: (e) => chooseCollection(e.target.value) }, collectionOptions, forEach.collectionPath),
      forEach.singleObject && h('p', { class: 'hint' }, 'A origem é um objeto único: gera uma ocorrência (se vier uma lista, uma por item).'),
),
    forEach.filter && ruleRow('Só os itens',
      conditionEditor({ ...props, fields: itemFields, lens: filterLens, title: 'Filtro da repetição' }),
      h('button', { type: 'button', class: 'link danger', onclick: () => filterLens.set(undefined) }, 'remover filtro')),
    ruleRow('Ordenar por',
      searchSelect({
        id: 'order-by', 'aria-label': 'Ordenar por',
        onchange: (e) => prop(forEachLens, 'orderBy').set(e.target.value ? field(e.target.value) : undefined),
      }, [{ value: '', label: 'ordem original' }, ...itemFields.filter((f) => !f.scope).map((f) => ({ value: f.path, label: f.label }))], forEach.orderBy?.path ?? '')),
    whenEmptySection(props, forEach, whenEmptyLens),
    h('div', { class: 'rule-actions' },
      !forEach.filter && h('button', { type: 'button', class: 'link', disabled: !forEach.collectionPath, onclick: () => filterLens.set(group(undefined, [clause()])) }, icon('plus', 'sm'), 'Filtrar itens'),
      h('span', { class: 'grow' }),
      h('button', { type: 'button', class: 'quiet sm danger-text', onclick: () => props.onRemoveBlock(), title: 'Remove a repetição e os mapeamentos dentro dela' }, icon('trash', 'sm'), 'Remover repetição')));
}

/** "Quando a lista estiver vazia: emitir um item com…" — campos do item lidos no escopo do pai. */
function whenEmptySection(props, forEach, whenEmptyLens) {
  const entries = forEach.whenEmpty ?? {};
  const defined = Object.keys(entries);
  const scalars = props.itemScalars ?? [];
  if (!forEach.collectionPath) return null;
  if (defined.length === 0 && !props.whenEmptyOpen) {
    return h('div', { class: 'rule-section' },
      h('div', {}, h('button', { type: 'button', class: 'link', onclick: () => props.onWhenEmptyOpen?.(true) }, '+ quando a lista estiver vazia: emitir um item com…')));
  }

  const setEntry = (path, entry) => {
    const next = { ...(whenEmptyLens.get() ?? {}) };
    if (entry) next[path] = entry;
    else delete next[path];
    whenEmptyLens.set(Object.keys(next).length ? next : undefined);
  };
  const available = scalars.filter((s) => !defined.includes(s.path));

  return h('div', { class: 'rule-section', role: 'group', 'aria-label': 'Quando a lista estiver vazia' },
    h('span', { class: 'phrase' }, 'Quando a lista estiver vazia (depois do filtro): emitir um item com'),
    h('p', { class: 'hint' }, 'Estes valores são lidos fora da lista (mesmos campos do bloco acima), não de um item.'),
    defined.map((path) => {
      const scalar = scalars.find((s) => s.path === path);
      const valueLens = { get: () => (whenEmptyLens.get() ?? {})[path]?.value, set: (v) => setEntry(path, v ? { value: v } : null) };
      return h('div', { class: 'block' },
        h('div', { class: 'block-head' },
          h('strong', {}, scalar?.relative ?? path),
          h('button', { type: 'button', class: 'link danger', 'aria-label': `Remover ${scalar?.relative ?? path} do item vazio`, onclick: () => setEntry(path, null) }, 'remover')),
        valueEditor({ ...props, fields: props.fields, lens: valueLens, label: `Lista vazia: ${scalar?.name ?? path}` }));
    }),
    available.length > 0 && searchSelect({
      'aria-label': 'Acrescentar campo ao item da lista vazia',
      onchange: (e) => { if (e.target.value) setEntry(e.target.value, { value: literal('') }); },
    }, [{ value: '', label: '+ campo do item…' }, ...available.map((s) => ({ value: s.path, label: s.relative }))], ''),
    defined.length === 0 && h('button', { type: 'button', class: 'link', onclick: () => props.onWhenEmptyOpen?.(false) }, 'cancelar'));
}
