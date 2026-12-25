// Catálogo de operadores como o editor o apresenta: rótulos em português,
// categorias em ordem, busca, quais operadores formam a "cadeia de etapas" e o
// arranjo dos argumentos repetidos em grupos (caso/resultado do switch,
// condição/valor do cond). Módulo puro. Tudo o que vier do catálogo
// (GET /v1/design/operators) tem prioridade; os mapas daqui são a reserva.

import { HIDDEN_VALUE_OPERATORS } from './operators.js';

export const CATEGORY_ORDER = [
  'Texto', 'Aritmética', 'Datas', 'Formatação', 'Documentos', 'Tabelas', 'Listas', 'Lógica booleana',
  'Comparação', 'Existência e nulidade', 'Constantes e defaults', 'Contexto', 'Customizado', 'Omissão de nós',
];

const LABELS = {
  upper: 'maiúsculas', lower: 'minúsculas', trim: 'remover espaços nas pontas', digitsOnly: 'só dígitos',
  removeAccents: 'remover acentos', blankToNull: 'vazio vira nulo', length: 'tamanho do texto', substring: 'trecho do texto',
  replace: 'substituir trecho', padLeft: 'completar à esquerda', padRight: 'completar à direita', truncate: 'limitar tamanho',
  truncateBytes: 'limitar tamanho em bytes', right: 'últimos caracteres', split: 'parte do texto', regexReplace: 'substituir por expressão regular',
  wrap: 'quebrar em linhas', base64: 'codificar em Base64', concat: 'juntar textos',
  formatDate: 'formatar data', formatNumber: 'formatar número', parseDate: 'ler data', datePart: 'parte da data',
  add: 'somar', subtract: 'subtrair', multiply: 'multiplicar', divide: 'dividir', round: 'arredondar', abs: 'valor absoluto',
  min: 'menor valor', max: 'maior valor', addDays: 'somar dias', addMonths: 'somar meses', daysBetween: 'dias entre datas',
  toTimeZone: 'converter fuso', now: 'data e hora atual', param: 'parâmetro da requisição', fail: 'recusar a conversão',
  lookup: 'traduzir por tabela', lookupColumn: 'ler coluna de tabela', inTable: 'existe na tabela',
  sum: 'somar itens', count: 'contar itens', any: 'algum item atende', all: 'todos os itens atendem', minOf: 'menor entre os itens',
  maxOf: 'maior entre os itens', firstOf: 'primeiro entre os itens', joinItems: 'juntar itens', itemAt: 'item na posição',
  lastOf: 'último entre os itens', topOf: 'item com maior ou menor chave',
  switch: 'escolher conforme o valor', cond: 'primeira condição verdadeira', ifElse: 'se… então… senão',
  coalesce: 'primeiro preenchido', setDefault: 'padrão se nulo', copy: 'copiar', constant: 'constante',
  equals: 'é igual a', notEquals: 'é diferente de', greaterThan: 'é maior que', lessThan: 'é menor que',
  greaterOrEqual: 'é maior ou igual a', lessOrEqual: 'é menor ou igual a', between: 'está entre', in: 'é um de', notIn: 'não é nenhum de',
  isEmpty: 'está vazio', notEmpty: 'está preenchido', contains: 'contém', startsWith: 'começa com', endsWith: 'termina com',
  matches: 'corresponde à expressão regular', and: 'todas (E)', or: 'qualquer uma (OU)', not: 'não',
  mod11: 'dígito verificador módulo 11', isCpf: 'é CPF válido', isCnpj: 'é CNPJ válido', omit: 'omitir', setNull: 'nulo',
};

/** Operadores que agrupam pares de argumentos (quando o catálogo não informa repeatGroupSize). */
const GROUP_SIZE = { switch: 2, cond: 2 };

/** Nunca viram etapa da cadeia, mesmo com o 1º parâmetro de valor (as entradas têm o mesmo peso). */
const NOT_CHAINABLE = new Set(['ifElse', 'coalesce', 'min', 'max', 'add', 'multiply', 'concat', 'daysBetween', 'between', 'in', 'notIn']);

/** Argumentos de texto que são sempre um valor fixo (nome, formato, expressão…), nunca um campo de origem. */
const LITERAL_PARAMETER = /^(nome|formato|regex|modo|direção|separador|fuso|unidade|parte da data|caractere|procurar|substituir|mensagem)$/i;

const strip = (s) => String(s ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();

export const humanize = (name) => String(name ?? '').replace(/([a-z0-9])([A-Z])/g, '$1 $2').toLowerCase();

export const operatorLabel = (op) => op?.label ?? LABELS[op?.name] ?? humanize(op?.name);

export const labelOf = (name) => LABELS[name] ?? humanize(name);

export const groupSize = (op) => Math.max(1, op?.repeatGroupSize ?? GROUP_SIZE[op?.name] ?? 1);

/** Normaliza um operador do catálogo (campos opcionais com reserva). */
export function normalizeOperator(op) {
  return {
    ...op,
    label: operatorLabel(op),
    repeatGroupSize: groupSize(op),
    parameters: op.parameters ?? [],
    category: op.category ?? 'Customizado',
  };
}

export const normalizeCatalog = (operators) => (operators ?? []).map(normalizeOperator);

/** O 1º argumento recebe o valor anterior: o operador vira etapa ("então maiúsculas"). */
export function isChainable(op) {
  if (!op) return false;
  if (typeof op.chainable === 'boolean') return op.chainable;
  if (op.result !== 'Value' || op.repeatsLastParameter || groupSize(op) > 1 || NOT_CHAINABLE.has(op.name)) return false;
  const first = op.parameters?.[0];
  // 1º argumento sempre constante (ex.: o nome de param) não é "o valor anterior": não vira etapa.
  return Boolean(first) && ['Any', 'Text', 'Number', 'Integer', 'Date', undefined].includes(first.kind) && !isLiteralParameter(first);
}

/** Argumento que é uma condição (construtor de condições em vez de valor). */
export function isConditionParameter(op, param) {
  if (!param) return false;
  if (param.kind === 'Boolean') return true;
  return param.kind === 'ItemRule' && /condi|filtro/i.test(param.name ?? '');
}

/** Argumento de texto fixo (sem seletor de campo). */
export const isLiteralParameter = (param) => ['LookupTable', 'TableColumn', 'Character'].includes(param?.kind)
  || (param?.kind === 'Text' && LITERAL_PARAMETER.test(String(param.name ?? '').trim()));

/** Argumento opcional: além do mínimo de argumentos do operador. */
export const isOptionalArgument = (op, index) => index >= (op?.minArguments ?? 0);

export const valueOperators = (catalog) => catalog.filter((o) => o.result === 'Value' && !HIDDEN_VALUE_OPERATORS.has(o.name));
export const booleanOperators = (catalog) => catalog.filter((o) => o.result === 'Boolean');

const rank = (category) => {
  const i = CATEGORY_ORDER.indexOf(category);
  return i < 0 ? CATEGORY_ORDER.length : i;
};

/** [{ category, operators }] na ordem das categorias; operadores por rótulo. */
export function byCategory(catalog) {
  const groups = new Map();
  for (const op of catalog) {
    const list = groups.get(op.category) ?? [];
    list.push(op);
    groups.set(op.category, list);
  }

  return [...groups.entries()]
    .sort(([a], [b]) => rank(a) - rank(b) || a.localeCompare(b, 'pt-BR'))
    .map(([category, operators]) => ({ category, operators: operators.sort((a, b) => operatorLabel(a).localeCompare(operatorLabel(b), 'pt-BR')) }));
}

/** Busca por rótulo, nome técnico, descrição e categoria, sem acento nem caixa; melhores primeiro. */
export function searchOperators(catalog, query) {
  const q = strip(query).trim();
  if (!q) return catalog;
  const scored = [];
  for (const op of catalog) {
    const label = strip(operatorLabel(op));
    const name = strip(op.name);
    let score = 0;
    if (label.startsWith(q)) score = 5;
    else if (label.includes(q)) score = 4;
    else if (name.startsWith(q)) score = 3;
    else if (name.includes(q)) score = 2;
    else if (strip(op.description).includes(q) || strip(op.category).includes(q)) score = 1;
    if (score > 0) scored.push([score, op]);
  }

  return scored.sort((a, b) => b[0] - a[0]).map(([, op]) => op);
}

/**
 * Arranjo dos argumentos de um operador com grupos repetidos (switch, cond):
 * { head: índices fixos, groups: [[índices do par]], fallback: índice do padrão sozinho | null }.
 * null quando o operador não repete em grupo.
 */
export function groupLayout(op, argCount) {
  const size = groupSize(op);
  if (size <= 1) return null;
  const headCount = Math.max(0, (op.parameters?.length ?? size) - size);
  const head = Array.from({ length: Math.min(headCount, argCount) }, (_, i) => i);
  const rest = Math.max(0, argCount - headCount);
  const pairs = Math.floor(rest / size);
  const groups = Array.from({ length: pairs }, (_, g) => Array.from({ length: size }, (_, k) => headCount + g * size + k));
  const fallback = rest % size === 1 ? argCount - 1 : null;
  return { head, groups, fallback };
}

/** Novo par (antes do padrão, se houver). `make(param)` cria o argumento vazio. */
export function addGroup(op, args, make) {
  const layout = groupLayout(op, args.length);
  const size = groupSize(op);
  const params = op.parameters ?? [];
  const fresh = Array.from({ length: size }, (_, k) => make(params[params.length - size + k]));
  if (layout?.fallback != null) return [...args.slice(0, layout.fallback), ...fresh, args[layout.fallback]];
  return [...args, ...fresh];
}

export function removeGroup(op, args, groupIndex) {
  const layout = groupLayout(op, args.length);
  const drop = new Set(layout?.groups[groupIndex] ?? []);
  return args.filter((_, i) => !drop.has(i));
}

/** Liga/desliga o valor padrão (último argumento sozinho). */
export function toggleFallback(op, args, make) {
  const layout = groupLayout(op, args.length);
  if (!layout) return args;
  return layout.fallback != null ? args.slice(0, -1) : [...args, make({ name: 'padrão', kind: 'Any' })];
}
