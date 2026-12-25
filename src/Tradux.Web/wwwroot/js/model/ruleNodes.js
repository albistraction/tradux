// Expressões de valor do editor (ValueSpec). Módulo puro: sem DOM, testado com
// `node --test`. O usuário nunca escreve código — só compõe campos, constantes
// e operadores do catálogo (seção 12 do requisito de origem). A conversão para
// o JSON do motor fica em mappingTemplate.js.
//
// ValueSpec:
//   { kind: 'field', path, scope? }             campo de origem (relativo ao escopo; scope 'root' = raiz da entrada, ADR-0020)
//   { kind: 'literal', value }                  constante (texto, número, booleano ou null)
//   { kind: 'operator', name, args: ValueSpec[] } operador do catálogo

import { OPERATOR } from './operators.js';

export const field = (path, scope) => (scope === 'root' ? { kind: 'field', path, scope } : { kind: 'field', path });

/** Chave de um campo nos seletores: campos da raiz dentro de um "for each" têm prefixo próprio. */
export const fieldKey = (spec) => (spec?.scope === 'root' ? `root:${spec.path ?? ''}` : spec?.path ?? '');

export const fieldFromKey = (key) => (key.startsWith('root:') ? field(key.slice(5), 'root') : field(key));
export const literal = (value) => ({ kind: 'literal', value });
export const operator = (name, args = []) => ({ kind: 'operator', name, args });

/** Texto curto e legível de uma expressão, para resumos na árvore de destino. */
export function describe(spec) {
  switch (spec?.kind) {
    case 'field':
      return spec.path ? `${spec.scope === 'root' ? '(raiz) ' : ''}${spec.path}` : '(campo não escolhido)';
    case 'literal':
      return typeof spec.value === 'string' ? `"${spec.value}"` : String(spec.value);
    case 'operator':
      if (spec.name === OPERATOR.omit) return 'omitir';
      if (spec.name === OPERATOR.setNull) return 'nulo';
      return `${spec.name}(${(spec.args ?? []).map(describe).join(', ')})`;
    default:
      return '(vazio)';
  }
}

/**
 * Problemas de uma expressão antes de enviar ao motor: campo vazio, operador
 * fora do catálogo, número de argumentos fora da aridade, argumento vazio.
 * `operators` é o catálogo vindo de GET /v1/design/operators.
 */
export function validate(spec, operators, where = 'valor') {
  const byName = new Map(operators.map((o) => [o.name, o]));
  const problems = [];

  const visit = (node, label) => {
    if (!node) {
      problems.push(`${label}: vazio.`);
      return;
    }

    switch (node.kind) {
      case 'field':
        if (!node.path) problems.push(`${label}: escolha um campo de origem.`);
        break;
      case 'literal':
        break;
      case 'operator': {
        const op = byName.get(node.name);
        if (!op) {
          problems.push(`${label}: operador "${node.name}" não existe no catálogo.`);
          break;
        }

        const count = node.args?.length ?? 0;
        const max = op.maxArguments ?? Infinity;
        if (count < op.minArguments || count > max) {
          const expected = op.maxArguments === op.minArguments ? `${op.minArguments}` : `${op.minArguments} a ${op.maxArguments ?? '∞'}`;
          problems.push(`${label}: "${node.name}" espera ${expected} argumento(s), recebeu ${count}.`);
        }

        (node.args ?? []).forEach((arg, i) => {
          const where = `${label} › ${node.name} › ${parameterName(op, i)}`;
          const kind = parameterAt(op, i).kind;
          if ((kind === 'LookupTable' || kind === 'TableColumn') && arg?.kind === 'literal' && !arg.value) {
            problems.push(`${where}: escolha ${kind === 'LookupTable' ? 'a tabela' : 'a coluna'}.`);
            return;
          }

          visit(arg, where);
        });
        break;
      }
      default:
        problems.push(`${label}: expressão incompleta.`);
    }
  };

  visit(spec, where);
  return problems;
}

/** Tamanho do grupo de parâmetros que se repete juntos (2 = pares caso/resultado do switch). */
const repeatGroup = (op) => Math.max(1, op.repeatGroupSize ?? ({ switch: 2, cond: 2 })[op.name] ?? 1);

/** Nome do i-ésimo parâmetro (o último se repete nos variádicos; em grupos, "caso 2", "resultado 2"). */
export function parameterName(op, index) {
  const params = op.parameters ?? [];
  if (params.length === 0) return `arg${index + 1}`;
  if (index < params.length) return params[index].name;
  if (!op.repeatsLastParameter) return `arg${index + 1}`;
  const size = repeatGroup(op);
  if (size > 1 && params.length >= size) {
    const first = params.length - size;
    const offset = index - first;
    return `${params[first + (offset % size)].name} ${Math.floor(offset / size) + 1}`;
  }

  return `${params[params.length - 1].name} ${index + 1}`;
}

/** Parâmetro (metadados) do i-ésimo argumento. */
export function parameterAt(op, index) {
  const params = op.parameters ?? [];
  if (index < params.length) return params[index];
  if (!op.repeatsLastParameter || params.length === 0) return { name: `arg${index + 1}`, kind: 'Any' };
  const size = repeatGroup(op);
  if (size > 1 && params.length >= size) {
    const first = params.length - size;
    return params[first + ((index - first) % size)];
  }

  return params[params.length - 1];
}

/** Valor inicial de um argumento pelo tipo do parâmetro (tabela e coluna são sempre texto fixo). */
export function initialArgument(param, lookupTableNames = []) {
  switch (param?.kind) {
    case 'LookupTable': return literal(lookupTableNames[0] ?? '');
    case 'TableColumn':
    case 'Character': return literal('');
    case 'Number':
    case 'Integer': return param.name && /casas|tamanho|dias|meses|posição|parte/i.test(param.name) ? literal(0) : field('');
    default: return field('');
  }
}

/**
 * Argumentos iniciais para um operador recém-escolhido (tabela de lookup já como literal):
 * só os obrigatórios — os opcionais (padrão, filtro, separador…) o autor acrescenta.
 */
export function initialArguments(op, lookupTableNames = []) {
  const count = Math.max(op.minArguments ?? 0, 0);
  return Array.from({ length: count }, (_, i) => {
    const param = parameterAt(op, i);
    return param.kind === 'LookupTable' || param.kind === 'TableColumn' ? initialArgument(param, lookupTableNames) : field('');
  });
}
