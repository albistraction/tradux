// Sugestões de mapeamento por nome e tipo, para o autor confirmar em lote.
// Nunca aplica nada sozinho: devolve candidatos com nota e motivo. Respeita o
// escopo de cada destino (dentro de um "for each", os campos do item).
// Módulo puro.

import { scopeChain, computeStatus, isRepeatable } from './draft.js';
import { scopeNode, flatten } from './sourceTree.js';

/** Nome comparável: sem acento, caixa, prefixos @/$ e separadores. */
export const normalizeName = (name) => String(name ?? '')
  .normalize('NFD').replace(/[̀-ͯ]/g, '')
  .replace(/^[@$]/, '')
  .toLowerCase()
  .replace(/[^a-z0-9]/g, '');

const tokens = (name) => String(name ?? '')
  .normalize('NFD').replace(/[̀-ͯ]/g, '')
  .replace(/^[@$]/, '')
  .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
  .toLowerCase()
  .split(/[^a-z0-9]+/)
  .filter((t) => t.length > 1);

/** 0..1: igual = 1; um contém o outro; senão, palavras em comum. */
export function nameSimilarity(a, b) {
  const na = normalizeName(a);
  const nb = normalizeName(b);
  if (!na || !nb) return 0;
  if (na === nb) return 1;
  const [short, long] = na.length <= nb.length ? [na, nb] : [nb, na];
  if (short.length >= 3 && long.includes(short)) return 0.6 + 0.3 * (short.length / long.length);
  const ta = new Set(tokens(a));
  const tb = new Set(tokens(b));
  if (ta.size === 0 || tb.size === 0) return 0;
  const common = [...ta].filter((t) => tb.has(t)).length;
  return (common / new Set([...ta, ...tb]).size) * 0.8;
}

/** Fator de compatibilidade do tipo do destino (XSD) com o tipo do campo de origem; 0 = incompatível. */
export function typeFactor(scalarType, sourceType) {
  if (sourceType === 'object' || sourceType === 'list') return 0;
  switch (scalarType) {
    case 'Date':
    case 'DateTime':
    case 'YearMonth':
      return sourceType === 'date' ? 1 : sourceType === 'text' ? 0.85 : 0.5;
    case 'Decimal':
    case 'Integer':
    case 'Int':
    case 'Long':
      return sourceType === 'number' ? 1 : sourceType === 'text' ? 0.9 : 0.5;
    default:
      return 1;
  }
}

/**
 * Sugestões para destinos escalares ainda sem mapeamento:
 * [{ destinationPath, destinationName, sourcePath, sourceType, score, required, reason }].
 */
export function suggestMappings(destRoot, mappings, sourceRoot, { threshold = 0.8 } = {}) {
  if (!destRoot || !sourceRoot) return [];
  const status = computeStatus(destRoot, mappings);
  const out = [];

  const visit = (node, insideUnconfiguredBlock) => {
    if (!node.mappable || node.signedByCaller) return;
    if (node.kind === 'Scalar') {
      if (insideUnconfiguredBlock || mappings[node.path]?.value) return;
      const chain = scopeChain(destRoot, mappings, node.path);
      if (chain.includes(null)) return;
      const scope = scopeNode(sourceRoot, chain);
      if (!scope) return;
      let best = null;
      for (const field of flatten(scope)) {
        if (field.name === '$index') continue;
        const factor = typeFactor(node.scalarType, field.type);
        if (factor === 0) continue;
        const score = nameSimilarity(node.name, field.name) * factor;
        if (score >= threshold && (!best || score > best.score)) best = { field, score };
      }

      if (best) {
        const exact = normalizeName(node.name) === normalizeName(best.field.name);
        out.push({
          destinationPath: node.path,
          destinationName: node.name,
          sourcePath: best.field.path,
          sourceType: best.field.type,
          score: Math.round(best.score * 100) / 100,
          required: status.get(node.path) === 'missing',
          reason: exact ? 'mesmo nome' : 'nome parecido',
        });
      }

      return;
    }

    const blocked = insideUnconfiguredBlock
      || (node.kind === 'Complex' && isRepeatable(node) && node !== destRoot && !mappings[node.path]?.forEach?.collectionPath);
    (node.children ?? []).forEach((child) => visit(child, blocked));
  };

  visit(destRoot, false);
  return out;
}
