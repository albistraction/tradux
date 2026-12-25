// O que falta para publicar, em linguagem simples, com o lugar de cada
// correção (o editor transforma `action` em navegação). Mesmas regras que a
// publicação aplica no editor (runPublish) e que o serviço confere. Módulo puro.

const plural = (n, one, many) => (n === 1 ? one : many.replace('{n}', String(n)));

/**
 * input: { hasSource, hasTree, counts: { missing, blocked, inactive }, incompleteRules, pendingRemap, sampleXml, expectedXml,
 *          testResult (null | { publishable, stale, expectedXmlMatches }) }
 * → [{ id, text, tone: 'pending'|'ok'|'info', action }]
 */
export function readinessItems(input) {
  const items = [];
  const { counts = {}, testResult } = input;
  if (!input.hasSource) items.push({ id: 'source', text: 'falta o XSD de origem', tone: 'pending', action: 'setup' });
  if (!input.hasTree) items.push({ id: 'destination', text: 'falta o XSD de destino', tone: 'pending', action: 'setup' });

  if (input.hasTree) {
    if (counts.missing) {
      items.push({ id: 'missing', text: plural(counts.missing, '1 campo obrigatório sem origem', '{n} campos obrigatórios sem origem'), tone: 'pending', action: 'pending' });
    }
    if (counts.blocked) {
      items.push({ id: 'blocked', text: plural(counts.blocked, '1 campo obrigatório que o serviço não gera', '{n} campos obrigatórios que o serviço não gera'), tone: 'pending', action: 'pending' });
    }
    if (counts.inactive) {
      items.push({ id: 'inactive', text: plural(counts.inactive, '1 mapeamento ignorado: falta a lista de origem do bloco', '{n} mapeamentos ignorados: falta a lista de origem do bloco'), tone: 'pending', action: 'changes' });
    }
    if (input.incompleteRules) {
      items.push({ id: 'incomplete', text: plural(input.incompleteRules, '1 regra incompleta', '{n} regras incompletas'), tone: 'pending', action: 'problems' });
    }
    if (input.pendingRemap) {
      items.push({ id: 'remap', text: plural(input.pendingRemap, '1 mapeamento do XSD anterior para resolver', '{n} mapeamentos do XSD anterior para resolver'), tone: 'pending', action: 'changes' });
    }
    if (!counts.missing && !counts.blocked && !input.incompleteRules) items.push({ id: 'complete', text: 'Todos os campos obrigatórios têm origem', tone: 'ok', action: null });
  }

  if (!input.sampleXml?.trim()) items.push({ id: 'sample', text: 'nenhum XML de exemplo', tone: 'pending', action: 'sample' });
  if (!input.expectedXml?.trim()) items.push({ id: 'expected', text: 'nenhum cenário com XML esperado', tone: 'pending', action: 'expected' });

  if (input.hasTree && input.sampleXml?.trim()) {
    if (!testResult) items.push({ id: 'test', text: 'teste ainda não executado', tone: 'info', action: 'test' });
    else if (testResult.stale) items.push({ id: 'test', text: 'teste desatualizado', tone: 'info', action: 'test' });
    else if (!testResult.publishable) items.push({ id: 'test', text: 'último teste reprovado', tone: 'pending', action: 'test' });
    else if (testResult.expectedXmlMatches === false) items.push({ id: 'test', text: 'XML gerado diferente do esperado', tone: 'pending', action: 'test' });
    else items.push({ id: 'test', text: testResult.expectedXmlMatches ? 'teste aprovado e igual ao esperado' : 'teste aprovado', tone: 'ok', action: 'test' });
  }

  return items;
}

/** Lista de verificação do painel Publicar: [{ text, ok, action }]. */
export function publishChecklist(input) {
  const { counts = {} } = input;
  return [
    { text: 'XSD de origem e de destino carregados', ok: Boolean(input.hasSource && input.hasTree), action: 'setup' },
    { text: 'Todos os campos obrigatórios têm origem', ok: Boolean(input.hasTree) && !counts.missing && !counts.blocked, action: 'pending' },
    { text: 'Todas as regras completas', ok: !input.incompleteRules, action: 'problems' },
    { text: 'Nenhum mapeamento do XSD anterior pendente', ok: !input.pendingRemap && !counts.inactive, action: 'changes' },
    { text: 'Cenário com XML de exemplo e XML esperado', ok: Boolean(input.sampleXml?.trim() && input.expectedXml?.trim()), action: input.sampleXml?.trim() ? 'expected' : 'sample' },
  ];
}
