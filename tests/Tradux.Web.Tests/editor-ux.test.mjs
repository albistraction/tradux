// Testes dos módulos puros do redesenho do editor (node --test). Sem dependências.
import { test } from 'node:test';
import assert from 'node:assert/strict';

const M = '../../src/Tradux.Web/wwwroot/js/model';
const { field, literal, operator, parameterName, parameterAt, validate, initialArguments } = await import(`${M}/ruleNodes.js`);
const {
  normalizeCatalog, isChainable, searchOperators, byCategory, groupLayout, addGroup, removeGroup, toggleFallback,
  operatorLabel, isConditionParameter, isLiteralParameter,
} = await import(`${M}/operatorCatalog.js`);
const { toChain, fromChain, appendStep, removeStep, replaceHead } = await import(`${M}/pipeline.js`);
const { emptyHistory, record, undo, redo, canUndo, canRedo } = await import(`${M}/history.js`);
const { sourceUsage, sourceChip, lineageKey, fieldRefs, scopeChains } = await import(`${M}/lineage.js`);
const { suggestMappings, nameSimilarity, typeFactor, normalizeName } = await import(`${M}/autoMap.js`);
const { visibleRows, nextPending, ancestorKeys, navigate, typeahead, matchRange } = await import(`${M}/treeView.js`);
const { formatXml, diffLines, diffStats } = await import(`${M}/xmlDiff.js`);
const {
  parseCsv, parseJsonTable, validateTable, importSummary, tableForApi, tableFromApi, addColumn, removeColumn, setCell, addRow, detectDelimiter,
} = await import(`${M}/referenceTables.js`);
const { readinessItems, publishChecklist } = await import(`${M}/readiness.js`);
const { buildMappingTemplate, mappingsFromTemplate } = await import(`${M}/mappingTemplate.js`);
const { computeStatus, summarize, scopeChain } = await import(`${M}/draft.js`);
const { buildPublication, scenarioContext, requestParameters } = await import(`${M}/publish.js`);
const { conditionFromRuleNode } = await import(`${M}/mappingTemplate.js`);

const scalar = (name, path, minOccurs = 1, extra = {}) => ({
  name, path, kind: 'Scalar', minOccurs, maxOccurs: 1, nillable: false, scalarType: 'String', defaultValue: null,
  contentModel: null, mappable: true, children: [], ...extra,
});

const tree = {
  name: 'Pedido', path: '/Pedido', kind: 'Complex', minOccurs: 1, maxOccurs: 1, mappable: true, contentModel: 'sequence',
  children: [
    scalar('numero', '/Pedido/numero'),
    scalar('dataEmissao', '/Pedido/dataEmissao', 1, { scalarType: 'Date' }),
    {
      name: 'item', path: '/Pedido/item', kind: 'Complex', minOccurs: 0, maxOccurs: null, mappable: true, contentModel: 'sequence',
      children: [scalar('descricao', '/Pedido/item/descricao'), scalar('valor', '/Pedido/item/valor', 1, { scalarType: 'Decimal' })],
    },
    scalar('observacao', '/Pedido/observacao', 0),
  ],
};

const source = {
  name: '(dados)', path: '', type: 'object', children: [
    { name: 'Numero', path: 'Numero', type: 'text' },
    { name: 'DataEmissao', path: 'DataEmissao', type: 'date' },
    { name: 'Itens', path: 'Itens', type: 'list', item: { name: '(item)', path: '', type: 'object', children: [
      { name: 'Descricao', path: 'Descricao', type: 'text' },
      { name: 'Valor', path: 'Valor', type: 'number' },
      { name: '$index', path: '$index', type: 'number' },
    ] } },
  ],
};

const catalog = normalizeCatalog([
  { name: 'upper', category: 'Texto', description: 'Converte para maiúsculas.', minArguments: 1, maxArguments: 1, result: 'Value', parameters: [{ name: 'texto', kind: 'Text' }] },
  { name: 'removeAccents', category: 'Texto', description: 'Remove acentos.', minArguments: 1, maxArguments: 1, result: 'Value', parameters: [{ name: 'texto', kind: 'Text' }] },
  { name: 'replace', category: 'Texto', description: 'Substitui.', minArguments: 3, maxArguments: 3, result: 'Value', parameters: [{ name: 'texto', kind: 'Text' }, { name: 'procurar', kind: 'Text' }, { name: 'substituir', kind: 'Text' }] },
  { name: 'concat', category: 'Texto', description: 'Junta.', minArguments: 1, maxArguments: null, result: 'Value', repeatsLastParameter: true, parameters: [{ name: 'parte', kind: 'Any' }] },
  { name: 'switch', category: 'Lógica booleana', description: 'Escolhe.', minArguments: 3, maxArguments: null, result: 'Value', repeatsLastParameter: true, repeatGroupSize: 2,
    parameters: [{ name: 'valor', kind: 'Any' }, { name: 'caso', kind: 'Any' }, { name: 'resultado', kind: 'Any' }] },
  { name: 'cond', category: 'Lógica booleana', description: 'Primeira verdadeira.', minArguments: 2, maxArguments: null, result: 'Value', repeatsLastParameter: true,
    parameters: [{ name: 'condição', kind: 'Boolean' }, { name: 'valor', kind: 'Any' }] },
  { name: 'sum', category: 'Listas', description: 'Soma itens.', minArguments: 2, maxArguments: 2, result: 'Value', parameters: [{ name: 'lista', kind: 'Collection' }, { name: 'valor do item', kind: 'ItemRule' }] },
  { name: 'count', category: 'Listas', description: 'Conta.', minArguments: 1, maxArguments: 2, result: 'Value', parameters: [{ name: 'lista', kind: 'Collection' }, { name: 'filtro (opcional)', kind: 'ItemRule' }] },
  { name: 'lookupColumn', category: 'Tabelas', description: 'Coluna.', minArguments: 3, maxArguments: 4, result: 'Value',
    parameters: [{ name: 'chave', kind: 'Any' }, { name: 'tabela', kind: 'LookupTable' }, { name: 'coluna', kind: 'TableColumn' }, { name: 'padrão', kind: 'Any' }] },
  { name: 'add', category: 'Aritmética', description: 'Soma.', minArguments: 2, maxArguments: null, result: 'Value', repeatsLastParameter: true, parameters: [{ name: 'parcela', kind: 'Number' }, { name: 'parcela', kind: 'Number' }] },
  { name: 'regexReplace', category: 'Texto', description: 'Regex.', minArguments: 3, maxArguments: 3, result: 'Value', parameters: [{ name: 'texto', kind: 'Text' }, { name: 'regex', kind: 'Text' }, { name: 'substituir', kind: 'Text' }] },
]);
const byName = (n) => catalog.find((o) => o.name === n);
const chainable = (n) => isChainable(byName(n));

test('catálogo: rótulos em português, cadeia, busca sem acento e categorias em ordem', () => {
  assert.equal(operatorLabel(byName('upper')), 'maiúsculas');
  assert.equal(operatorLabel({ name: 'algoNovoQualquer' }), 'algo novo qualquer');
  assert.equal(chainable('upper'), true);
  assert.equal(chainable('replace'), true);
  assert.equal(chainable('concat'), false, 'variádico é bloco');
  assert.equal(chainable('switch'), false);
  assert.equal(chainable('sum'), false, 'lista não recebe o valor anterior');
  assert.equal(chainable('add'), false);
  assert.equal(searchOperators(catalog, 'acentos')[0].name, 'removeAccents');
  assert.equal(searchOperators(catalog, 'MAIUSC')[0].name, 'upper');
  assert.equal(searchOperators(catalog, 'concat')[0].name, 'concat');
  assert.deepEqual(byCategory(catalog).map((g) => g.category), ['Texto', 'Aritmética', 'Tabelas', 'Listas', 'Lógica booleana']);
  assert.equal(isConditionParameter(byName('cond'), byName('cond').parameters[0]), true);
  assert.equal(isConditionParameter(byName('count'), byName('count').parameters[1]), true);
  assert.equal(isConditionParameter(byName('sum'), byName('sum').parameters[1]), false);
  assert.equal(isLiteralParameter(byName('regexReplace').parameters[1]), true);
  assert.equal(isLiteralParameter(byName('regexReplace').parameters[0]), false);
});

test('grupos repetidos: switch (valor + pares caso/resultado + padrão) e cond (pares condição/valor)', () => {
  const sw = byName('switch');
  assert.equal(sw.repeatGroupSize, 2);
  assert.deepEqual(groupLayout(sw, 3), { head: [0], groups: [[1, 2]], fallback: null });
  assert.deepEqual(groupLayout(sw, 6), { head: [0], groups: [[1, 2], [3, 4]], fallback: 5 });
  assert.equal(parameterName(sw, 3), 'caso 2');
  assert.equal(parameterName(sw, 4), 'resultado 2');
  assert.equal(parameterAt(sw, 5).name, 'caso');
  const make = () => literal('');
  const withCase = addGroup(sw, [field('Tipo'), literal('1'), literal('A'), literal('Z')], make);
  assert.equal(withCase.length, 6);
  assert.deepEqual(withCase[5], literal('Z'), 'o padrão continua no fim');
  assert.deepEqual(removeGroup(sw, withCase, 0), [field('Tipo'), literal(''), literal(''), literal('Z')]);
  assert.equal(toggleFallback(sw, [field('T'), literal('1'), literal('A')], make).length, 4);
  assert.equal(toggleFallback(sw, [field('T'), literal('1'), literal('A'), literal('Z')], make).length, 3);

  const cond = byName('cond');
  assert.equal(cond.repeatGroupSize, 2, 'reserva quando o catálogo ainda não informa');
  assert.deepEqual(groupLayout(cond, 5), { head: [], groups: [[0, 1], [2, 3]], fallback: 4 });
  assert.equal(parameterName(cond, 2), 'condição 2');
  // concat continua "parte 2", "parte 3" (rótulos que o e2e usa)
  assert.equal(parameterName(byName('concat'), 1), 'parte 2');
});

test('tabela e coluna começam vazias e a validação pede a escolha', () => {
  assert.deepEqual(initialArguments(byName('lookupColumn'), ['municipios']), [field(''), literal('municipios'), literal('')]);
  const problems = validate(operator('lookupColumn', [field('Cod'), literal('municipios'), literal('')]), catalog);
  assert.match(problems[0], /escolha a coluna/);
});

test('cadeia de etapas: ida e volta exatas, acrescentar, remover e trocar o valor inicial', () => {
  const spec = operator('upper', [operator('removeAccents', [field('Descricao')])]);
  const chain = toChain(spec, chainable);
  assert.deepEqual(chain.head, field('Descricao'));
  assert.deepEqual(chain.steps.map((s) => s.name), ['removeAccents', 'upper']);
  assert.deepEqual(fromChain(chain.head, chain.steps), spec);
  const withReplace = appendStep(spec, 'replace', [literal('-'), literal('')]);
  assert.deepEqual(toChain(withReplace, chainable).steps.map((s) => s.name), ['removeAccents', 'upper', 'replace']);
  assert.deepEqual(removeStep(spec, chainable, 0), operator('upper', [field('Descricao')]));
  assert.deepEqual(replaceHead(spec, chainable, literal('x')), operator('upper', [operator('removeAccents', [literal('x')])]));
  // bloco (concat) é o valor inicial, não etapa
  const block = operator('upper', [operator('concat', [field('A'), field('B')])]);
  assert.equal(toChain(block, chainable).head.name, 'concat');
});

test('desfazer/refazer com digitação agrupada', () => {
  let h = emptyHistory();
  h = record(h, { a: 1 }, { key: 'x', now: 0 });
  h = record(h, { a: 2 }, { key: 'x', now: 500 }); // mesma digitação: não empilha
  h = record(h, { a: 3 }, { key: 'y', now: 600 });
  assert.equal(h.past.length, 2);
  const u = undo(h, { a: 4 });
  assert.deepEqual(u.snapshot, { a: 3 });
  assert.equal(canRedo(u.history), true);
  const r = redo(u.history, u.snapshot);
  assert.deepEqual(r.snapshot, { a: 4 });
  assert.equal(undo(emptyHistory(), {}), null);
  assert.equal(canUndo(record(emptyHistory(), {}, { limit: 1 })), true);
});

test('linhagem: o escopo de iteração faz parte da identidade do campo (cada item × raiz)', () => {
  const mappings = {
    '/Pedido/numero': { value: field('Numero') },
    '/Pedido/item': { forEach: { collectionPath: 'Itens' } },
    '/Pedido/item/descricao': { value: operator('upper', [field('Descricao')]) },
    '/Pedido/item/valor': { value: field('Numero', 'root') },
  };
  const usage = sourceUsage(tree, mappings, catalog);
  assert.deepEqual(usage.get('Numero').map((u) => u.name).sort(), ['numero', 'valor']);
  assert.deepEqual(usage.get('Itens › Descricao').map((u) => u.name), ['descricao']);
  assert.deepEqual(usage.get('Itens').map((u) => u.name), ['item']);
  assert.equal(lineageKey(['Itens'], 'Valor'), 'Itens › Valor');
  assert.equal(lineageKey(['Itens'], 'Numero', 'root'), 'Numero');

  assert.deepEqual(sourceChip(mappings['/Pedido/item/descricao'], ['Itens'], catalog), { source: 'Descricao', more: 0, scope: 'cada Itens', rootRef: false, iterates: false });
  assert.equal(sourceChip(mappings['/Pedido/item/valor'], ['Itens'], catalog).scope, 'raiz');
  assert.equal(sourceChip(mappings['/Pedido/numero'], [], catalog).scope, null);
  assert.equal(sourceChip(mappings['/Pedido/item'], [], catalog).iterates, true);

  // escopo de todos os nós numa passada só = scopeChain nó a nó
  const chains = scopeChains(tree, mappings);
  for (const path of ['/Pedido', '/Pedido/numero', '/Pedido/item', '/Pedido/item/descricao']) assert.deepEqual(chains.get(path), scopeChain(tree, mappings, path), path);
  assert.deepEqual(scopeChains(tree, {}).get('/Pedido/item/valor'), [null], 'bloco sem lista');

  // agregação: a sub-regra lê campos do item da lista escolhida
  const refs = fieldRefs(operator('sum', [field('Itens'), field('Valor')]), [], catalog);
  assert.deepEqual(refs.map((r) => lineageKey(r.chain, r.path, r.scope)), ['Itens', 'Itens › Valor']);
});

test('sugestões de mapeamento por nome e tipo, no escopo de cada destino', () => {
  assert.equal(normalizeName('@Data_Emissão'), 'dataemissao');
  assert.equal(nameSimilarity('dataEmissao', 'DataEmissao'), 1);
  assert.ok(nameSimilarity('cnpjPrestador', 'Cnpj') > 0.6);
  assert.equal(typeFactor('Decimal', 'object'), 0);
  const before = suggestMappings(tree, {}, source);
  assert.deepEqual(before.map((s) => [s.destinationName, s.sourcePath]), [['numero', 'Numero'], ['dataEmissao', 'DataEmissao']]);
  assert.equal(before[0].required, true);
  assert.equal(before[0].reason, 'mesmo nome');
  // com o "for each" configurado, os campos do item entram
  const inside = suggestMappings(tree, { '/Pedido/item': { forEach: { collectionPath: 'Itens' } }, '/Pedido/numero': { value: field('Numero') } }, source);
  assert.deepEqual(inside.map((s) => [s.destinationName, s.sourcePath]), [['dataEmissao', 'DataEmissao'], ['descricao', 'Descricao'], ['valor', 'Valor']]);
});

test('árvore plana: busca mantém ancestrais, filtro de pendentes, recolher, teclado e próximo pendente', () => {
  const status = computeStatus(tree, {});
  const all = visibleRows(tree, { collapsed: new Set(), status });
  assert.deepEqual(all.map((r) => r.node.name), ['Pedido', 'numero', 'dataEmissao', 'item', 'descricao', 'valor', 'observacao']);
  assert.deepEqual(all.slice(1, 3).map((r) => [r.level, r.posinset, r.setsize]), [[2, 1, 4], [2, 2, 4]]);
  const found = visibleRows(tree, { query: 'desc', status });
  assert.deepEqual(found.map((r) => r.node.name), ['Pedido', 'item', 'descricao']);
  assert.equal(found[2].match, true);
  const pending = visibleRows(tree, { onlyPending: true, status });
  assert.deepEqual(pending.map((r) => r.node.name), ['Pedido', 'numero', 'dataEmissao']);
  const collapsed = visibleRows(tree, { collapsed: new Set(['/Pedido/item']), status });
  assert.equal(collapsed.some((r) => r.node.name === 'descricao'), false);
  assert.equal(nextPending(tree, status, '/Pedido/numero'), '/Pedido/dataEmissao');
  assert.equal(nextPending(tree, status, '/Pedido/dataEmissao'), '/Pedido/numero', 'volta ao início');
  assert.equal(nextPending(tree, status, '/Pedido/numero', -1), '/Pedido/dataEmissao');
  assert.deepEqual(ancestorKeys(tree, '/Pedido/item/valor'), ['/Pedido', '/Pedido/item']);
  assert.equal(navigate(all, 4, 'ArrowLeft'), 3, 'esquerda vai ao pai');
  assert.equal(navigate(all, 0, 'End'), 6);
  assert.equal(typeahead(all, 0, 'ob'), 6);
  assert.deepEqual(matchRange('valorUnitario', 'UNIT'), [5, 9]);
});

test('comparação de XML: mesma formatação dos dois lados e linhas diferentes apontadas', () => {
  const generated = formatXml('<A><b>1</b><c><d>x</d></c><e/></A>');
  assert.equal(generated, '<A>\n  <b>1</b>\n  <c>\n    <d>x</d>\n  </c>\n  <e/>\n</A>');
  const expected = formatXml('<A>\n <b>2</b><c><d>x</d></c><e/></A>');
  const diff = diffLines(expected, generated);
  assert.deepEqual(diffStats(diff), { added: 1, removed: 1 });
  assert.deepEqual(diff.filter((d) => d.type !== 'same').map((d) => [d.type, d.text.trim()]), [['removed', '<b>2</b>'], ['added', '<b>1</b>']]);
  assert.deepEqual(diffStats(diffLines('a\nb', 'a\nb', 1)), { added: 0, removed: 0 });
});

test('tabelas de referência: CSV com ; aspas e BOM, JSON nas duas formas, validação e resumo de importação', () => {
  assert.equal(detectDelimiter('a;b;c'), ';');
  const csv = parseCsv('﻿codigo;nome;uf\r\n3550308;"São Paulo";SP\n4106902;"Curitiba; PR";"P""R"\n');
  assert.deepEqual(csv.columns, ['codigo', 'nome', 'uf']);
  assert.deepEqual(csv.rows[1], ['4106902', 'Curitiba; PR', 'P"R']);
  assert.throws(() => parseCsv('  \n'), /vazio/);
  assert.deepEqual(parseJsonTable('{"columns":["k","v"],"rows":[["1","a"]]}'), { columns: ['k', 'v'], rows: [['1', 'a']] });
  assert.deepEqual(parseJsonTable('[{"k":"1","v":"a"},{"k":"2","x":"b"}]'), { columns: ['k', 'v', 'x'], rows: [['1', 'a', ''], ['2', '', 'b']] });
  assert.throws(() => parseJsonTable('{"a":1}'), /columns/);

  const table = { name: 'municipios', columns: ['codigo', 'nome'], rows: [['1', 'A'], ['1', 'B'], ['', 'C']] };
  const problems = validateTable(table);
  assert.ok(problems.some((p) => /sem valor na chave/.test(p)));
  assert.ok(problems.some((p) => /Chave repetida: 1/.test(p)));
  assert.deepEqual(validateTable({ name: 'x y', columns: ['a', 'a'], rows: [] }).length, 2);
  assert.deepEqual(validateTable({ name: 'ok', columns: ['k'], rows: [['1']] }), []);

  const edited = setCell(addRow(addColumn({ name: 't', columns: ['k'], rows: [['1']] }, 'v')), 1, 0, '2');
  assert.deepEqual(edited.rows, [['1', ''], ['2', '']]);
  assert.deepEqual(removeColumn(edited, 0), edited, 'a chave não sai');
  assert.deepEqual(tableForApi({ name: 't', columns: [' k '], rows: [['1'], ['']] }), { name: 't', columns: ['k'], rows: [['1']] });
  assert.deepEqual(tableFromApi({ name: 't', columns: ['k', 'v'], rows: [['1', null]], version: 3 }).rows, [['1', '']]);
  assert.deepEqual(importSummary({ columns: ['k', 'v'], rows: [['1', 'a'], ['2', 'b']] }, { columns: ['k', 'v'], rows: [['1', 'a'], ['2', 'c'], ['3', 'd']] }),
    { added: 1, changed: 1, removed: 0, columnsChanged: false });
});

test('prontidão em linguagem simples e lista do painel Publicar', () => {
  const base = { hasSource: true, hasTree: true, counts: { missing: 2, blocked: 0, inactive: 0 }, pendingRemap: 0, sampleXml: '<a/>', expectedXml: '', testResult: null };
  const items = readinessItems(base);
  assert.deepEqual(items.map((i) => i.text), ['2 campos obrigatórios sem origem', 'nenhum cenário com XML esperado', 'teste ainda não executado']);
  assert.equal(items[0].action, 'pending');
  const done = readinessItems({ ...base, counts: { missing: 0 }, expectedXml: '<b/>', testResult: { publishable: true, expectedXmlMatches: true } });
  assert.deepEqual(done.map((i) => i.text), ['Todos os campos obrigatórios têm origem', 'teste aprovado e igual ao esperado']);
  assert.equal(readinessItems({ ...base, counts: { missing: 1 } })[0].text, '1 campo obrigatório sem origem');
  assert.deepEqual(publishChecklist(base).map((i) => i.ok), [true, false, true, true, false]);

  // Regra com argumento faltando (ex.: coluna do lookupColumn) nunca conta como pronta.
  const incomplete = readinessItems({ ...base, counts: { missing: 0 }, incompleteRules: 1, expectedXml: '<b/>', testResult: { publishable: true, expectedXmlMatches: true } });
  assert.deepEqual(incomplete.map((i) => i.text), ['1 regra incompleta', 'teste aprovado e igual ao esperado']);
  assert.equal(incomplete[0].action, 'problems');
  assert.equal(publishChecklist({ ...base, incompleteRules: 2 })[2].ok, false);
});

test('"quando a lista estiver vazia": um item no escopo do pai, ida e volta pelo MappingTemplate', () => {
  const mappings = {
    '/Pedido/numero': { value: field('Numero') },
    '/Pedido/dataEmissao': { value: field('DataEmissao') },
    '/Pedido/item': { forEach: { collectionPath: 'Itens', whenEmpty: { '/Pedido/item/descricao': { value: literal('SEM ITENS') }, '/Pedido/item/valor': { value: literal(0) } } } },
    '/Pedido/item/descricao': { value: field('Descricao') },
    '/Pedido/item/valor': { value: field('Valor') },
  };
  const template = buildMappingTemplate(tree, mappings);
  const collection = template.collections[0];
  assert.deepEqual(collection.whenEmpty.fields.map((f) => [f.destinationElementName, f.value.value]), [['descricao', 'SEM ITENS'], ['valor', 0]]);
  assert.deepEqual(collection.itemContent.fields.map((f) => f.value.path), ['Descricao', 'Valor']);
  const back = mappingsFromTemplate(tree, template);
  assert.deepEqual(back.problems, []);
  assert.deepEqual(back.mappings, mappings);
  assert.match(summarize(mappings['/Pedido/item']), /lista vazia gera um item/);
  // sem whenEmpty, nada muda no JSON
  assert.equal('whenEmpty' in buildMappingTemplate(tree, { '/Pedido/item': { forEach: { collectionPath: 'Itens', whenEmpty: {} } } }).collections[0], false);
});

test('cenário com parâmetros da requisição e instante fixo; linhas de condição novas', () => {
  const { request } = buildPublication({
    templateId: 't', schema: {}, sourceSchema: {}, mapping: {}, sampleXml: '<a/>', expectedXml: '<b/>',
    parameters: [['municipio', '3550308'], ['', 'ignorado']], now: '2026-01-02T03:04:05-03:00',
  });
  assert.deepEqual(request.body.scenarios[0].parameters, { municipio: '3550308' });
  assert.equal(request.body.scenarios[0].now, '2026-01-02T03:04:05-03:00');
  const plain = buildPublication({ templateId: 't', schema: {}, sourceSchema: {}, mapping: {}, sampleXml: '<a/>', expectedXml: '<b/>' });
  assert.equal('parameters' in plain.request.body.scenarios[0], false);
  assert.deepEqual(scenarioContext([{ sourceXml: '<a/>', expectedXml: '<b/>', parameters: { x: '1' }, now: 'N' }]), { requestParameters: [['x', '1']], fixedNow: 'N' });
  assert.deepEqual(requestParameters([['a', 1]]), { a: '1' });
  const ge = conditionFromRuleNode({ $type: 'operator', operatorName: 'greaterOrEqual', arguments: [{ $type: 'field', path: 'v' }, { $type: 'literal', value: 1 }] });
  assert.equal(ge.children[0].operator, 'greaterOrEqual');
});

// ---------------------------------------------------------------- busca nas listas longas de campos
const { searchOptions, SEARCH_THRESHOLD } = await import('../../src/Tradux.Web/wwwroot/js/ui/searchSelect.js');

test('busca em lista longa: sem acento e sem caixa, todas as palavras, melhor casamento primeiro', () => {
  const options = [
    { value: '', label: '— escolha um campo —' },
    { value: 'Tomador.Endereco.Municipio', label: 'Tomador.Endereco.Municipio' },
    { value: 'Prestador.Municipio', label: 'Prestador.Municipio' },
    { value: 'Servico.CodigoMunicipioIncidencia', label: 'Servico.CodigoMunicipioIncidencia' },
    { value: 'root:Numero', label: '(raiz) Numero' },
    { value: 'Descricao', label: 'Descrição' },
  ];
  assert.deepEqual(searchOptions(options, 'municipio').map((o) => o.value),
    ['Tomador.Endereco.Municipio', 'Prestador.Municipio', 'Servico.CodigoMunicipioIncidencia']);
  assert.deepEqual(searchOptions(options, 'tomador munic').map((o) => o.value), ['Tomador.Endereco.Municipio']);
  assert.deepEqual(searchOptions(options, 'DESCRICAO').map((o) => o.value), ['Descricao']);
  assert.deepEqual(searchOptions(options, 'numero').map((o) => o.value), ['root:Numero']);
  assert.equal(searchOptions(options, '').length, options.length);
  assert.ok(SEARCH_THRESHOLD >= 8 && SEARCH_THRESHOLD <= 20);
});
