// Comparação visual de XML gerado × esperado. A decisão "igual/diferente" é do
// serviço (comparação semântica, POST /v1/design/test); aqui só se formata os
// dois documentos do mesmo jeito e se aponta as linhas diferentes, para o autor
// achar a diferença. Módulo puro.

const TOKEN = /<!--[\s\S]*?-->|<!\[CDATA\[[\s\S]*?\]\]>|<\?[\s\S]*?\?>|<[^>]+>|[^<]+/g;

/** Um elemento por linha, com recuo de 2 espaços; `<a>texto</a>` fica numa linha só. */
export function formatXml(xml) {
  const tokens = String(xml ?? '').match(TOKEN) ?? [];
  const lines = [];
  let depth = 0;
  for (let i = 0; i < tokens.length; i++) {
    const token = tokens[i];
    if (!token.startsWith('<')) {
      const text = token.trim();
      if (text) lines.push('  '.repeat(depth) + text);
      continue;
    }

    if (token.startsWith('</')) {
      depth = Math.max(0, depth - 1);
      lines.push('  '.repeat(depth) + token);
    } else if (token.startsWith('<?') || token.startsWith('<!') || token.endsWith('/>')) {
      lines.push('  '.repeat(depth) + token);
    } else {
      // <a>texto</a> numa linha
      const text = tokens[i + 1];
      const close = tokens[i + 2];
      if (text !== undefined && !text.startsWith('<') && close?.startsWith('</')) {
        lines.push('  '.repeat(depth) + token + text.trim() + close);
        i += 2;
      } else {
        lines.push('  '.repeat(depth) + token);
        depth++;
      }
    }
  }

  return lines.join('\n');
}

/**
 * Diferença por linhas (LCS): [{ type: 'same'|'removed'|'added', text }].
 * removed = só no esperado; added = só no gerado. Documentos muito grandes
 * caem na comparação linha a linha (sem alinhamento).
 */
export function diffLines(expected, generated, maxCells = 4_000_000) {
  const a = String(expected ?? '').split('\n');
  const b = String(generated ?? '').split('\n');
  if (a.length * b.length > maxCells) {
    const out = [];
    for (let i = 0; i < Math.max(a.length, b.length); i++) {
      if (a[i] === b[i]) out.push({ type: 'same', text: a[i] });
      else {
        if (a[i] !== undefined) out.push({ type: 'removed', text: a[i] });
        if (b[i] !== undefined) out.push({ type: 'added', text: b[i] });
      }
    }

    return out;
  }

  const n = a.length;
  const m = b.length;
  const table = Array.from({ length: n + 1 }, () => new Uint32Array(m + 1));
  for (let i = n - 1; i >= 0; i--) {
    for (let j = m - 1; j >= 0; j--) {
      table[i][j] = a[i] === b[j] ? table[i + 1][j + 1] + 1 : Math.max(table[i + 1][j], table[i][j + 1]);
    }
  }

  const out = [];
  let i = 0;
  let j = 0;
  while (i < n && j < m) {
    if (a[i] === b[j]) {
      out.push({ type: 'same', text: a[i] });
      i++;
      j++;
    } else if (table[i + 1][j] >= table[i][j + 1]) {
      out.push({ type: 'removed', text: a[i++] });
    } else {
      out.push({ type: 'added', text: b[j++] });
    }
  }

  while (i < n) out.push({ type: 'removed', text: a[i++] });
  while (j < m) out.push({ type: 'added', text: b[j++] });
  return out;
}

export const diffStats = (diff) => ({
  added: diff.filter((d) => d.type === 'added').length,
  removed: diff.filter((d) => d.type === 'removed').length,
});
