// Árvores de origem e de destino: listas planas com o padrão ARIA de árvore
// (role=tree/treeitem, aria-level/posinset/setsize/expanded/selected) e foco
// móvel — um Tab entra na árvore, as setas navegam, →/← expandem e recolhem,
// digitar procura pelo nome, Enter escolhe. Cor nunca sozinha: todo estado
// tem ícone e texto (visível ou para leitor de tela).

import { h, css } from './dom.js';
import { icon } from './icons.js';
import { DRAG_MIME } from './valueEditor.js';
import { isRepeatable, summarize } from '../model/draft.js';
import { TYPE_LABEL } from '../model/sourceTree.js';
import { visibleRows, navigate, typeahead, matchRange } from '../model/treeView.js';
import { lineageKey } from '../model/lineage.js';

// ---------------------------------------------------------------- comportamento comum

function nameWithMatch(name, query) {
  const range = matchRange(name, query);
  if (!range) return name;
  return [name.slice(0, range[0]), h('mark', {}, name.slice(range[0], range[1])), name.slice(range[1])];
}

/**
 * Liga o teclado e o foco móvel a um contêiner role=tree.
 * rows: [{ key, row (do treeView), element }]; onToggle(key, expand); onActivate(entry).
 */
function wireTree(container, entries, { focusKey, onToggle, onActivate, onFocusKey }) {
  if (entries.length === 0) return;
  const start = Math.max(0, entries.findIndex((e) => e.key === focusKey));
  entries.forEach((e, i) => e.element.setAttribute('tabindex', i === start ? '0' : '-1'));
  const rows = entries.map((e) => e.row);
  let buffer = '';
  let bufferTimer;

  const focusAt = (i) => {
    const entry = entries[i];
    if (!entry) return;
    entries.forEach((e) => e.element.setAttribute('tabindex', '-1'));
    entry.element.setAttribute('tabindex', '0');
    entry.element.focus();
    entry.element.scrollIntoView({ block: 'nearest' });
    onFocusKey?.(entry.key);
  };

  container.addEventListener('keydown', (e) => {
    const index = entries.findIndex((x) => x.element === document.activeElement);
    if (index < 0 || e.altKey || e.ctrlKey || e.metaKey) return;
    const entry = entries[index];
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      onActivate(entry);
      return;
    }

    if (e.key === 'ArrowRight' && entry.row.hasChildren && !entry.row.expanded) {
      e.preventDefault();
      onToggle(entry.key, true);
      return;
    }

    if (e.key === 'ArrowLeft' && entry.row.expanded) {
      e.preventDefault();
      onToggle(entry.key, false);
      return;
    }

    const next = navigate(rows, index, e.key);
    if (next !== null) {
      e.preventDefault();
      focusAt(next);
      return;
    }

    if (e.key.length === 1 && /\S/.test(e.key) && e.key !== '/' && !(e.key.toLowerCase() === 'm' && buffer === '')) {
      buffer += e.key;
      clearTimeout(bufferTimer);
      bufferTimer = setTimeout(() => { buffer = ''; }, 700);
      focusAt(typeahead(rows, index, buffer));
    }
  });
}

const twisty = (row, onToggle, key) => h('span', {
  class: 'twisty',
  onclick: (e) => {
    if (!row.hasChildren) return;
    e.stopPropagation();
    onToggle(key, !row.expanded);
  },
}, row.hasChildren ? icon(row.expanded ? 'chevronDown' : 'chevronRight', 'sm') : null);

// ---------------------------------------------------------------- origem

/**
 * Árvore de origem do escopo atual (+ campos da raiz quando o destino está num "for each").
 * props: { scope, rootScope (null fora de "for each"), chain, collapsed, query, focusKey, sourceKey,
 *          usage (Map), compatible(node) → { ok, reason }, onPick(path, node, scope), onSelectSource(key, node, scope),
 *          onToggle(key, expand), onFocusKey(key), onHover(key|null) }
 */
export function sourceTree(props) {
  const { scope, rootScope, chain = [], collapsed, query, focusKey, sourceKey, usage, compatible } = props;
  if (!scope) {
    return h('div', { class: 'empty' },
      h('strong', {}, 'Sem campos de origem'),
      h('span', {}, 'Carregue o XSD de origem para ver os campos do XML de entrada.'));
  }

  const entries = [];
  const container = h('div', { class: 'tree', role: 'tree', 'aria-label': 'Campos de origem', 'aria-multiselectable': 'false' });

  const addRows = (rootNode, keyPrefix, fieldScope, levelOffset) => {
    const childrenOf = (n) => (n.type === 'object' || n === rootNode ? n.children ?? [] : []);
    const rows = visibleRows(rootNode, { childrenOf, keyOf: (n) => keyPrefix + (n.path || '(raiz)'), collapsed, query }).slice(1);
    for (const row of rows) {
      const node = row.node;
      const key = keyPrefix + node.path;
      const lineage = fieldScope === 'root' ? lineageKey([], node.path, 'root') : lineageKey(chain, node.path);
      const verdict = compatible(node, fieldScope);
      const isObject = node.type === 'object';
      const usedBy = usage.get(lineage) ?? [];
      const draggable = !isObject;
      const element = h('div', {
        class: `tree-row source-field type-${node.type}${isObject ? ' is-object' : ''}${usedBy.length ? ' used' : ''}${sourceKey === lineage ? ' highlight' : ''}`,
        role: 'treeitem',
        'aria-level': row.level - 1 + levelOffset,
        'aria-posinset': row.posinset,
        'aria-setsize': row.setsize,
        'aria-expanded': row.hasChildren ? String(row.expanded) : null,
        'aria-disabled': verdict.ok ? null : 'true',
        'aria-selected': sourceKey === lineage ? 'true' : 'false',
        'data-key': key,
        'data-lineage': lineage,
        draggable: draggable ? 'true' : null,
        title: verdict.ok ? (draggable ? 'Arraste para um campo de destino, ou Enter/clique para mapear no destino selecionado' : null) : verdict.reason,
        onclick: () => activate(),
        onmouseenter: () => props.onHover?.(lineage, true),
        onmouseleave: () => props.onHover?.(lineage, false),
        ondragstart: (e) => {
          e.dataTransfer.setData(DRAG_MIME, fieldScope === 'root' ? `root:${node.path}` : node.path);
          e.dataTransfer.setData('text/plain', node.path);
          e.dataTransfer.effectAllowed = 'copy';
          element.classList.add('dragging');
        },
        ondragend: () => element.classList.remove('dragging'),
      },
      twisty(row, props.onToggle, key),
      h('span', { class: 'name' }, nameWithMatch(node.name, query)),
      h('span', { class: 'meta' }, TYPE_LABEL[node.type] ?? node.type),
      usedBy.length > 0 && h('span', { class: 'visually-hidden' }, `, usado em ${usedBy.length} destino(s)`),
      !verdict.ok && h('span', { class: 'visually-hidden' }, `, ${verdict.reason}`));
      css(element, { '--level': row.level - 1 + levelOffset });

      function activate() {
        if (isObject && row.hasChildren) {
          props.onToggle(key, !row.expanded);
          return;
        }

        props.onSelectSource(lineage, node, fieldScope);
        if (verdict.ok) props.onPick(node.path, node, fieldScope);
        else props.onRefresh?.();
      }

      entries.push({ key, row: { ...row, level: row.level - 1 + levelOffset }, element, activate });
      container.append(element);
    }

    return rows.length;
  };

  const count = addRows(scope, '', null, 1);
  if (count === 0) container.append(h('p', { class: 'empty' }, query ? 'Nenhum campo com esse nome neste escopo.' : 'Este escopo não tem campos.'));
  if (rootScope) {
    container.append(h('div', { class: 'scope-line', role: 'presentation' }, icon('info', 'sm'), 'Campos da raiz da entrada (lidos uma vez, não por item)'));
    addRows(rootScope, 'root:', 'root', 1);
  }

  wireTree(container, entries, { focusKey, onToggle: props.onToggle, onFocusKey: props.onFocusKey, onActivate: (entry) => entry.activate() });
  return container;
}

// ---------------------------------------------------------------- destino

const STATUS = {
  mapped: { icon: 'checkCircle', label: 'mapeado', css: 'ok' },
  missing: { icon: 'alertCircle', label: 'obrigatório sem origem', css: 'missing' },
  incomplete: { icon: 'alertCircle', label: 'regra incompleta: falta escolher um argumento', css: 'missing' },
  optional: { icon: 'circle', label: 'opcional', css: 'optional' },
  default: { icon: 'circle', label: 'obrigatório com valor padrão do schema', css: 'optional' },
  container: { icon: null, label: 'grupo de campos', css: 'container' },
  unsupported: { icon: 'slash', label: 'conteúdo livre (ex.: xs:any): o serviço não gera este nó', css: 'unsupported' },
  blocked: { icon: 'slash', label: 'obrigatório com conteúdo livre (ex.: xs:any): o serviço não gera este nó', css: 'missing' },
  signature: { icon: 'pen', label: 'assinatura: quem chama o serviço assina o XML convertido', css: 'optional' },
  inactive: { icon: 'slash', label: 'mapeado, mas ignorado: o bloco repetível acima não tem lista de origem', css: 'inactive' },
};

const CHANGE_LABEL = { Remap: 'mudou: remapear', Map: 'novo: mapear', Review: 'mudou: revisar', Info: 'mudou' };

/**
 * Árvore de destino. props: { root, mappings, status (Map), diagnosticsByPath (Map), changes (Map), chips (Map caminho → chip),
 *   selectedPath, collapsed, query, onlyPending, focusKey, onSelect(path), onDrop(path, sourceKey), onToggle(key, expand),
 *   onFocusKey(key), onChipHover(lineageKey, on), chipKey(path) → lineage key }
 */
export function destinationTree(props) {
  const { root, mappings, status, diagnosticsByPath, changes = new Map(), chips, selectedPath, collapsed, query, onlyPending } = props;
  const rows = visibleRows(root, { collapsed, query, onlyPending, status });
  const container = h('div', { class: 'tree', role: 'tree', 'aria-label': 'Campos de destino' });
  const entries = [];

  if (rows.length <= 1 && (query || onlyPending)) {
    container.append(h('div', { class: 'empty' },
      h('strong', {}, onlyPending ? 'Nenhum campo obrigatório pendente' : 'Nenhum campo com esse nome'),
      h('span', {}, onlyPending ? 'Todos os obrigatórios têm origem. Desligue o filtro para ver a árvore inteira.' : 'Confira a grafia ou limpe a busca.')));
  }

  for (const row of rows) {
    const node = row.node;
    const nodeStatus = STATUS[status.get(node.path)] ?? STATUS.optional;
    const diagnostics = diagnosticsByPath.get(node.path) ?? [];
    const group = node.kind === 'Group';
    const repeatable = node.kind === 'Complex' && isRepeatable(node) && node !== root;
    const accepts = node.mappable && (node.kind === 'Scalar' || repeatable);
    const entry = mappings[node.path];
    const chip = chips.get(node.path);
    const summary = summarize(entry);
    const simpleField = entry?.value?.kind === 'field' && !entry.condition && !entry.defaultValue;
    const selected = node.path === selectedPath && !group;

    const element = h('div', {
      class: `tree-row dest-node status-${nodeStatus.css}${group ? ' is-group' : ''}${selected ? ' selected' : ''}${diagnostics.length ? ' has-errors' : ''}`,
      role: 'treeitem',
      'aria-level': row.level,
      'aria-posinset': row.posinset,
      'aria-setsize': row.setsize,
      'aria-expanded': row.hasChildren ? String(row.expanded) : null,
      'aria-selected': selected ? 'true' : 'false',
      'aria-current': selected ? 'true' : null,
      'data-key': node.path,
      onclick: () => activate(),
    },
    twisty(row, props.onToggle, node.path),
    h('span', { class: 'status-icon' }, nodeStatus.icon ? icon(nodeStatus.icon, 'sm') : null),
    h('span', { class: 'name' }, nameWithMatch(group ? `(${node.contentModel ?? 'grupo'})` : node.name, query)),
    h('span', { class: 'visually-hidden' }, `, ${nodeStatus.label}`),
    repeatable && h('span', { class: 'chip chip-scope', title: node.maxOccurs == null ? 'repete sem limite' : `repete até ${node.maxOccurs}` },
      icon('repeat', 'sm'), h('span', { class: 'text' }, node.maxOccurs == null ? '0..n' : `até ${node.maxOccurs}`)),
    chip && sourceChipElement(chip, props, node.path),
    h('span', { class: `summary${simpleField ? ' redundant' : ''}`, title: summary || null }, summary),
    h('span', { class: 'marks' },
      changes.has(node.path) && h('span', { class: `change-mark impact-${changes.get(node.path)}`, title: 'Mudança do XSD novo' }, CHANGE_LABEL[changes.get(node.path)]),
      diagnostics.length > 0 && h('span', { class: 'diag-count', title: diagnostics.map((d) => d.message).join('\n') },
        icon('alert', 'sm'), `${diagnostics.length} erro${diagnostics.length > 1 ? 's' : ''}`)));
    css(element, { '--level': row.level });

    function activate() {
      if (group) {
        if (row.hasChildren) props.onToggle(node.path, !row.expanded);
        return;
      }

      props.onSelect(node.path);
    }

    if (accepts) {
      element.addEventListener('dragover', (e) => {
        if (e.dataTransfer.types.includes(DRAG_MIME)) {
          e.preventDefault();
          element.classList.add('drop-hover');
        }
      });
      element.addEventListener('dragleave', () => element.classList.remove('drop-hover'));
      element.addEventListener('drop', (e) => {
        e.preventDefault();
        element.classList.remove('drop-hover');
        const sourceKey = e.dataTransfer.getData(DRAG_MIME);
        if (sourceKey) props.onDrop(node.path, sourceKey);
      });
    }

    entries.push({ key: node.path, row, element, activate });
    container.append(element);
  }

  wireTree(container, entries, {
    focusKey: props.focusKey ?? selectedPath,
    onToggle: props.onToggle,
    onFocusKey: props.onFocusKey,
    onActivate: (entry) => entry.activate(),
  });
  return container;
}

/** Chip de origem com o escopo de iteração explícito (cada item × raiz). */
function sourceChipElement(chip, props, path) {
  const key = props.chipKey?.(path);
  return h('span', {
    class: 'chip chip-source',
    title: chip.iterates
      ? `Gera um elemento para cada item de ${chip.source}`
      : chip.rootRef ? `${chip.source} vem da raiz da entrada: o mesmo valor em todos os itens`
        : chip.scope ? `${chip.source} de ${chip.scope.replace('cada ', 'cada item de ')}` : `${chip.source} (raiz da entrada)`,
    onmouseenter: () => key && props.onChipHover?.(key, true),
    onmouseleave: () => key && props.onChipHover?.(key, false),
  },
  chip.iterates ? icon('repeat', 'sm') : h('span', { class: 'chip-arrow', 'aria-hidden': 'true' }, '←'),
  chip.scope && h('span', { class: `chip-scope-label${chip.rootRef ? ' root' : ''}` }, chip.scope),
  h('span', { class: 'text' }, chip.iterates ? `cada ${chip.source}` : chip.source),
  chip.more > 0 && h('span', { class: 'chip-more', title: `e mais ${chip.more} campo(s) de origem` }, `+${chip.more}`));
}
