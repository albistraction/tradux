// Árvores como listas planas para a tela: busca, filtro "só obrigatórios
// pendentes", recolher/expandir e a ordem de navegação pelo teclado (padrão
// ARIA de árvore com aria-level/posinset/setsize). Módulo puro.

export const normalizeQuery = (text) => String(text ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().trim();

const PENDING = new Set(['missing', 'blocked']);

/**
 * Linhas visíveis de uma árvore: [{ node, level, posinset, setsize, hasChildren, expanded, match }].
 * options: { childrenOf(node), keyOf(node), collapsed: Set de chaves, query, onlyPending, status (Map) }.
 * Com busca ou filtro ativos, mostra os nós que atendem e seus ancestrais (sempre expandidos).
 */
export function visibleRows(root, options) {
  const { childrenOf = (n) => n.children ?? [], keyOf = (n) => n.path, collapsed = new Set(), query = '', onlyPending = false, status } = options;
  const q = normalizeQuery(query);
  const filtering = Boolean(q) || onlyPending;
  const matches = (node) => (!q || normalizeQuery(node.name).includes(q)) && (!onlyPending || PENDING.has(status?.get(keyOf(node))));

  // Quais nós ficam (atendem, ou têm descendente que atende).
  const keep = new Map();
  const mark = (node) => {
    const kids = childrenOf(node);
    let any = false;
    for (const child of kids) any = mark(child) || any;
    const self = matches(node);
    const kept = !filtering || self || any;
    keep.set(node, { kept, self });
    return kept && (self || any);
  };
  mark(root);

  const rows = [];
  const walk = (nodes, level) => {
    const shown = nodes.filter((n) => keep.get(n)?.kept);
    shown.forEach((node, i) => {
      const kids = childrenOf(node);
      const hasChildren = kids.length > 0;
      const expanded = hasChildren && (filtering || !collapsed.has(keyOf(node)));
      rows.push({ node, level, posinset: i + 1, setsize: shown.length, hasChildren, expanded, match: filtering && keep.get(node).self && Boolean(q) });
      if (expanded) walk(kids, level + 1);
    });
  };
  walk([root], 1);
  return rows;
}

/** Caminhos pendentes (obrigatórios sem mapeamento) na ordem do documento. */
export function pendingPaths(root, status) {
  const out = [];
  const walk = (node) => {
    if (PENDING.has(status.get(node.path)) && node.kind !== 'Group') out.push(node.path);
    (node.children ?? []).forEach(walk);
  };
  walk(root);
  return out;
}

/** Próximo pendente depois de `fromPath` (volta ao início); null se não houver. */
export function nextPending(root, status, fromPath, direction = 1) {
  const pending = pendingPaths(root, status);
  if (pending.length === 0) return null;
  const order = [];
  const walk = (node) => {
    order.push(node.path);
    (node.children ?? []).forEach(walk);
  };
  walk(root);
  const position = fromPath ? order.indexOf(fromPath) : -1;
  const ranked = pending.map((p) => order.indexOf(p));
  if (direction > 0) {
    const next = ranked.find((r) => r > position);
    return order[next ?? ranked[0]];
  }

  const previous = [...ranked].reverse().find((r) => r < position);
  return order[previous ?? ranked[ranked.length - 1]];
}

/** Chaves dos ancestrais de um nó (para expandir até ele), inclusive grupos transparentes. */
export function ancestorKeys(root, targetKey, { childrenOf = (n) => n.children ?? [], keyOf = (n) => n.path } = {}) {
  const trail = [];
  const walk = (node) => {
    if (keyOf(node) === targetKey) return true;
    trail.push(keyOf(node));
    for (const child of childrenOf(node)) if (walk(child)) return true;
    trail.pop();
    return false;
  };
  return walk(root) ? trail : [];
}

/** [início, fim) do trecho buscado no nome, ou null. */
export function matchRange(name, query) {
  const q = String(query ?? '').trim().toLowerCase();
  if (!q) return null;
  const i = String(name ?? '').toLowerCase().indexOf(q);
  return i < 0 ? null : [i, i + q.length];
}

/** Próximo índice para as teclas da árvore; null = tecla não é de navegação. */
export function navigate(rows, index, key) {
  switch (key) {
    case 'ArrowDown': return Math.min(rows.length - 1, index + 1);
    case 'ArrowUp': return Math.max(0, index - 1);
    case 'Home': return 0;
    case 'End': return rows.length - 1;
    case 'ArrowLeft': {
      const row = rows[index];
      if (row?.expanded) return index; // o chamador recolhe
      for (let i = index - 1; i >= 0; i--) if (rows[i].level < row.level) return i;
      return index;
    }
    case 'ArrowRight': {
      const row = rows[index];
      if (row?.hasChildren && row.expanded) return Math.min(rows.length - 1, index + 1);
      return index; // o chamador expande
    }
    default: return null;
  }
}

/** Busca por digitação: próxima linha cujo nome começa com o texto, a partir da atual. */
export function typeahead(rows, index, text) {
  const t = normalizeQuery(text);
  if (!t) return index;
  for (let k = 1; k <= rows.length; k++) {
    const i = (index + k) % rows.length;
    if (normalizeQuery(rows[i].node.name).replace(/^[@$]/, '').startsWith(t)) return i;
  }

  return index;
}
