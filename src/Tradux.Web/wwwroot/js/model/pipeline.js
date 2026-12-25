// Cadeia de etapas: a mesma expressão aninhada (ValueSpec) vista como "valor
// inicial, então etapa 1, então etapa 2…" — upper(removeAccents(Descricao))
// vira Descricao → remover acentos → maiúsculas. Só operadores encadeáveis
// (o 1º argumento recebe o valor anterior, operatorCatalog.isChainable) entram
// na cadeia; o resto é bloco. Não muda o modelo: ida e volta exatas. Módulo puro.

import { operator } from './ruleNodes.js';

/** { head, steps: [{ name, args (sem o 1º) }] } — steps[0] é a primeira etapa aplicada. */
export function toChain(spec, isChain) {
  const steps = [];
  let current = spec;
  while (current?.kind === 'operator' && isChain(current.name) && (current.args?.length ?? 0) >= 1) {
    steps.unshift({ name: current.name, args: current.args.slice(1) });
    current = current.args[0];
  }

  return { head: current, steps };
}

export const fromChain = (head, steps) => steps.reduce((value, step) => operator(step.name, [value, ...step.args]), head);

/** Acrescenta uma etapa no fim (a mais externa). */
export const appendStep = (spec, name, extraArgs = []) => operator(name, [spec, ...extraArgs]);

export function removeStep(spec, isChain, index) {
  const { head, steps } = toChain(spec, isChain);
  return fromChain(head, steps.filter((_, i) => i !== index));
}

export function replaceHead(spec, isChain, head) {
  const { steps } = toChain(spec, isChain);
  return fromChain(head, steps);
}

export function replaceStep(spec, isChain, index, step) {
  const { head, steps } = toChain(spec, isChain);
  return fromChain(head, steps.map((s, i) => (i === index ? step : s)));
}
