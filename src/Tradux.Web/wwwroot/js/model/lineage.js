// Linhagem: de onde vem cada valor e onde cada campo de origem é usado.
// O escopo de iteração é parte da identidade do campo — "Valor" da raiz e
// "Valor" de cada item de Itens.Item são campos diferentes; confundir os dois
// (primeiro item × cada item) é erro fiscal. Módulo puro.
//
// Chave de um campo de origem: caminhos das coleções do escopo + caminho do
// campo, unidos por " › " (ex.: "Itens.Item › Descricao"); campo da raiz
// (scope 'root', ou fora de "for each") é só o caminho.

import { toValueSpec } from './conditions.js';
import { scopeChain, findDestination } from './draft.js';
import { parameterAt } from './ruleNodes.js';

export const lineageKey = (chain, path, scope) => (scope === 'root' || chain.length === 0 ? path : [...chain, path].join(' › '));

/**
 * Campos lidos por uma expressão: [{ path, scope, chain }] — `chain` é o escopo
 * em que o campo é lido (muda dentro da sub-regra de uma agregação sobre lista).
 */
export function fieldRefs(spec, chain = [], catalog = [], out = []) {
  if (!spec) return out;
  if (spec.kind === 'field') {
    if (spec.path) out.push({ path: spec.path, scope: spec.scope ?? null, chain: spec.scope === 'root' ? [] : chain });
    return out;
  }

  if (spec.kind !== 'operator') return out;
  const op = catalog.find((o) => o.name === spec.name);
  let collection = null;
  (spec.args ?? []).forEach((arg, i) => {
    const kind = op ? parameterAt(op, i).kind : undefined;
    if (kind === 'Collection' && arg?.kind === 'field') {
      collection = arg.scope === 'root' ? { chain: [], path: arg.path } : { chain, path: arg.path };
      fieldRefs(arg, chain, catalog, out);
    } else if (kind === 'ItemRule' && collection?.path) {
      fieldRefs(arg, [...collection.chain, collection.path], catalog, out);
    } else {
      fieldRefs(arg, chain, catalog, out);
    }
  });
  return out;
}

const conditionRefs = (group, chain, catalog, out) => {
  try {
    fieldRefs(toValueSpec(group), chain, catalog, out);
  } catch {
    // condição incompleta: nada a contar
  }

  return out;
};

/** Campos que um mapeamento lê, com o escopo de cada um. */
export function entryRefs(entry, chain, catalog = []) {
  const out = [];
  if (!entry) return out;
  if (entry.forEach) {
    const fe = entry.forEach;
    if (fe.collectionPath) out.push({ path: fe.collectionPath, scope: null, chain, role: 'collection' });
    const itemChain = fe.collectionPath ? [...chain, fe.collectionPath] : chain;
    if (fe.filter) conditionRefs(fe.filter, itemChain, catalog, out);
    if (fe.orderBy) fieldRefs(fe.orderBy, itemChain, catalog, out);
    for (const inner of Object.values(fe.whenEmpty ?? {})) out.push(...entryRefs(inner, chain, catalog));
    return out;
  }

  fieldRefs(entry.value, chain, catalog, out);
  fieldRefs(entry.defaultValue, chain, catalog, out);
  if (entry.condition) conditionRefs(entry.condition, chain, catalog, out);
  return out;
}

/**
 * Escopo de cada nó de destino numa passada só (o mesmo que draft.scopeChain
 * calcula nó a nó): Map(caminho → cadeia de coleções; null = bloco sem coleção).
 */
export function scopeChains(root, mappings) {
  const chains = new Map();
  const walk = (node, chain) => {
    chains.set(node.path, chain);
    const repeatableBlock = node.kind === 'Complex' && node !== root && (node.maxOccurs === null || node.maxOccurs === undefined || node.maxOccurs > 1);
    const inner = repeatableBlock ? [...chain, mappings[node.path]?.forEach?.collectionPath || null] : chain;
    for (const child of node.children ?? []) walk(child, inner);
  };
  walk(root, []);
  return chains;
}

/** Map(chave do campo de origem → [{ path, name }] destinos que o usam). */
export function sourceUsage(root, mappings, catalog = []) {
  const usage = new Map();
  for (const [path, entry] of Object.entries(mappings)) {
    const node = findDestination(root, path);
    if (!node) continue;
    const chain = scopeChain(root, mappings, path);
    if (chain.includes(null)) continue;
    const seen = new Set();
    for (const ref of entryRefs(entry, chain, catalog)) {
      const key = lineageKey(ref.chain, ref.path, ref.scope);
      if (seen.has(key)) continue;
      seen.add(key);
      if (!usage.has(key)) usage.set(key, []);
      usage.get(key).push({ path, name: node.name });
    }
  }

  return usage;
}

/**
 * Chip de origem da linha de destino: { source, more, scope, rootRef } ou null.
 * scope: texto do escopo de iteração ("cada Itens.Item") quando o campo é lido
 * dentro de um "for each"; rootRef: o campo vem da raiz embora o destino repita.
 */
export function sourceChip(entry, chain, catalog = []) {
  if (!entry) return null;
  if (entry.forEach) {
    if (!entry.forEach.collectionPath) return null;
    return { source: entry.forEach.collectionPath, more: 0, scope: chain.length ? `cada ${chain[chain.length - 1]}` : null, rootRef: false, iterates: true };
  }

  if (!entry.value) return null;
  const refs = [];
  fieldRefs(entry.value, chain, catalog, refs);
  const unique = [...new Map(refs.map((r) => [lineageKey(r.chain, r.path, r.scope), r])).values()];
  if (unique.length === 0) return null;
  const first = unique[0];
  const rootRef = chain.length > 0 && first.chain.length === 0;
  const scopeChainOfRef = first.chain;
  return {
    source: first.path,
    more: unique.length - 1,
    scope: rootRef ? 'raiz' : scopeChainOfRef.length ? `cada ${scopeChainOfRef[scopeChainOfRef.length - 1]}` : null,
    rootRef,
    iterates: false,
  };
}
