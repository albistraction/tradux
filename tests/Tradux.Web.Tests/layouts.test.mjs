// Versões de layout no editor (ADR-0030): módulo puro model/layouts.js.
import { test } from 'node:test';
import assert from 'node:assert/strict';

import {
  enableLayouts, addVariant, moveVariant, removeVariant, validateLayouts, layoutForApi, layoutsFromVersion, scenariosOf,
  layoutPublicationBody, pathProblem, splitValues, captureEditor, storedLayouts, validStoredLayouts, tagOptions, pathLabel,
} from '../../src/Tradux.Web/wwwroot/js/model/layouts.js';
import { fromStoredDraft } from '../../src/Tradux.Web/wwwroot/js/model/localDraft.js';

const editor = (tag) => ({ schema: { files: [], entryPoint: `${tag}.xsd` }, mappings: { '/DPS/numero': { value: { kind: 'field', path: tag } } }, history: { past: [1] } });

test('ativar cria a versão principal identificada por /*/@versao', () => {
  const layouts = enableLayouts(' 1.01 ', '1.01');
  assert.equal(layouts.active, 0);
  assert.deepEqual(layouts.variants[0].conditions, [{ path: '/*/@versao', values: '1.01', match: 'value' }]);
  assert.deepEqual(validateLayouts(layouts), []);
});

test('nova versão copia o DE-PARA da atual sem compartilhar objetos nem histórico', () => {
  const source = editor('a');
  const layouts = addVariant(enableLayouts('1.01', ''), '1.04', '1.04', source);
  const copy = layouts.variants[1].editor;
  copy.mappings['/DPS/numero'].value.path = 'b';
  assert.equal(source.mappings['/DPS/numero'].value.path, 'a');
  assert.equal(copy.history, undefined);
  assert.equal(layouts.variants[1].conditions[0].values, '1.04');
});

test('mover acompanha a versão em edição e remover não tira a ativa', () => {
  let layouts = addVariant(enableLayouts('1.01', ''), '1.04', '', editor('a'));
  layouts = moveVariant(layouts, 1, -1);
  assert.deepEqual(layouts.variants.map((v) => v.label), ['1.04', '1.01']);
  assert.equal(layouts.active, 1);
  assert.equal(removeVariant(layouts, 1), layouts);
  const removed = removeVariant(layouts, 0);
  assert.deepEqual(removed.variants.map((v) => v.label), ['1.01']);
  assert.equal(removed.active, 0);
});

test('validação pede rótulo único, caminho válido e valores; condições iguais valem (a ordem decide)', () => {
  const layouts = addVariant(enableLayouts('1.01', ''), '1.01', '', editor('a'));
  assert.match(validateLayouts(layouts).join(' '), /repetida/);
  layouts.variants[1].label = '1.04';
  layouts.variants[1].conditions = [{ path: '/*/@versao', values: '1.01' }]; // NT007 e NT009 declaram o mesmo versao
  assert.deepEqual(validateLayouts(layouts), []);
  layouts.variants[1].conditions = [{ path: '/*/@versao', values: '1.04' }, { path: '/*/#namespace', values: 'urn:x' }];
  assert.deepEqual(validateLayouts(layouts), []);
  layouts.variants[1].conditions = [];
  assert.match(validateLayouts(layouts).join(' '), /toda versão precisa de condição/);
  layouts.variants[1].conditions = [{ path: '//versao', values: '' }];
  const problems = validateLayouts(layouts).join(' ');
  assert.match(problems, /passo vazio/);
  assert.match(problems, /ao menos um valor/);
});

test('sintaxe do caminho igual à do serviço', () => {
  for (const ok of ['/*/@versao', '/DPS/infDPS/@versao', '/*/Cabecalho/Versao', '/*/#namespace']) assert.equal(pathProblem(ok), null, ok);
  for (const bad of ['versao', '/', '//x', '/*/@versao/x', '/@versao', '/*/n:infDPS', '/*/infDPS[1]', '/a/b/c/d/e/f/g/h/i']) {
    assert.notEqual(pathProblem(bad), null, bad);
  }
  assert.deepEqual(splitValues(' 1.01, 1.02 ;;1.03 '), ['1.01', '1.02', '1.03']);
});

test('corpo da publicação: principal + alternativas + cenários marcados com a versão', () => {
  const layouts = addVariant(enableLayouts('1.01', 'd1'), '1.04', '', editor('a'));
  layouts.variants[1].conditions = [{ path: '/*/@versao', values: '1.04, 1.04a' }];
  layouts.require = true;
  const body = (tag) => ({ schema: tag, sourceSchema: `${tag}-o`, mapping: { tag }, lookupTables: {}, scenarios: [{ name: 'XML de exemplo do editor', sourceXml: tag }] });

  const result = layoutPublicationBody(layouts, [body('p'), body('a')]);

  assert.equal(result.schema, 'p');
  assert.deepEqual(result.layout, { sourceLayout: '1.01', targetLayout: 'd1', conditions: [{ path: '/*/@versao', values: ['1.01'] }] });
  assert.equal(result.alternateLayouts[0].schema, 'a');
  assert.deepEqual(result.alternateLayouts[0].layout.conditions[0].values, ['1.04', '1.04a']);
  assert.equal(result.alternateLayouts[0].layout.targetLayout, null);
  assert.equal(result.requireLayoutIdentification, true);
  assert.deepEqual(result.scenarios.map((s) => [s.name, s.layout]), [['XML de exemplo do editor (1.01)', '1.01'], ['XML de exemplo do editor (1.04)', '1.04']]);
});

test('versão aberta da API vira o estado do painel, e cenários sem rótulo são da principal', () => {
  const version = {
    layout: { sourceLayout: '2.1', targetLayout: '1.01', conditions: [{ path: '/*/@versao', values: ['2.1'] }] },
    alternateLayouts: [{ layout: { sourceLayout: '2.0', targetLayout: null, conditions: [{ path: '/*/@versao', values: ['2.0', '2'] }] } }],
    requireLayoutIdentification: true,
  };
  const layouts = layoutsFromVersion(version);
  assert.deepEqual(layouts.variants.map((v) => [v.label, v.target, v.conditions[0].values]), [['2.1', '1.01', '2.1'], ['2.0', '', '2.0, 2']]);
  assert.equal(layouts.require, true);
  assert.equal(layoutsFromVersion({}), null);
  assert.deepEqual(layoutForApi(layouts.variants[1]).conditions[0].values, ['2.0', '2']);

  const scenarios = [{ name: 'a' }, { name: 'b', layout: '2.0' }, { name: 'c', layout: '2.1' }];
  assert.deepEqual(scenariosOf(scenarios, '2.1', '2.1').map((s) => s.name), ['a', 'c']);
  assert.deepEqual(scenariosOf(scenarios, '2.0', '2.1').map((s) => s.name), ['b']);
});

test('rascunho local guarda as versões sem histórico e descarta forma inválida', () => {
  const layouts = addVariant(enableLayouts('1.01', ''), '1.04', '', { ...captureEditor({ mappings: {} }), history: { past: [] } });
  layouts.variants[0].editor = { mappings: {}, history: { past: [1] } };
  const stored = JSON.parse(JSON.stringify(storedLayouts(layouts)));
  assert.equal(stored.variants[0].editor.history, undefined);
  layouts.variants[0].editor.testResult = { xml: 'x'.repeat(1000) }; // resultados não vão para o navegador (cota)
  assert.equal(storedLayouts(layouts).variants[0].editor.testResult, undefined);
  assert.ok(validStoredLayouts(stored));
  assert.equal(validStoredLayouts({ ...stored, active: 5 }), false);

  const current = { templateId: 'dps', isNew: true };
  assert.deepEqual(fromStoredDraft({ current, layouts: stored }).layouts.variants.map((v) => v.label), ['1.01', '1.04']);
  assert.equal(fromStoredDraft({ current, layouts: { variants: 'x' } }).layouts, null);
});

const dpsTree = {
  rootElementName: 'DPS',
  root: {
    name: '(dados)', path: '', type: 'object', children: [
      { name: '@versao', path: '@versao', type: 'text' },
      { name: 'infDPS', path: 'infDPS', type: 'object', children: [
        { name: '@Id', path: 'infDPS.@Id', type: 'text' },
        { name: 'gNovo', path: 'infDPS.gNovo', type: 'object', children: [{ name: 'x', path: 'infDPS.gNovo.x', type: 'text' }] },
        { name: 'itens', path: 'infDPS.itens', type: 'list', item: { name: '(item)', path: '', type: 'object', children: [{ name: 'v', path: 'v', type: 'text' }, { name: '$index', path: '$index', type: 'number' }] } },
      ] },
    ],
  },
};

test('as tags do XSD de origem viram caminhos do serviço, sem digitar', () => {
  assert.deepEqual(tagOptions(dpsTree).map((o) => o.value), [
    '/DPS/@versao', '/DPS/infDPS', '/DPS/infDPS/@Id', '/DPS/infDPS/gNovo', '/DPS/infDPS/gNovo/x', '/DPS/infDPS/itens', '/DPS/infDPS/itens/v']);
  assert.equal(tagOptions(dpsTree)[2].label, 'DPS › infDPS › @Id');
  for (const o of tagOptions(dpsTree)) assert.equal(pathProblem(o.value), null, o.value);
  assert.deepEqual(tagOptions(null), []);
  assert.equal(pathLabel('/*/@versao'), '(raiz) › @versao');
});

test('com o XSD de origem carregado, a versão nova é identificada pelo @versao da raiz dele', () => {
  assert.deepEqual(enableLayouts('NT007', '', dpsTree).variants[0].conditions, [{ path: '/DPS/@versao', values: 'NT007', match: 'value' }]);
});

test('condição "existe": sem valores, vai como match present e volta da API', () => {
  const layouts = enableLayouts('NT009', '');
  layouts.variants[0].conditions = [{ path: '/DPS/@versao', values: '1.01', match: 'value' }, { path: '/DPS/infDPS/gNovo', values: '', match: 'present' }];
  assert.deepEqual(validateLayouts(layouts), []);
  const api = layoutForApi(layouts.variants[0]);
  assert.deepEqual(api.conditions[1], { path: '/DPS/infDPS/gNovo', values: [], match: 'present' });
  const back = layoutsFromVersion({ layout: { sourceLayout: 'NT009', conditions: [{ path: '/DPS/infDPS/gNovo', values: [], match: 'Present' }] } });
  assert.equal(back.variants[0].conditions[0].match, 'present');

  layouts.variants[0].conditions = [{ path: '/DPS/#namespace', values: '', match: 'present' }];
  assert.equal(validateLayouts(layouts).length, 1);
  layouts.variants[0].conditions = [{ path: '/DPS/@versao', values: '', match: 'value' }];
  assert.match(validateLayouts(layouts)[0], /existe/);
});
