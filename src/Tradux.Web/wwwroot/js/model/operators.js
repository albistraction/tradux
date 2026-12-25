// Nomes de operador do catálogo que o editor trata de forma própria — um lugar só.
//
// O catálogo (GET /v1/design/operators) traz nome, categoria, descrição e
// aridade de cada operador, e é dele que saem as transformações oferecidas e a
// validação de argumentos. Ele não traz o que fica aqui: os rótulos curtos da
// linha de condição ("=", "está vazio"), quais operadores viram modo do
// mapeamento (omitir, nulo) ou valor padrão, e os módulos puros (resumos, abrir
// uma versão publicada) precisam desses nomes mesmo sem o catálogo carregado.

export const OPERATOR = Object.freeze({
  and: 'and',
  or: 'or',
  not: 'not',
  setDefault: 'setDefault',
  omit: 'omit',
  setNull: 'setNull',
});

/** Fora da lista de transformações: já são "Constante" e "Campo de origem" no editor de valor. */
export const HIDDEN_VALUE_OPERATORS = new Set(['constant', 'copy']);

/** Operadores de uma linha de condição; unários não têm "valor". */
export const CLAUSE_OPERATORS = [
  { name: 'equals', label: '=', text: 'é igual a' },
  { name: 'notEquals', label: '≠', text: 'é diferente de' },
  { name: 'greaterThan', label: '>', text: 'é maior que' },
  { name: 'greaterOrEqual', label: '≥', text: 'é maior ou igual a' },
  { name: 'lessThan', label: '<', text: 'é menor que' },
  { name: 'lessOrEqual', label: '≤', text: 'é menor ou igual a' },
  { name: 'contains', label: 'contém', text: 'contém' },
  { name: 'startsWith', label: 'começa com', text: 'começa com' },
  { name: 'endsWith', label: 'termina com', text: 'termina com' },
  { name: 'isEmpty', label: 'está vazio', text: 'está vazio', unary: true },
  { name: 'notEmpty', label: 'está preenchido', text: 'está preenchido', unary: true },
];

/** Linhas de condição que o catálogo carregado conhece (sem catálogo, todas). */
export const clauseOperatorsFor = (catalog) => (catalog?.length
  ? CLAUSE_OPERATORS.filter((o) => catalog.some((c) => c.name === o.name))
  : CLAUSE_OPERATORS);

const CLAUSES = new Map(CLAUSE_OPERATORS.map((o) => [o.name, o]));

export const isClauseOperator = (name) => CLAUSES.has(name);

export const isUnary = (name) => Boolean(CLAUSES.get(name)?.unary);

export const clauseLabel = (name) => CLAUSES.get(name)?.label ?? name;
