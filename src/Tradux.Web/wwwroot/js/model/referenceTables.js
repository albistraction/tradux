// Tabelas de referência da organização (ADR-0027): { name, columns[], rows[][] },
// a primeira coluna é a chave (única, não vazia). Importação de CSV/JSON,
// validação e edição imutável da grade. Módulo puro.

export const TABLE_NAME = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/;

export const emptyTable = (name = '') => ({ name, columns: ['codigo', 'descricao'], rows: [] });

const text = (v) => (v === null || v === undefined ? '' : String(v));

/** Normaliza a resposta da API (campos extras como version, updatedAtUtc ficam). */
export function tableFromApi(t) {
  const columns = (t?.columns ?? []).map(text);
  return {
    ...t,
    name: text(t?.name),
    columns,
    rows: (t?.rows ?? []).map((row) => columns.map((_, i) => text(row?.[i]))),
  };
}

/** Corpo do PUT: só nome, colunas e linhas (linhas totalmente vazias ficam de fora). */
export const tableForApi = (t) => ({
  name: t.name,
  columns: t.columns.map((c) => c.trim()),
  rows: t.rows.filter((row) => row.some((cell) => cell !== '')).map((row) => row.map(text)),
});

/** Problemas que impedem salvar (vazio = ok). */
export function validateTable(t) {
  const problems = [];
  if (!TABLE_NAME.test(t?.name ?? '')) problems.push('Nome da tabela: use letras, dígitos, ".", "-" ou "_" (ex.: municipios-ibge).');
  const columns = (t?.columns ?? []).map((c) => c.trim());
  if (columns.length === 0) problems.push('A tabela precisa de ao menos uma coluna (a primeira é a chave).');
  if (columns.some((c) => c === '')) problems.push('Há coluna sem nome.');
  const repeated = columns.filter((c, i) => c && columns.indexOf(c) !== i);
  if (repeated.length) problems.push(`Coluna repetida: ${[...new Set(repeated)].join(', ')}.`);
  const keys = new Set();
  const duplicates = new Set();
  let emptyKeys = 0;
  for (const row of tableForApi(t).rows) {
    const key = row[0] ?? '';
    if (key === '') emptyKeys++;
    else if (keys.has(key)) duplicates.add(key);
    keys.add(key);
  }

  if (emptyKeys) problems.push(`${emptyKeys} linha(s) sem valor na chave (${columns[0] ?? 'primeira coluna'}).`);
  if (duplicates.size) problems.push(`Chave repetida: ${[...duplicates].slice(0, 10).join(', ')}${duplicates.size > 10 ? '…' : ''}.`);
  return problems;
}

/** Chaves repetidas (para marcar as células). */
export function duplicateKeySet(t) {
  const seen = new Set();
  const dup = new Set();
  for (const row of t.rows) {
    const key = row[0] ?? '';
    if (!key) continue;
    if (seen.has(key)) dup.add(key);
    seen.add(key);
  }

  return dup;
}

// ---------------------------------------------------------------- edição da grade

export const setCell = (t, r, c, value) => ({ ...t, rows: t.rows.map((row, i) => (i === r ? row.map((v, j) => (j === c ? value : v)) : row)) });
export const addRow = (t) => ({ ...t, rows: [...t.rows, t.columns.map(() => '')] });
export const removeRow = (t, r) => ({ ...t, rows: t.rows.filter((_, i) => i !== r) });
export const addColumn = (t, name) => ({ ...t, columns: [...t.columns, name], rows: t.rows.map((row) => [...row, '']) });
export const renameColumn = (t, c, name) => ({ ...t, columns: t.columns.map((v, i) => (i === c ? name : v)) });
export function removeColumn(t, c) {
  if (c === 0) return t; // a chave fica
  return { ...t, columns: t.columns.filter((_, i) => i !== c), rows: t.rows.map((row) => row.filter((_, i) => i !== c)) };
}

// ---------------------------------------------------------------- importação

/** Separador mais provável na 1ª linha: ";", "," ou tabulação. */
export function detectDelimiter(firstLine) {
  const candidates = [';', ',', '\t'];
  let best = ',';
  let count = -1;
  for (const d of candidates) {
    const n = firstLine.split(d).length - 1;
    if (n > count) {
      best = d;
      count = n;
    }
  }

  return best;
}

/** CSV (RFC 4180: aspas, aspas duplicadas, quebra de linha dentro de aspas, BOM). 1ª linha = colunas. */
export function parseCsv(input, delimiter) {
  const source = String(input ?? '').replace(/^﻿/, '');
  const firstLine = source.split(/\r?\n/, 1)[0] ?? '';
  const sep = delimiter ?? detectDelimiter(firstLine);
  const records = [];
  let row = [];
  let cell = '';
  let quoted = false;
  for (let i = 0; i < source.length; i++) {
    const ch = source[i];
    if (quoted) {
      if (ch === '"') {
        if (source[i + 1] === '"') {
          cell += '"';
          i++;
        } else quoted = false;
      } else cell += ch;
    } else if (ch === '"' && cell === '') {
      quoted = true;
    } else if (ch === sep) {
      row.push(cell);
      cell = '';
    } else if (ch === '\n' || ch === '\r') {
      if (ch === '\r' && source[i + 1] === '\n') i++;
      row.push(cell);
      records.push(row);
      row = [];
      cell = '';
    } else cell += ch;
  }

  if (cell !== '' || row.length > 0) {
    row.push(cell);
    records.push(row);
  }

  const nonEmpty = records.filter((r) => r.some((c) => c.trim() !== ''));
  if (nonEmpty.length === 0) throw new Error('O arquivo CSV está vazio.');
  const columns = nonEmpty[0].map((c) => c.trim());
  const rows = nonEmpty.slice(1).map((r) => columns.map((_, i) => r[i] ?? ''));
  return { columns, rows, delimiter: sep };
}

/** JSON: { columns, rows } ou lista de objetos (colunas = chaves, na ordem em que aparecem). */
export function parseJsonTable(input) {
  let data;
  try {
    data = JSON.parse(String(input ?? '').replace(/^﻿/, ''));
  } catch (e) {
    throw new Error(`JSON inválido: ${e.message}`);
  }

  if (Array.isArray(data?.columns) && Array.isArray(data?.rows)) {
    const columns = data.columns.map(text);
    return { columns, rows: data.rows.map((r) => columns.map((_, i) => text(Array.isArray(r) ? r[i] : r?.[columns[i]]))) };
  }

  if (Array.isArray(data) && data.every((o) => o && typeof o === 'object' && !Array.isArray(o))) {
    const columns = [...new Set(data.flatMap((o) => Object.keys(o)))];
    if (columns.length === 0) throw new Error('A lista JSON não tem campos.');
    return { columns, rows: data.map((o) => columns.map((c) => text(o[c]))) };
  }

  throw new Error('Use { "columns": [...], "rows": [[...]] } ou uma lista de objetos.');
}

/** Lê o conteúdo de um arquivo pelo nome/tipo (CSV ou JSON). */
export function parseTableFile(name, content) {
  return /\.json$/i.test(name ?? '') || /^\s*[[{]/.test(content ?? '') ? parseJsonTable(content) : parseCsv(content);
}

/** Resumo de uma importação sobre a tabela atual (pela chave): novas, alteradas, removidas. */
export function importSummary(current, incoming) {
  const before = new Map((current?.rows ?? []).map((r) => [r[0], r.join('\u0001')]));
  const after = new Map((incoming?.rows ?? []).map((r) => [r[0], r.join('\u0001')]));
  let added = 0;
  let changed = 0;
  for (const [key, row] of after) {
    if (!before.has(key)) added++;
    else if (before.get(key) !== row) changed++;
  }

  const removed = [...before.keys()].filter((k) => !after.has(k)).length;
  const columnsChanged = (current?.columns ?? []).join('\u0001') !== (incoming?.columns ?? []).join('\u0001');
  return { added, changed, removed, columnsChanged };
}
