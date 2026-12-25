// Editor do tradutor de XML (ADR-0025). Telas: Templates, Tabelas de
// referência e o editor de um template (XSD de origem → XSD de destino →
// DE-PARA → teste → publicar). As versões são do serviço; o navegador só
// guarda a edição em andamento, para não perdê-la ao recarregar a página.
//
// Este módulo guarda o estado, executa as ações e liga os painéis (ui/) aos
// módulos puros (model/).

import * as api from './api.js';
import { h, replaceChildren, css } from './ui/dom.js';
import { icon } from './ui/icons.js';
import { toast } from './ui/toast.js';
import { confirmDialog, openDialog } from './ui/dialog.js';
import { openPicker, closePopover, isPickerOpen } from './ui/popover.js';
import { sourceTree, destinationTree } from './ui/trees.js';
import { rulePanel } from './ui/rulePanel.js';
import { testArea } from './ui/testPanel.js';
import { publishPanel, versionsPanel } from './ui/publishPanel.js';
import { assistantPanel } from './ui/assistantPanel.js';
import { homeView } from './ui/home.js';
import { tablesPanel } from './ui/tablesPanel.js';
import { referenceTablesView, republishReport } from './ui/referenceTables.js';
import { schemaPicker, emptyPicker, entryPointOf } from './ui/schemaPicker.js';
import { schemaChangesPanel } from './ui/schemaChangesPanel.js';
import { layoutsPanel } from './ui/layoutsPanel.js';
import {
  captureEditor, enableLayouts, addVariant, moveVariant, removeVariant, validateLayouts, layoutsFromVersion, scenariosOf,
  layoutPublicationBody, layoutForApi,
} from './model/layouts.js';
import { buildPublication, sampleScenario, scenarioContext, requestParameters, TEMPLATE_NAME } from './model/publish.js';
import { buildMappingTemplate, mappingsFromTemplate } from './model/mappingTemplate.js';
import { field, validate, describe as describeRule } from './model/ruleNodes.js';
import { scopeNode, findNode, valueFields, collectionFields, withRootFields } from './model/sourceTree.js';
import { rowsFromApi, tablesForApi, duplicateProblems } from './model/lookupTables.js';
import { criticalByPath } from './model/diagnostics.js';
import { saveLocalDraft, readLocalDraft, discardLocalDraft } from './model/localDraft.js';
import { readFileAsBase64 } from './model/files.js';
import {
  applySchemaChanges, moveOrphan, discardOrphan, changeMarks, accepts, mergeOrphans, inactiveMappings,
} from './model/schemaChanges.js';
import {
  computeStatus, statusCounts, scopeChain, findDestination, validateDraft, pruneMappings, isRepeatable,
  removeSubtree, summarize, withCollection,
} from './model/draft.js';
import { normalizeCatalog } from './model/operatorCatalog.js';
import { scopeChains, sourceChip, sourceUsage, entryRefs, lineageKey } from './model/lineage.js';
import { suggestMappings } from './model/autoMap.js';
import { emptyHistory, record, undo as undoHistory, redo as redoHistory, canUndo, canRedo } from './model/history.js';
import { nextPending, ancestorKeys, normalizeQuery } from './model/treeView.js';
import { readinessItems, publishChecklist } from './model/readiness.js';
import {
  emptyTable, tableFromApi, tableForApi, validateTable, setCell, addRow, removeRow, addColumn, renameColumn, removeColumn,
  parseTableFile, importSummary, TABLE_NAME,
} from './model/referenceTables.js';

const freshEditor = () => ({
  schema: null, // { files: [{ name, contentBase64 }], entryPoint, rootElementName }
  tree: null, // resposta de /v1/design/schema
  sourceSchema: null,
  sourceTree: null, // resposta de /v1/design/source-schema
  pickers: { source: emptyPicker(), destination: emptyPicker() },
  sampleXml: '',
  requestParameters: [],
  fixedNow: '',
  mappings: {},
  schemaChanges: null, // troca do XSD de destino (ADR-0017): { report, orphans }
  schemaChangesError: null,
  lookupTables: {},
  selectedPath: null,
  expectedXml: '',
  testResult: null,
  testError: null,
  qualityResult: null,
  qualityError: null,
  qualityStale: false,
  publishProblems: [],
  publishResult: null,
  publishError: null,
  localProblems: [],
  versions: [],
  versionsError: null,
  baseline: null, // MappingTemplate+tabelas da versão aberta (JSON), para "alterações não publicadas"
  history: emptyHistory(),
  assistant: freshAssistant(),
  layouts: null, // versões de layout do template (ADR-0030); ver model/layouts.js
  layoutsBaseline: null, // layoutsFingerprint() da versão aberta/publicada
});

/** Painel do assistente (ADR-0028): pedido, propostas e escolha do autor. A chave fica em api.js (sessionStorage). */
function freshAssistant() {
  return { busy: false, error: null, result: null, proposals: [], instruction: '', sendSample: false, keyDraft: '' };
}

const freshUi = () => ({
  collapsedDest: new Set(),
  collapsedSource: new Set(),
  destQuery: '',
  sourceQuery: '',
  onlyPending: false,
  focusDest: null,
  focusSource: null,
  sourceKey: null,
  side: null, // 'publish' | 'versions' | 'layouts' | 'tables' | 'assistant'
  testTab: 'result',
  setupOpen: false,
  whenEmptyOpen: null,
});

const state = {
  operators: [],
  catalog: [],
  apiError: null,
  view: 'home',
  templates: null,
  templatesError: null,
  newTemplateName: '',
  homeQuery: '',
  homeError: null,
  current: null, // { templateId, isNew, baseVersion }
  busy: false,
  notice: null,
  connectOpen: false,
  referenceTables: [], // resumo (nome, colunas) para as regras
  assistantStatus: 'loading', // 'loading' | 'available' | 'unavailable' | 'error'
  assistantStatusError: null,
  rt: { list: null, error: null, unavailable: false, current: null, table: null, saved: null, versions: null, dirty: false, tab: 'data', page: 0 },
  ui: freshUi(),
  ...freshEditor(),
};

const $ = (id) => document.getElementById(id);
// Rascunho que não cabe no navegador (várias versões de layout com XSDs grandes): avisa uma vez,
// a edição continua em memória (revisão da Fase 24, I6).
let draftSaveWarned = false;
const save = () => {
  if (saveLocalDraft(state)) {
    draftSaveWarned = false;
  } else if (!draftSaveWarned) {
    draftSaveWarned = true;
    toast({ text: 'A edição não coube no armazenamento do navegador: ela continua aberta, mas se perde ao recarregar a página. Publique para não perdê-la.' });
  }
};
const sourceRoot = () => state.sourceTree?.root ?? null;

function restore() {
  try {
    const stored = readLocalDraft();
    if (stored) Object.assign(state, freshEditor(), stored, { history: emptyHistory() });
  } catch (e) {
    discardLocalDraft();
    state.notice = `A edição guardada no navegador era inválida e foi descartada (${e.message}).`;
  }
}

/** JSON comparável do que a próxima versão publicaria (para "alterações não publicadas"); padrão: a versão em edição. */
function draftFingerprint(editor = state) {
  if (!editor.tree) return null;
  try {
    return JSON.stringify({ m: buildMappingTemplate(editor.tree.root, editor.mappings), t: tablesForApi(editor.lookupTables) });
  } catch {
    return 'incompleto';
  }
}

/**
 * JSON comparável das versões de layout (rótulos, condições, ordem, exigir identificação e o
 * DE-PARA de cada versão); null sem versões de layout. Versão nova ou configuração mudada aparece
 * como "alterações não publicadas" (revisão da Fase 24, I5).
 */
function layoutsFingerprint() {
  if (!state.layouts) return null;
  return JSON.stringify({
    r: Boolean(state.layouts.require),
    v: state.layouts.variants.map((v, i) => ({
      l: layoutForApi(v),
      f: i === state.layouts.active ? draftFingerprint(state) : v.editor ? draftFingerprint(v.editor) : null,
    })),
  });
}

// ---------------------------------------------------------------- navegação

const ROUTES = { home: '#/templates', editor: '#/editor', tables: '#/tabelas' };

function go(view, extra = '') {
  const hash = ROUTES[view] + extra;
  if (location.hash !== hash) location.hash = hash;
  else route();
}

function route() {
  const hash = location.hash || '#/templates';
  closePopover();
  if (hash.startsWith('#/tabelas')) {
    state.view = 'tables';
    const name = decodeURIComponent(hash.slice('#/tabelas/'.length));
    if (hash.startsWith('#/tabelas/') && name) {
      if (state.rt.current !== name) openReferenceTable(name);
    } else {
      state.rt = { ...state.rt, current: null, table: null, saved: null, versions: null, error: null, problems: [] };
      loadReferenceTables();
    }
  } else if (hash.startsWith('#/editor') && state.current) {
    state.view = 'editor';
  } else {
    state.view = 'home';
    loadTemplates();
  }

  render();
}

// ---------------------------------------------------------------- tela inicial

async function loadTemplates() {
  state.templatesError = null;
  if (!api.hasCredential()) {
    state.templates = null;
    render();
    return;
  }

  try {
    state.templates = await api.listTemplates();
  } catch (e) {
    state.templates = null;
    state.templatesError = e.message;
  }

  render();
}

async function newTemplate() {
  const name = state.newTemplateName.trim();
  state.homeError = null;
  if (!TEMPLATE_NAME.test(name)) {
    state.homeError = 'Nome do template: use letras, dígitos, ".", "-" ou "_" (ex.: dps-municipio).';
    render();
    return;
  }

  if (state.templates?.some((t) => t.templateId === name)) {
    state.homeError = `Já existe o template "${name}": abra-o para publicar uma nova versão.`;
    render();
    return;
  }

  if (state.current && !(await confirmDialog({
    title: `Descartar a edição de "${state.current.templateId}"?`,
    body: 'A edição em andamento ainda não foi publicada e será perdida.',
    confirmLabel: 'Descartar e criar',
    danger: true,
  }))) return;

  Object.assign(state, freshEditor(), { current: { templateId: name, isNew: true, baseVersion: null }, newTemplateName: '', notice: null, ui: freshUi() });
  save();
  go('editor');
}

/** Abre uma versão publicada (a ativa, se não informada) — o ponto de partida da próxima versão. */
async function openVersion(templateId, version, { confirmed = false, operation = 'default' } = {}) {
  const sameTemplate = state.current?.templateId === templateId && (state.current?.operation ?? 'default') === operation;
  if (!confirmed && state.current && !sameTemplate && !(await confirmDialog({
    title: `Descartar a edição de "${state.current.templateId}"?`,
    body: 'A edição em andamento ainda não foi publicada e será perdida.',
    confirmLabel: 'Descartar e abrir',
    danger: true,
  }))) return;

  state.busy = true;
  state.homeError = null;
  render();
  try {
    const target = version ?? state.templates?.find((t) => t.templateId === templateId && t.operation === operation)?.activeVersion;
    if (!target) throw new Error(`O template "${templateId}" não tem versão publicada.`);
    const v = await api.getVersion(templateId, target, operation);
    const [tree, sourceTreeResult] = await Promise.all([
      api.describeSchema(v.schema),
      v.sourceSchema ? api.describeSourceSchema(v.sourceSchema) : Promise.resolve(null),
    ]);
    const { mappings, problems } = mappingsFromTemplate(tree.root, v.mapping);
    const layouts = layoutsFromVersion(v);
    const principalLabel = v.layout?.sourceLayout;
    const ownScenarios = layouts ? scenariosOf(v.scenarios, principalLabel, principalLabel) : v.scenarios;
    const { sampleXml, expectedXml } = sampleScenario(ownScenarios);
    const context = scenarioContext(ownScenarios);
    if (layouts) {
      // Versões de layout alternativas (ADR-0030): cada uma com as próprias árvores, DE-PARA e cenário.
      const alternates = await Promise.all((v.alternateLayouts ?? []).map(async (a) => {
        const [aTree, aSource] = await Promise.all([
          api.describeSchema(a.schema),
          a.sourceSchema ? api.describeSourceSchema(a.sourceSchema) : Promise.resolve(null),
        ]);
        const loaded = mappingsFromTemplate(aTree.root, a.mapping);
        problems.push(...loaded.problems.map((p) => `[${a.layout.sourceLayout}] ${p}`));
        const own = scenariosOf(v.scenarios, a.layout.sourceLayout, principalLabel);
        const editor = {
          ...captureEditor(freshEditor()),
          schema: a.schema,
          tree: aTree,
          sourceSchema: a.sourceSchema ?? null,
          sourceTree: aSource,
          mappings: loaded.mappings,
          lookupTables: rowsFromApi(a.lookupTables ?? {}),
          ...sampleScenario(own),
          ...scenarioContext(own),
          selectedPath: aTree.root.path,
        };
        return { ...editor, baseline: draftFingerprint(editor) };
      }));
      alternates.forEach((editor, i) => { layouts.variants[i + 1].editor = editor; });
    }

    Object.assign(state, freshEditor(), {
      current: { templateId, operation, isNew: false, baseVersion: v.version, owner: v.owner ?? 'api' },
      schema: v.schema,
      tree,
      sourceSchema: v.sourceSchema ?? null,
      sourceTree: sourceTreeResult,
      mappings,
      lookupTables: rowsFromApi(v.lookupTables),
      sampleXml,
      expectedXml,
      requestParameters: context.requestParameters,
      fixedNow: context.fixedNow,
      selectedPath: tree.root.path,
      layouts,
      ui: freshUi(),
      notice: problems.length > 0
        ? `Versão ${v.version} aberta, mas ${problems.length} regra(s) não puderam ser representadas no editor e não iriam na próxima versão: ${problems.join(' ')}`
        : null,
    });
    state.baseline = draftFingerprint();
    state.layoutsBaseline = layoutsFingerprint();
    if (!v.sourceSchema) state.notice = `${state.notice ?? ''} Esta versão não tem XSD de origem: carregue-o para publicar a próxima.`.trim();
    if (problems.length === 0) toast({ text: `Versão ${v.version} de "${templateId}" aberta.` });
    save();
    await loadVersions();
    go('editor');
  } catch (e) {
    if (state.view === 'home') state.homeError = e.message;
    else state.publishError = e.message;
  } finally {
    state.busy = false;
    render();
  }
}

async function loadVersions() {
  state.versionsError = null;
  if (!state.current || state.current.isNew) {
    state.versions = [];
    return;
  }

  try {
    state.versions = await api.listVersions(state.current.templateId, state.current.operation);
  } catch (e) {
    state.versionsError = e.message;
  }
}

async function runRollback(version) {
  if (!(await confirmDialog({
    title: `Reativar a versão ${version}?`,
    body: `O serviço passa a converter "${state.current.templateId}" com a versão ${version}. A edição atual não muda.`,
    confirmLabel: 'Reativar',
  }))) return;
  state.busy = true;
  state.publishError = null;
  render();
  try {
    const result = await api.rollback(state.current.templateId, version, state.current.operation);
    if (result?.success) toast({ text: `Versão ${result.activeVersion} reativada. A edição atual não mudou.` });
    else state.publishError = `${result?.code ? `[${result.code}] ` : ''}${result?.error ?? 'Reativação recusada.'}`;
    await loadVersions();
  } catch (e) {
    state.publishError = e.message;
  } finally {
    state.busy = false;
    render();
  }
}

// ---------------------------------------------------------------- ações do editor

const snapshot = () => JSON.stringify({ mappings: state.mappings, schemaChanges: state.schemaChanges, lookupTables: state.lookupTables });

/** Muda o DE-PARA: o último teste fica desatualizado, a mudança entra no desfazer e a edição é guardada no navegador. */
function update(mutator) {
  const before = snapshot();
  mutator(state);
  const after = snapshot();
  if (before !== after) {
    const active = document.activeElement;
    const typing = active && (active.tagName === 'INPUT' || active.tagName === 'TEXTAREA') ? active.getAttribute('aria-label') ?? active.id : null;
    state.history = record(state.history, before, { key: typing });
  }

  state.testResult = state.testResult && { ...state.testResult, stale: true };
  state.qualityStale = state.qualityResult !== null;
  save();
  render();
}

/** Mudança que não é do DE-PARA (XML de exemplo, parâmetros): só guarda, sem desfazer. */
function updateInputs(mutator) {
  mutator(state);
  state.testResult = state.testResult && { ...state.testResult, stale: true };
  save();
  render();
}

function applySnapshot(json) {
  const value = JSON.parse(json);
  state.mappings = value.mappings;
  state.schemaChanges = value.schemaChanges;
  state.lookupTables = value.lookupTables;
  state.testResult = state.testResult && { ...state.testResult, stale: true };
  save();
  render();
}

function undo() {
  const result = undoHistory(state.history, snapshot());
  if (!result) return;
  state.history = result.history;
  applySnapshot(result.snapshot);
  toast({ text: 'Alteração desfeita.', action: { label: 'Refazer', run: redo } });
}

function redo() {
  const result = redoHistory(state.history, snapshot());
  if (!result) return;
  state.history = result.history;
  applySnapshot(result.snapshot);
}

/** Carrega o XSD escolhido de um dos lados ('source' | 'destination'). */
async function loadXsd(side) {
  const picker = state.pickers[side];
  if (picker.files.length === 0) {
    picker.error = SCHEMA_PANELS[side].noFiles;
    render();
    return;
  }

  picker.busy = true;
  picker.error = null;
  render();
  try {
    const upload = {
      files: await Promise.all(picker.files.map(async (f) => ({ name: f.name, contentBase64: await readFileAsBase64(f) }))),
      entryPoint: entryPointOf(picker),
      rootElementName: picker.rootDraft.trim() || null,
    };
    if (side === 'source') await useSourceSchema(upload);
    else await useDestinationSchema(upload);
    if (state.tree && state.sourceTree) state.ui.setupOpen = false;
  } catch (e) {
    state.pickers[side].error = e.message;
  } finally {
    state.pickers[side].busy = false;
    render();
  }
}

async function useSourceSchema(sourceSchema) {
  const tree = await api.describeSourceSchema(sourceSchema);
  update((s) => {
    s.sourceSchema = sourceSchema;
    s.sourceTree = tree;
    s.pickers.source = { ...s.pickers.source, error: null };
    s.testResult = null;
  });
}

async function useDestinationSchema(schema) {
  // XSD novo sobre um DE-PARA existente: compara antes de trocar, para mostrar o que mudou (ADR-0017).
  const previousRoot = state.tree && state.schema ? state.tree.root : null;
  const report = previousRoot
    ? await api.compareSchemas({ before: state.schema, after: schema, mapping: buildMappingTemplate(previousRoot, state.mappings) })
    : null;
  const tree = await api.describeSchema(schema);
  update((s) => {
    s.schema = schema;
    s.tree = tree;
    s.pickers.destination = { ...s.pickers.destination, error: null };
    s.schemaChangesError = null;
    if (report && !report.identical) {
      const applied = applySchemaChanges(tree.root, s.mappings, report, previousRoot);
      s.mappings = applied.mappings;
      s.schemaChanges = { report, orphans: mergeOrphans(s.schemaChanges?.orphans, applied.orphans, tree.root, applied.mappings) };
    } else {
      s.mappings = pruneMappings(tree.root, s.mappings);
      if (report?.identical) toast({ text: 'O XSD novo é idêntico ao atual: nada mudou.' });
    }
    s.selectedPath = tree.root.path;
    s.testResult = null;
  });
  // Desfazer não atravessa a troca de XSD (os caminhos de destino mudaram).
  state.history = emptyHistory();
  render();
}

function testRequestExtras() {
  const parameters = requestParameters(state.requestParameters);
  const extras = {};
  if (Object.keys(parameters).length > 0) extras.parameters = parameters;
  if (state.fixedNow.trim()) extras.now = state.fixedNow.trim();
  return extras;
}

async function runTest() {
  if (testCollapsed()) setTestCollapsed(false); // testar mostra o resultado
  state.testError = null;
  state.localProblems = [];
  state.ui.testTab = 'result';
  if (!state.tree) {
    state.testError = 'Carregue o XSD de destino primeiro.';
    render();
    return;
  }

  const inputProblems = [
    !state.sourceSchema && 'Carregue o XSD de origem.',
    !state.sampleXml.trim() && 'Cole um XML de exemplo no formato do XSD de origem para testar.',
  ].filter(Boolean);
  if (inputProblems.length > 0) {
    state.testError = inputProblems.join(' ');
    render();
    return;
  }

  if (!(await ensureCatalog())) {
    state.testError = 'Não foi possível carregar as transformações do serviço. Confira se a API está no ar e a credencial, e tente de novo.';
    render();
    return;
  }

  state.localProblems = [...validateDraft(state.tree.root, state.mappings, state.operators), ...duplicateProblems(state.lookupTables)];
  if (state.localProblems.length > 0) {
    render();
    return;
  }

  state.busy = true;
  render();
  try {
    const expectedXml = state.expectedXml.trim() ? state.expectedXml : null; // em branco = sem comparação
    const result = await api.testDraft({
      schema: state.schema,
      mapping: buildMappingTemplate(state.tree.root, state.mappings),
      sourceSchema: state.sourceSchema,
      sourceXml: state.sampleXml,
      lookupTables: tablesForApi(state.lookupTables),
      expectedXml,
      ...testRequestExtras(),
    });
    // A comparação mostrada é sempre a do teste, mesmo que o campo seja editado depois.
    state.testResult = { ...result, testedExpectedXml: expectedXml };
  } catch (e) {
    state.testError = e.message;
    state.testResult = null;
  } finally {
    state.busy = false;
    render();
  }
}

/** Testes estruturais automáticos — dados gerados pela suíte, não o XML de exemplo. */
async function runQuality() {
  if (testCollapsed()) setTestCollapsed(false);
  state.qualityError = null;
  state.ui.testTab = 'quality';
  if (!state.tree) {
    state.qualityError = 'Carregue o XSD de destino primeiro.';
    render();
    return;
  }

  if (!(await ensureCatalog())) {
    state.qualityError = 'Não foi possível carregar as transformações do serviço. Confira se a API está no ar e a credencial, e tente de novo.';
    render();
    return;
  }

  const problems = validateDraft(state.tree.root, state.mappings, state.operators);
  if (problems.length > 0) {
    state.localProblems = problems;
    state.ui.testTab = 'result';
    render();
    return;
  }

  state.busy = true;
  render();
  try {
    const parameters = requestParameters(state.requestParameters);
    state.qualityResult = await api.checkQuality({
      schema: state.schema,
      mapping: buildMappingTemplate(state.tree.root, state.mappings),
      lookupTables: tablesForApi(state.lookupTables),
      ...(Object.keys(parameters).length ? { parameters } : {}),
    });
    state.qualityStale = false;
  } catch (e) {
    state.qualityError = e.message;
    state.qualityResult = null;
  } finally {
    state.busy = false;
    render();
  }
}

const nextVersion = () => (state.versions?.length ? Math.max(...state.versions.map((v) => v.version)) : 0) + 1;

/** Pedido de publicação de uma versão de layout (ou do template sem versões): problemas locais + corpo. */
function variantPublication(editor) {
  let mapping = null;
  const problems = [];
  if (editor.tree) {
    problems.push(...validateDraft(editor.tree.root, editor.mappings, state.operators));
    if (problems.length === 0) mapping = buildMappingTemplate(editor.tree.root, editor.mappings);
  }

  const pendingRemap = editor.schemaChanges?.orphans.length ?? 0;
  if (pendingRemap > 0) {
    problems.push(`Há ${pendingRemap} mapeamento(s) do XSD anterior para remapear ou descartar (acima da árvore de destino).`);
  }
  const inactive = editor.schemaChanges && editor.tree ? inactiveMappings(editor.tree.root, editor.mappings).length : 0;
  if (inactive > 0) {
    problems.push(`Há ${inactive} mapeamento(s) que o serviço ignoraria (bloco que passou a se repetir sem lista de origem): escolha a lista ou descarte.`);
  }

  const { problems: missing, request } = buildPublication({
    templateId: state.current?.templateId,
    schema: editor.schema,
    sourceSchema: editor.sourceSchema,
    mapping,
    lookupTables: tablesForApi(editor.lookupTables),
    sampleXml: editor.sampleXml,
    expectedXml: editor.expectedXml,
    parameters: editor.requestParameters,
    now: editor.fixedNow,
  });
  return { problems: [...problems, ...missing], request };
}

/** Publica a próxima versão: a API só aceita se compilação, testes estruturais e cenário passarem (em toda versão de layout). */
async function runPublish() {
  state.publishError = null;
  state.publishResult = null;
  if (!(await ensureCatalog())) {
    state.publishError = 'Não foi possível carregar as transformações do serviço. Confira se a API está no ar e a credencial, e tente de novo.';
    render();
    return;
  }

  let request = null;
  if (state.layouts) {
    // Versões de layout (ADR-0030): uma publicação com todas, na ordem do painel Layouts.
    const editors = state.layouts.variants.map((v, i) => (i === state.layouts.active ? captureEditor(state) : v.editor));
    const missing = editors.map((e, i) => (e ? null : state.layouts.variants[i].label)).filter(Boolean);
    if (missing.length > 0) {
      // Rascunho guardado sem o DE-PARA de uma versão: nunca publica sem ela (nada some em silêncio).
      state.publishProblems = missing.map((label) => `Layout ${label}: o DE-PARA desta versão não está carregado; reabra a versão publicada ou remova esta versão.`);
      render();
      return;
    }
    const parts = editors.map(variantPublication);
    const name = (i) => state.layouts.variants[i].label;
    const nameProblems = parts.flatMap((p) => p.problems.filter((x) => x.startsWith('Informe o nome') || x.startsWith('Nome do template')));
    state.publishProblems = [
      ...validateLayouts(state.layouts),
      ...new Set(nameProblems),
      ...parts.flatMap((p, i) => p.problems.filter((x) => !nameProblems.includes(x)).map((x) => `Layout ${name(i)}: ${x}`)),
    ];
    if (state.publishProblems.length === 0) {
      request = { templateId: parts[0].request.templateId, body: layoutPublicationBody(state.layouts, parts.map((p) => p.request.body)) };
    }
  } else {
    const part = variantPublication(state);
    state.publishProblems = part.problems;
    request = part.request;
  }

  if (!request || state.publishProblems.length > 0) {
    render();
    return;
  }

  state.busy = true;
  render();
  try {
    const operation = state.current?.operation ?? 'default';
    state.publishResult = await api.publishTemplate(request.templateId, request.body, operation);
    if (state.publishResult?.success) {
      state.current = { templateId: request.templateId, operation, isNew: false, baseVersion: state.publishResult.snapshotVersion };
      state.baseline = draftFingerprint();
      for (const v of state.layouts?.variants ?? []) {
        if (v.editor) v.editor.baseline = draftFingerprint(v.editor);
      }
      state.layoutsBaseline = layoutsFingerprint();
      toast({ text: `Versão ${state.publishResult.snapshotVersion} publicada.` });
      save();
      await loadVersions();
    }
  } catch (e) {
    state.publishError = e.message;
  } finally {
    state.busy = false;
    render();
  }
}

// ---------------------------------------------------------------- versões de layout (ADR-0030)

/** Altera rótulos, condições e opções; os editores guardados das versões não são copiados. */
function changeLayouts(mutate, { redraw = false } = {}) {
  const editors = state.layouts.variants.map((v) => v.editor);
  const copy = structuredClone({ ...state.layouts, variants: state.layouts.variants.map((v) => ({ ...v, editor: null })) });
  const next = mutate(copy);
  next.variants.forEach((v, i) => { v.editor = editors[i]; });
  state.layouts = next;
  save();
  if (redraw) render();
  else renderTemplateHeader();
}

/** Troca a versão de layout em edição: guarda os campos da atual e carrega os da escolhida. */
function switchLayout(index) {
  const layouts = state.layouts;
  if (!layouts || index === layouts.active || !layouts.variants[index]?.editor) return;
  layouts.variants[layouts.active].editor = captureEditor(state);
  const target = layouts.variants[index].editor;
  layouts.variants[index].editor = null;
  layouts.active = index;
  // Versão vinda do rascunho guardado não traz seletores/resultados: completa com os de um editor novo.
  Object.assign(state, captureEditor(freshEditor()), target, { history: target.history ?? emptyHistory() });
  state.ui = { ...freshUi(), side: state.ui.side };
  toast({ text: `Editando a versão de layout ${layouts.variants[index].label}.` });
  save();
  render();
}

function enableLayoutVersions(label, target) {
  state.layouts = enableLayouts(label, target, state.sourceTree);
  save();
  render();
}

/** Nova versão de layout copiada da atual (DE-PARA, XSDs e cenário) e já em edição. */
function cloneLayout(label, target) {
  const layouts = state.layouts;
  if (layouts.variants.some((v) => v.label === label)) {
    toast({ text: `Já existe a versão de layout ${label}.` });
    return;
  }

  const added = addVariant(layouts, label, target, captureEditor(state));
  state.layouts = added;
  switchLayout(added.variants.length - 1);
  state.notice = `Versão de layout ${label} criada a partir da ${layouts.variants[layouts.active].label}. Carregue os XSDs da ${label}: as mudanças do destino aparecem para remapear.`;
  render();
}

async function removeLayout(index) {
  const v = state.layouts.variants[index];
  if (!(await confirmDialog({
    title: `Remover a versão de layout ${v.label}?`,
    body: 'O DE-PARA e o cenário dela saem da próxima versão do template. Versões já publicadas não mudam.',
    confirmLabel: 'Remover',
    danger: true,
  }))) return;
  state.layouts = removeVariant(state.layouts, index);
  save();
  render();
}

/** Campos de origem disponíveis para um nó de destino (respeitando as repetições). */
function scopeFor(path) {
  const root = sourceRoot();
  if (!state.tree || !root) return { scope: null, label: '(origem)', missingBlock: false, chain: [] };
  const chain = scopeChain(state.tree.root, state.mappings, path);
  if (chain.includes(null)) return { scope: null, label: '—', missingBlock: true, chain };
  const scope = scopeNode(root, chain);
  const label = chain.length === 0 ? `<${state.sourceTree?.rootElementName ?? 'origem'}> (raiz)` : chain.map((c) => `cada item de ${c}`).join(' › ');
  return { scope, label, missingBlock: false, chain };
}

/** Mapeia o campo de origem (chave "caminho" ou "root:caminho") no destino. */
function mapSource(destinationPath, sourceKey) {
  const node = findDestination(state.tree.root, destinationPath);
  if (!node || !node.mappable) return;
  const fromRoot = sourceKey.startsWith('root:');
  const sourcePath = fromRoot ? sourceKey.slice(5) : sourceKey;
  const { scope, chain } = scopeFor(destinationPath);
  const source = fromRoot ? findNode(sourceRoot(), sourcePath) : findNode(scope, sourcePath);
  if (!source) {
    state.notice = `"${sourcePath}" não existe no escopo de "${node.name}". Selecione o destino primeiro para ver os campos do escopo dele.`;
    state.selectedPath = destinationPath;
    render();
    return;
  }

  const composite = source.type === 'list' || source.type === 'object';
  if (node.kind === 'Scalar') {
    if (composite) {
      state.notice = `"${sourcePath}" é ${source.type === 'list' ? 'uma lista' : 'um objeto'}; escolha um campo simples para "${node.name}".`;
      render();
      return;
    }

    update((s) => {
      s.mappings[destinationPath] = { ...(s.mappings[destinationPath] ?? {}), value: field(sourcePath, fromRoot && chain.length > 0 ? 'root' : undefined) };
      s.selectedPath = destinationPath;
      s.notice = null;
    });
  } else if (isRepeatable(node)) {
    if (!composite || fromRoot) {
      state.notice = `"${node.name}" se repete: escolha uma lista do escopo (ou um objeto, como um item só); "${sourcePath}" não serve.`;
      render();
      return;
    }

    update((s) => {
      s.mappings[destinationPath] = { forEach: withCollection(s.mappings[destinationPath]?.forEach, sourcePath, source.type === 'object') };
      s.selectedPath = destinationPath;
      s.notice = null;
    });
  }
}

/** Seleciona um nó de destino; `scroll` traz o nó para a vista e foca a linha. */
function selectPath(path, { scroll = false, focus = false } = {}) {
  state.selectedPath = path;
  state.ui.focusDest = path;
  // Expande os ancestrais para o nó aparecer.
  if (state.tree) for (const key of ancestorKeys(state.tree.root, path)) state.ui.collapsedDest.delete(key);
  render();
  const row = document.querySelector(`#dest-pane .dest-node[data-key="${CSS.escape(path)}"]`);
  if (scroll) row?.scrollIntoView({ block: 'center' });
  if (focus) row?.focus({ preventScroll: !scroll });
}

function goToPending(direction = 1) {
  if (!state.tree) return;
  const status = computeStatus(state.tree.root, state.mappings);
  const path = nextPending(state.tree.root, status, state.selectedPath, direction);
  if (!path) {
    toast({ text: 'Nenhum campo obrigatório pendente.' });
    return;
  }

  selectPath(path, { scroll: true, focus: true });
}

/** "Mapear de…": busca de campo de origem compatível com o destino selecionado (teclado: M). */
function openSourcePicker(anchor) {
  const node = state.tree && state.selectedPath ? findDestination(state.tree.root, state.selectedPath) : null;
  if (!node || !node.mappable || !(node.kind === 'Scalar' || (node.kind === 'Complex' && isRepeatable(node) && node !== state.tree.root))) {
    toast({ text: 'Selecione um campo de destino que recebe valor (ou um bloco que se repete) e pressione M.' });
    return;
  }

  const { scope, chain } = scopeFor(node.path);
  if (!scope) return;
  const items = node.kind === 'Scalar'
    ? [...valueFields(scope).map((f) => ({ value: f.path, label: f.path, description: f.label.replace(f.path, '').trim(), group: chain.length ? `Cada item de ${chain[chain.length - 1]}` : 'Campos da entrada' })),
      ...(chain.length ? valueFields(sourceRoot()).map((f) => ({ value: `root:${f.path}`, label: f.path, description: 'raiz da entrada: o mesmo valor em todos os itens', group: 'Raiz da entrada' })) : [])]
    : collectionFields(scope).map((f) => ({ value: f.path, label: f.path, description: f.single ? 'objeto único: 1 item' : 'lista', group: 'Listas do escopo' }));
  openPicker({
    anchor: anchor ?? document.querySelector(`#dest-pane .dest-node[data-key="${CSS.escape(node.path)}"]`) ?? document.body,
    label: `Mapear ${node.name} de`,
    placeholder: 'Buscar campo de origem…',
    items,
    search: (all, q) => {
      const n = normalizeQuery(q);
      return n ? all.filter((i) => normalizeQuery(i.label).includes(n)).map((i) => ({ ...i })) : all;
    },
    onPick: (key) => {
      mapSource(node.path, key);
      selectPath(node.path, { focus: true });
    },
    emptyText: 'Nenhum campo compatível com esse nome.',
  });
}

/** Sugestões por nome e tipo, confirmadas em lote. */
async function openAutoMap() {
  if (!state.tree || !sourceRoot()) return;
  const suggestions = suggestMappings(state.tree.root, state.mappings, sourceRoot());
  if (suggestions.length === 0) {
    toast({ text: 'Nenhuma sugestão: os campos sem origem não têm nome parecido na origem.' });
    return;
  }

  const chosen = new Set(suggestions.filter((s) => s.score >= 0.9).map((s) => s.destinationPath));
  const accepted = await openDialog({
    title: 'Sugestões de origem',
    wide: true,
    render: (close) => {
      const applyButton = h('button', { type: 'button', class: 'primary', 'data-confirm': '', onclick: () => close([...chosen]) }, '');
      const refresh = () => { applyButton.textContent = `Aplicar ${chosen.size} sugestão(ões)`; applyButton.disabled = chosen.size === 0; };
      refresh();
      const ordered = [...suggestions].sort((a, b) => Number(b.required) - Number(a.required));
      return {
        body: h('div', { class: 'stack' },
          h('p', { class: 'hint' }, 'Campos de destino sem origem com um campo de nome e tipo parecidos no mesmo escopo. Confira antes de aplicar: nada muda sem a sua confirmação, e dá para desfazer.'),
          h('ul', { class: 'suggestions' }, ordered.map((s) => h('li', {},
            h('label', {},
              h('input', {
                type: 'checkbox', checked: chosen.has(s.destinationPath),
                onchange: (e) => { if (e.target.checked) chosen.add(s.destinationPath); else chosen.delete(s.destinationPath); refresh(); },
              }),
              h('span', { class: 'dest' }, s.destinationName, s.required ? h('span', { class: 'chip chip-pending' }, 'obrigatório') : null),
              icon('arrowLeft', 'sm'),
              h('span', { class: 'chip chip-source' }, s.sourcePath),
              h('span', { class: 'score' }, `${s.reason} · ${Math.round(s.score * 100)}%`)))))),
        actions: [h('button', { type: 'button', onclick: () => close() }, 'Cancelar'), applyButton],
      };
    },
  });
  if (!accepted?.length) return;
  const byPath = new Map(suggestions.map((s) => [s.destinationPath, s]));
  update((s) => {
    for (const path of accepted) s.mappings[path] = { value: field(byPath.get(path).sourcePath) };
  });
  toast({ text: `${accepted.length} campo(s) mapeado(s) pelas sugestões.`, action: { label: 'Desfazer', run: undo } });
}

// ---------------------------------------------------------------- tabelas de referência

async function loadReferenceSummary() {
  if (!api.hasCredential()) return;
  try {
    const list = await api.listReferenceTables();
    state.referenceTables = Array.isArray(list) ? list : [];
  } catch {
    state.referenceTables = [];
  }
}

async function loadReferenceTables() {
  if (!api.hasCredential()) return;
  state.rt.error = null;
  try {
    const list = await api.listReferenceTables();
    state.rt.list = Array.isArray(list) ? list : [];
    state.rt.unavailable = false;
    state.referenceTables = state.rt.list;
  } catch (e) {
    if (e.status === 404) state.rt.unavailable = true;
    else state.rt.error = e.message;
    state.rt.list = state.rt.list ?? [];
  }

  render();
}

async function openReferenceTable(name, { fresh = false } = {}) {
  state.rt = { ...state.rt, current: name, loading: !fresh, error: null, problems: [], tab: state.rt.current === name ? state.rt.tab : 'data', page: 0, filter: '', versions: null };
  if (fresh) {
    state.rt.saved = null;
    state.rt.table = emptyTable(name);
    state.rt.dirty = true;
    render();
    return;
  }

  render();
  try {
    const content = await api.getReferenceTable(name);
    state.rt.saved = content;
    state.rt.table = tableFromApi(content);
    state.rt.dirty = false;
    api.listReferenceTableVersions(name).then((v) => { state.rt.versions = v; render(); }).catch(() => { state.rt.versions = []; });
  } catch (e) {
    if (e.status === 404 && !state.rt.list) state.rt.unavailable = true;
    state.rt.error = e.status === 404 ? `A tabela "${name}" não existe (ou foi arquivada).` : e.message;
    state.rt.table = null;
  } finally {
    state.rt.loading = false;
    render();
  }
}

const rtEdit = (mutate, { redraw = true } = {}) => {
  state.rt.table = mutate(state.rt.table);
  state.rt.dirty = true;
  if (redraw) render();
};

async function saveReferenceTable() {
  const table = state.rt.table;
  state.rt.problems = validateTable(table);
  if (state.rt.problems.length) {
    render();
    return;
  }

  state.rt.busy = true;
  render();
  try {
    const result = await api.saveReferenceTable(table.name, tableForApi(table));
    toast({ text: result?.created ? `Versão ${result.table.version} de "${table.name}" gravada.` : 'Nada mudou: o conteúdo é igual à versão vigente.' });
    await openReferenceTable(table.name);
    await loadReferenceSummary();
  } catch (e) {
    state.rt.error = e.message;
  } finally {
    state.rt.busy = false;
    render();
  }
}

async function importReferenceTable(fixedName) {
  let parsed = null;
  let content = '';
  let fileName = '';
  const imported = await openDialog({
    title: fixedName ? `Importar arquivo para ${fixedName}` : 'Importar tabela de referência',
    wide: true,
    render: (close) => {
      const preview = h('div', { class: 'stack' });
      const nameInput = h('input', { type: 'text', id: 'import-table-name', placeholder: 'municipios-ibge', spellcheck: 'false', value: fixedName ?? '' });
      const confirm = h('button', { type: 'button', class: 'primary', 'data-confirm': '', disabled: true }, 'Importar como nova versão');
      const showPreview = () => {
        preview.replaceChildren();
        if (!parsed) return;
        const current = fixedName && state.rt.table ? state.rt.table : null;
        const summary = current ? importSummary(current, parsed) : null;
        preview.append(
          h('p', { class: 'hint' }, `${parsed.rows.length} linha(s), ${parsed.columns.length} coluna(s). A primeira coluna (${parsed.columns[0]}) é a chave.`),
          summary && h('p', {}, `Em relação à versão atual: ${summary.added} nova(s), ${summary.changed} alterada(s), ${summary.removed} removida(s)${summary.columnsChanged ? '; as colunas mudam' : ''}.`),
          h('div', { class: 'import-preview' }, h('table', { class: 'data' },
            h('thead', {}, h('tr', {}, parsed.columns.map((c, i) => h('th', {}, i === 0 ? [icon('key', 'sm'), ' ', c] : c)))),
            h('tbody', {}, parsed.rows.slice(0, 20).map((r) => h('tr', {}, r.map((c) => h('td', {}, c))))))));
        confirm.disabled = false;
      };

      const fileInput = h('input', {
        type: 'file', accept: '.csv,.json,text/csv,application/json', 'aria-label': 'Arquivo CSV ou JSON',
        onchange: async (e) => {
          const file = e.target.files[0];
          if (!file) return;
          fileName = file.name;
          content = await file.text();
          try {
            parsed = parseTableFile(file.name, content);
          } catch (err) {
            parsed = null;
            preview.replaceChildren(h('p', { class: 'banner error', role: 'alert' }, err.message));
            confirm.disabled = true;
            return;
          }

          if (!nameInput.value) nameInput.value = file.name.replace(/\.(csv|json)$/i, '').replace(/[^A-Za-z0-9._-]/g, '-');
          showPreview();
        },
      });
      confirm.addEventListener('click', () => {
        const name = nameInput.value.trim();
        if (!TABLE_NAME.test(name)) {
          preview.prepend(h('p', { class: 'banner error', role: 'alert' }, 'Nome da tabela: use letras, dígitos, ".", "-" ou "_".'));
          return;
        }

        close({ name, format: /\.json$/i.test(fileName) || /^\s*[[{]/.test(content) ? 'json' : 'csv' });
      });
      return {
        body: h('div', { class: 'stack' },
          !fixedName && h('label', { class: 'field' }, h('span', {}, 'Nome da tabela'), nameInput),
          h('label', { class: 'field' }, h('span', {}, 'Arquivo'), fileInput),
          h('p', { class: 'hint' }, 'CSV em UTF-8 com cabeçalho (separador ";" ou ","), ou JSON { "columns": [...], "rows": [[...]] } / lista de objetos. Cada importação vira uma nova versão da tabela.'),
          preview),
        actions: [h('button', { type: 'button', onclick: () => close() }, 'Cancelar'), confirm],
      };
    },
  });
  if (!imported) return;
  try {
    const result = await api.importReferenceTable(imported.name, content, imported.format);
    toast({ text: result?.created ? `Versão ${result.table.version} de "${imported.name}" importada.` : 'Nada mudou: o conteúdo é igual à versão vigente.' });
    await loadReferenceSummary();
    if (state.rt.current === imported.name) await openReferenceTable(imported.name);
    else go('tables', `/${encodeURIComponent(imported.name)}`);
  } catch (e) {
    state.rt.error = e.status === 404 ? 'Este servidor ainda não aceita importação de tabelas de referência (404).' : e.message;
    render();
  }
}

async function archiveReferenceTable() {
  const name = state.rt.current;
  if (!(await confirmDialog({
    title: `Arquivar a tabela "${name}"?`,
    body: 'Ela some da lista e não pode mais ser usada em regras novas. O serviço recusa enquanto algum template ativo a usar.',
    confirmLabel: 'Arquivar',
    danger: true,
  }))) return;
  try {
    const result = await api.archiveReferenceTable(name);
    if (result && result.archived === false) {
      state.rt.error = `Não dá para arquivar: usada por ${(result.usedBy ?? []).map((d) => `${d.templateId} (v${d.activeVersion})`).join(', ')}.`;
      render();
      return;
    }

    toast({ text: `Tabela "${name}" arquivada.` });
    await loadReferenceSummary();
    go('tables');
  } catch (e) {
    state.rt.error = e.message;
    render();
  }
}

async function republishReferenceTable() {
  const name = state.rt.current;
  try {
    const preview = await api.republishReferenceTable(name, true);
    const canRepublish = (preview.templates ?? []).some((t) => t.outcome === 'would-republish');
    const go_ = await openDialog({
      title: `Republicar os templates que usam "${name}"`,
      wide: true,
      render: (close) => ({
        body: republishReport(preview),
        actions: [
          h('button', { type: 'button', onclick: () => close(false) }, 'Fechar'),
          canRepublish && h('button', { type: 'button', class: 'primary', 'data-confirm': '', onclick: () => close(true) }, 'Republicar com a versão vigente'),
        ],
      }),
    });
    if (!go_) return;
    const result = await api.republishReferenceTable(name, false);
    await openDialog({
      title: 'Republicação concluída',
      wide: true,
      render: (close) => ({ body: republishReport(result), actions: [h('button', { type: 'button', class: 'primary', onclick: () => close() }, 'Fechar')] }),
    });
    await openReferenceTable(name);
  } catch (e) {
    state.rt.error = e.message;
    render();
  }
}

async function promoteLocalTable(name) {
  if (!(await confirmDialog({
    title: `Copiar "${name}" para Tabelas de referência?`,
    body: 'Cria (ou atualiza com uma nova versão) a tabela de referência com as colunas "de" e "para". A tabela deste template continua igual.',
    confirmLabel: 'Copiar',
  }))) return;
  try {
    const rows = (state.lookupTables[name] ?? []).filter(([k]) => k !== '');
    const result = await api.saveReferenceTable(name, { columns: ['de', 'para'], rows });
    toast({ text: `Tabela de referência "${name}" gravada (versão ${result?.table?.version ?? '?'}).` });
    await loadReferenceSummary();
    render();
  } catch (e) {
    state.notice = e.status === 404 ? 'Este servidor ainda não oferece tabelas de referência.' : e.message;
    render();
  }
}

// ---------------------------------------------------------------- renderização

const PANELS = [
  ['appnav', () => renderNav()],
  ['account', () => renderAccount()],
  ['home-view', () => renderHome(), 'home'],
  ['tables-view', () => renderTablesView(), 'tables'],
  ['tpl-header', () => renderTemplateHeader(), 'editor'],
  ['notice-bar', () => renderNotice(), 'editor'],
  ['setup-view', () => renderSetup(), 'editor'],
  ['source-pane', () => renderSourcePane(), 'editor'],
  ['dest-pane', () => renderDestPane(), 'editor'],
  ['rule-panel', () => renderRulePanel(), 'editor'],
  ['test-area', () => renderTestArea(), 'editor'],
  ['side-panel', () => renderSidePanel(), 'editor'],
];

const FOCUSABLE = 'button, select, input, textarea, a[href], [tabindex]';

// Campo que está disparando o evento "input" agora (a renderização síncrona
// dentro do handler o vê); limpo logo depois.
let typing = null;
document.addEventListener('input', (e) => {
  typing = e.target;
  queueMicrotask(() => { typing = null; });
}, true);
const isTextEntry = (el) => el instanceof HTMLTextAreaElement
  || (el instanceof HTMLInputElement && !['checkbox', 'radio', 'file', 'button', 'submit'].includes(el.type));

/**
 * Redesenha os painéis a partir do estado sem perder o lugar do usuário:
 * - o painel com um campo de texto em digitação não é recriado (salvo campos
 *   de busca marcados com data-live, que filtram enquanto se digita);
 * - nos demais, o foco volta ao mesmo item (linha da árvore pela chave, ou o
 *   controle na mesma posição) e o cursor do campo de texto também;
 * - a rolagem das áreas roláveis é preservada.
 */
function render() {
  const view = state.view;
  const showConnect = !api.hasCredential() || state.connectOpen;
  $('connect-view').hidden = !showConnect;
  $('home-view').hidden = view !== 'home';
  $('tables-view').hidden = view !== 'tables';
  $('editor-view').hidden = view !== 'editor';

  const SCROLLERS = ['#source-panel', '#destination-panel', '#rule-panel', '#test-panel', '#side-panel .side-body', '#home-view', '#tables-view', '#setup-view'];
  const scrollers = SCROLLERS.map((sel) => [sel, document.querySelector(sel)?.scrollTop ?? 0]);
  const active = document.activeElement;
  const activePanel = active?.closest(PANELS.map(([id]) => `#${id}`).join(', '));
  const live = active?.hasAttribute?.('data-live');
  const keepPanel = activePanel && typing && isTextEntry(active) && typing === active && !live ? activePanel.id : null;
  const activeKey = active?.dataset?.key ?? null;
  const focusIndex = activePanel && !keepPanel ? [...activePanel.querySelectorAll(FOCUSABLE)].indexOf(active) : -1;
  const caret = isTextEntry(active) ? [active.selectionStart, active.selectionEnd] : null;

  if (view === 'editor') layoutEditor();
  for (const [id, renderPanel, onlyIn] of PANELS) {
    if (id === keepPanel) continue;
    if (onlyIn && onlyIn !== view) continue;
    renderPanel();
  }

  if (activePanel && !keepPanel && !isPickerOpen() && !document.querySelector('dialog[open]')) {
    const panel = $(activePanel.id);
    const byKey = activeKey ? panel?.querySelector(`[data-key="${CSS.escape(activeKey)}"]`) : null;
    const candidates = panel?.querySelectorAll(FOCUSABLE) ?? [];
    const target = byKey ?? (focusIndex >= 0 ? candidates[focusIndex] ?? candidates[candidates.length - 1] : null);
    if (target && target !== document.activeElement) {
      target.focus({ preventScroll: true });
      if (caret && isTextEntry(target) && caret[0] !== null) {
        try { target.setSelectionRange(caret[0], caret[1]); } catch { /* tipo sem seleção (ex.: number) */ }
      }
    }
  }

  for (const [sel, top] of scrollers) {
    const el = document.querySelector(sel);
    if (el && top) el.scrollTop = top;
  }
}

/** Classes e larguras do editor (configuração, espaço de mapeamento, painel lateral). */
function layoutEditor() {
  const setup = !state.tree || !state.sourceTree || state.ui.setupOpen;
  const workspace = Boolean(state.tree && state.sourceTree) && !state.ui.setupOpen;
  $('editor-view').classList.toggle('no-workspace', !workspace);
  $('setup-view').hidden = !setup;
  $('workspace').hidden = !workspace;
  $('split-test').hidden = !workspace || testCollapsed();
  $('editor-view').classList.toggle('test-collapsed', workspace && testCollapsed());
  $('test-area').hidden = !workspace;
  $('side-panel').hidden = !state.ui.side;
  $('workspace').classList.toggle('rule-open', Boolean(state.selectedPath));
}

function renderNav() {
  const link = (view, href, label) => h('a', { href, 'aria-current': state.view === view || (view === 'home' && state.view === 'editor') ? 'page' : null }, label);
  replaceChildren($('appnav'), link('home', '#/templates', 'Templates'), link('tables', '#/tabelas', 'Tabelas de referência'));
}

function renderAccount() {
  const theme = document.documentElement.getAttribute('data-theme') ?? 'system';
  replaceChildren($('account'),
    h('button', {
      type: 'button', class: 'quiet sm theme-switch', id: 'btn-theme', title: 'Trocar o tema (do sistema, claro, escuro)',
      onclick: () => {
        const value = { system: 'light', light: 'dark', dark: 'system' }[theme];
        if (value === 'system') document.documentElement.removeAttribute('data-theme');
        else document.documentElement.setAttribute('data-theme', value);
        try { localStorage.setItem('tradux.theme', value); } catch { /* sem armazenamento */ }
        renderAccount();
      },
      'aria-label': { system: 'Tema: do sistema', light: 'Tema: claro', dark: 'Tema: escuro' }[theme],
    }, icon(theme === 'dark' ? 'moon' : 'sun', 'sm'), theme === 'system' ? h('span', { class: 'theme-auto', 'aria-hidden': 'true' }, 'auto') : null),
    api.hasCredential()
      ? [h('button', { type: 'button', class: 'sm quiet', id: 'btn-change-credential', onclick: () => { state.connectOpen = !state.connectOpen; render(); if (state.connectOpen) $('api-key').focus(); } }, 'Trocar credencial')]
      : h('span', { class: 'who' }, 'Não conectado'));
}

function renderHome() {
  replaceChildren($('home-view'), homeView({
    hasCredential: api.hasCredential(),
    templates: state.templates,
    templatesError: state.templatesError,
    homeError: state.homeError,
    busy: state.busy,
    current: state.current,
    newTemplateName: state.newTemplateName,
    query: state.homeQuery,
    onNewTemplateName: (value) => { state.newTemplateName = value; },
    onQuery: (value) => { state.homeQuery = value; render(); },
    onCreate: newTemplate,
    onOpen: (id, v, operation) => openVersion(id, v, { operation }),
    onContinue: () => go('editor'),
  }));
}

function renderTablesView() {
  const rt = state.rt;
  replaceChildren($('tables-view'), referenceTablesView({
    rt,
    hasCredential: api.hasCredential(),
    actions: {
      onReload: loadReferenceTables,
      onQuery: (v) => { rt.query = v; render(); },
      onNewName: (v) => { rt.newName = v; },
      onCreate: () => {
        const name = (rt.newName ?? '').trim();
        rt.createError = null;
        if (!TABLE_NAME.test(name)) rt.createError = 'Nome da tabela: use letras, dígitos, ".", "-" ou "_" (ex.: municipios-ibge).';
        else if ((rt.list ?? []).some((t) => t.name === name)) rt.createError = `Já existe a tabela "${name}".`;
        if (rt.createError) {
          render();
          return;
        }

        rt.newName = '';
        openReferenceTable(name, { fresh: true });
        if (location.hash !== `#/tabelas/${encodeURIComponent(name)}`) location.hash = `#/tabelas/${encodeURIComponent(name)}`;
      },
      onOpen: (name) => go('tables', `/${encodeURIComponent(name)}`),
      onBack: async () => {
        if (rt.dirty && !(await confirmDialog({ title: 'Descartar as alterações da tabela?', body: 'Elas ainda não foram gravadas.', confirmLabel: 'Descartar', danger: true }))) return;
        go('tables');
      },
      onTab: (tab) => { rt.tab = tab; render(); },
      onCell: (r, c, value) => rtEdit((t) => setCell(t, r, c, value), { redraw: false }),
      onColumn: (c, value) => rtEdit((t) => renameColumn(t, c, value), { redraw: false }),
      onAddRow: () => {
        rtEdit((t) => addRow(t));
        rt.page = Math.floor((rt.table.rows.length - 1) / 100);
        render();
      },
      onRemoveRow: (r) => rtEdit((t) => removeRow(t, r)),
      onAddColumn: () => rtEdit((t) => addColumn(t, `coluna${t.columns.length + 1}`)),
      onRemoveColumn: (c) => rtEdit((t) => removeColumn(t, c)),
      onSave: saveReferenceTable,
      onDiscard: () => { rt.table = tableFromApi(rt.saved); rt.dirty = false; rt.problems = []; render(); },
      onImport: importReferenceTable,
      onArchive: archiveReferenceTable,
      onRepublish: republishReferenceTable,
      onPage: (p) => { rt.page = p; render(); },
      onFilter: (v) => { rt.filter = v; rt.page = 0; render(); },
    },
  }));
}

function readiness() {
  const counts = state.tree ? statusCounts(state.tree.root, state.mappings) : {};
  return {
    hasSource: Boolean(state.sourceTree),
    hasTree: Boolean(state.tree),
    counts,
    incompleteRules: state.tree && state.operators?.length ? validateDraft(state.tree.root, state.mappings, state.operators).length : 0, // sem catálogo, não acusa regra que só parece incompleta
    pendingRemap: state.schemaChanges?.orphans.length ?? 0,
    sampleXml: state.sampleXml,
    expectedXml: state.expectedXml,
    testResult: state.testResult,
  };
}

function runReadinessAction(action) {
  switch (action) {
    case 'pending':
      state.ui.onlyPending = true;
      state.ui.side = null;
      goToPending(1);
      break;
    case 'changes':
      state.ui.side = null;
      render();
      $('changes-panel')?.scrollIntoView({ block: 'nearest' });
      $('changes-panel')?.querySelector('button')?.focus();
      break;
    case 'sample':
    case 'expected':
      state.ui.side = null;
      render();
      $(action === 'sample' ? 'sample-xml' : 'expected-xml')?.focus();
      break;
    case 'test':
      runTest();
      break;
    case 'problems':
      state.ui.side = null;
      state.localProblems = validateDraft(state.tree.root, state.mappings, state.operators ?? []);
      render();
      break;
    case 'setup':
      state.ui.setupOpen = true;
      state.ui.side = null;
      render();
      break;
    default:
  }
}

function renderTemplateHeader() {
  const c = state.current;
  if (!c) {
    replaceChildren($('tpl-header'));
    return;
  }

  const fingerprint = draftFingerprint();
  const unpublished = c.isNew || (state.baseline !== null && fingerprint !== state.baseline) || layoutsFingerprint() !== state.layoutsBaseline;
  const items = readinessItems(readiness());
  replaceChildren($('tpl-header'),
    h('div', { class: 'tpl-line' },
      h('nav', { id: 'nav-actions', class: 'tpl-title', 'aria-label': 'Template' },
        h('button', { type: 'button', class: 'quiet sm', id: 'btn-home', onclick: () => go('home'), 'aria-label': 'Voltar para Templates' }, icon('arrowLeft', 'sm'), 'Templates'),
        h('span', { class: 'current-template', id: 'current-template' },
          c.templateId,
          h('span', { class: 'base' }, c.isNew ? ' (novo)' : ` · a partir da v${c.baseVersion}`)),
        state.layouts && h('span', { class: 'layout-switch', role: 'group', 'aria-label': 'Versão de layout em edição' },
          state.layouts.variants.map((v, i) => h('button', {
            type: 'button', class: 'sm', 'aria-pressed': String(i === state.layouts.active), title: `Editar a versão de layout ${v.label}`,
            onclick: () => switchLayout(i),
          }, `Layout ${v.label || '?'}`))),
        unpublished && h('span', { class: 'unpublished' }, c.isNew ? 'ainda não publicado' : 'alterações não publicadas')),
      h('div', { class: 'tpl-actions' },
        h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': 'Desfazer', title: 'Desfazer (Ctrl+Z)', 'aria-keyshortcuts': 'Control+Z', disabled: !canUndo(state.history), onclick: undo }, icon('undo', 'sm')),
        h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': 'Refazer', title: 'Refazer (Ctrl+Shift+Z)', 'aria-keyshortcuts': 'Control+Shift+Z', disabled: !canRedo(state.history), onclick: redo }, icon('redo', 'sm')),
        h('button', { type: 'button', class: 'sm quiet', id: 'btn-open-assistant', 'aria-pressed': String(state.ui.side === 'assistant'), onclick: () => toggleSide('assistant') }, 'Assistente'),
        h('button', { type: 'button', class: 'sm quiet', id: 'btn-open-tables', 'aria-pressed': String(state.ui.side === 'tables'), onclick: () => toggleSide('tables') }, 'Tabelas'),
        h('button', { type: 'button', class: 'sm quiet', id: 'btn-open-versions', 'aria-pressed': String(state.ui.side === 'versions'), onclick: () => toggleSide('versions') }, 'Versões'),
        h('button', { type: 'button', class: 'sm quiet', id: 'btn-open-layouts', 'aria-pressed': String(state.ui.side === 'layouts'), onclick: () => toggleSide('layouts') }, 'Layouts'),
        h('button', { type: 'button', class: 'sm primary', id: 'btn-open-publish', 'aria-pressed': String(state.ui.side === 'publish'), onclick: () => toggleSide('publish') }, 'Publicar'))),
    h('div', { class: 'readiness', id: 'status-bar' },
      state.apiError && h('span', { class: 'api-error' }, icon('alertCircle', 'sm'), state.apiError),
      items.map((item) => h('span', { class: `item ${item.tone}` },
        icon(item.tone === 'ok' ? 'checkCircle' : item.tone === 'pending' ? 'alertCircle' : 'info', 'sm'),
        item.action ? h('button', { type: 'button', class: 'link', onclick: () => runReadinessAction(item.action) }, item.text) : item.text))));
}

function toggleSide(side) {
  state.ui.side = state.ui.side === side ? null : side;
  if (state.ui.side === 'assistant') loadAssistantStatus();
  if (state.ui.side === 'versions') {
    // Sempre do serviço ao abrir: a edição retomada da tela inicial (ou outra aba/réplica) não carregou a lista.
    state.versions = null;
    loadVersions().finally(() => { if (state.ui.side === 'versions') render(); });
  }
  render();
  if (state.ui.side) $('side-panel')?.querySelector('.side-body button, .side-body input')?.focus({ preventScroll: true });
}

function renderNotice() {
  replaceChildren($('notice-bar'), state.notice && h('div', { class: 'banner warning', role: 'status' },
    icon('alert', 'sm'),
    h('span', {}, state.notice),
    h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': 'Fechar aviso', onclick: () => { state.notice = null; render(); } }, icon('x', 'sm'))));
}

const SCHEMA_PANELS = {
  source: {
    idPrefix: 'source-',
    noFiles: 'Escolha ao menos um arquivo .xsd de origem.',
    loaded: () => state.sourceTree && { entryPoint: state.sourceSchema?.entryPoint, rootElementName: state.sourceTree.rootElementName },
    labels: { title: 'XML de entrada', subtitle: 'XSD de origem: o formato que o integrador envia', files: 'Arquivos XSD de origem', load: 'Carregar XSD de origem' },
  },
  destination: {
    idPrefix: '',
    noFiles: 'Escolha ao menos um arquivo .xsd.',
    loaded: () => state.tree && { entryPoint: state.schema?.entryPoint, rootElementName: state.tree.rootElementName },
    labels: { title: 'XML de saída', subtitle: 'XSD de destino: o layout que o serviço gera (ex.: a versão da prefeitura)', files: 'Arquivos XSD de destino', load: 'Carregar XSD de destino' },
  },
};

function schemaCard(side) {
  const panel = SCHEMA_PANELS[side];
  return h('div', { id: side === 'source' ? 'source-schema-panel' : 'schema-panel' }, schemaPicker({
    idPrefix: panel.idPrefix,
    picker: state.pickers[side],
    loaded: panel.loaded(),
    labels: panel.labels,
    onChange: (patch) => { state.pickers[side] = { ...state.pickers[side], ...patch }; render(); },
    onRootDraft: (value) => { state.pickers[side].rootDraft = value; },
    onLoad: () => loadXsd(side),
  }));
}

function renderSetup() {
  const both = state.tree && state.sourceTree;
  replaceChildren($('setup-view'),
    h('div', { class: 'setup-head' },
      h('h2', { class: 'grow' }, both ? 'Trocar um layout' : 'Defina os dois layouts'),
      !both && h('p', { class: 'hint' }, 'O XSD de origem descreve o XML que chega; o de destino, o XML que o serviço devolve. Com os dois carregados, o mapeamento aparece.'),
      both && h('button', { type: 'button', class: 'sm', onclick: () => { state.ui.setupOpen = false; render(); } }, 'Voltar ao mapeamento')),
    schemaCard('source'),
    h('span', { class: 'arrow', 'aria-hidden': 'true' }, icon('arrowRight')),
    schemaCard('destination'));
}

function sourceCompatibility(destNode) {
  return (node, fieldScope) => {
    if (!destNode || !destNode.mappable || destNode.kind === 'Group') return { ok: true, reason: '' };
    const composite = node.type === 'list' || node.type === 'object';
    if (destNode.kind === 'Scalar') {
      return composite ? { ok: node.type === 'object', reason: node.type === 'list' ? `lista: "${destNode.name}" recebe um valor simples` : '' } : { ok: true, reason: '' };
    }

    if (isRepeatable(destNode) && destNode !== state.tree.root) {
      return composite && fieldScope !== 'root' ? { ok: true, reason: '' } : { ok: false, reason: `"${destNode.name}" se repete: escolha uma lista` };
    }

    return { ok: !composite || node.type === 'object', reason: `"${destNode.name}" agrupa campos: selecione um campo dentro dele` };
  };
}

function renderSourcePane() {
  const path = state.selectedPath ?? '';
  const { scope, label, missingBlock, chain } = scopeFor(path);
  const destNode = state.tree && state.selectedPath ? findDestination(state.tree.root, state.selectedPath) : null;
  const usage = state.tree ? sourceUsage(state.tree.root, state.mappings, state.catalog) : new Map();
  const used = state.ui.sourceKey ? usage.get(state.ui.sourceKey) ?? [] : null;

  replaceChildren($('source-pane'),
    h('div', { class: 'pane-head' },
      h('h2', {}, 'Origem'),
      h('span', { class: 'root', title: state.sourceSchema?.entryPoint ?? '' }, state.sourceTree ? `<${state.sourceTree.rootElementName}>` : ''),
      h('div', { class: 'tools' },
        h('button', { type: 'button', class: 'quiet sm', id: 'btn-change-source-xsd', onclick: () => { state.ui.setupOpen = true; render(); } }, 'Trocar XSD'))),
    h('div', { class: 'pane-tools' },
      h('input', {
        type: 'search', id: 'source-search', placeholder: 'Buscar campo de origem  /', 'aria-label': 'Buscar campo de origem', value: state.ui.sourceQuery, 'data-live': '',
        oninput: (e) => { state.ui.sourceQuery = e.target.value; render(); },
      })),
    chain.length > 0 && h('div', { class: 'scope-line changed', id: 'source-scope' }, icon('repeat', 'sm'), 'Escopo: ', h('strong', {}, label)),
    h('div', { class: 'pane-body', id: 'source-panel' },
      missingBlock
        ? h('p', { class: 'banner warning' }, 'O destino selecionado está num bloco que se repete e ainda não tem lista de origem. Selecione o bloco e escolha a lista.')
        : sourceTree({
          scope,
          rootScope: chain.length > 0 ? sourceRoot() : null,
          chain,
          collapsed: state.ui.collapsedSource,
          query: state.ui.sourceQuery,
          focusKey: state.ui.focusSource,
          sourceKey: state.ui.sourceKey,
          usage,
          compatible: sourceCompatibility(destNode),
          onToggle: (key, expand) => {
            if (expand) state.ui.collapsedSource.delete(key);
            else state.ui.collapsedSource.add(key);
            state.ui.focusSource = key;
            render();
          },
          onFocusKey: (key) => { state.ui.focusSource = key; },
          onSelectSource: (key) => { state.ui.sourceKey = key; },
          onRefresh: () => render(),
          onPick: (sourcePath, node, fieldScope) => {
            const target = destNode;
            const key = fieldScope === 'root' ? `root:${sourcePath}` : sourcePath;
            if (target && target.mappable && (target.kind === 'Scalar' || (isRepeatable(target) && target !== state.tree.root))) mapSource(target.path, key);
            else render();
          },
          onHover: (key, on) => {
            for (const u of usage.get(key) ?? []) document.querySelector(`#dest-pane .dest-node[data-key="${CSS.escape(u.path)}"]`)?.classList.toggle('cross', on);
          },
        })),
    used && h('div', { class: 'pane-foot lineage', 'aria-live': 'polite' },
      [h('div', {}, h('span', { class: 'chip chip-source' }, state.ui.sourceKey), used.length ? ` é usado em ${used.length} destino(s):` : ' ainda não é usado em nenhum destino.'),
          used.length > 0 && h('ul', { 'aria-label': 'Destinos que usam este campo' }, used.map((u) => h('li', {},
            h('button', { type: 'button', class: 'link', onclick: () => selectPath(u.path, { scroll: true, focus: true }) }, u.name))))]));
}

function renderDestPane() {
  if (!state.tree) {
    replaceChildren($('dest-pane'));
    return;
  }

  const status = computeStatus(state.tree.root, state.mappings);
  // Regra com argumento faltando nunca aparece como mapeada (verificação final do conselho).
  for (const [path, entry] of Object.entries(state.mappings)) {
    if (status.get(path) === 'mapped' && entry.value && validate(entry.value, state.operators ?? []).length > 0) status.set(path, 'incomplete');
  }
  const counts = statusCounts(state.tree.root, state.mappings);
  const chains = scopeChains(state.tree.root, state.mappings);
  const chips = new Map();
  const chipKeys = new Map();
  for (const [path, entry] of Object.entries(state.mappings)) {
    const chain = chains.get(path);
    if (!chain || chain.includes(null)) continue;
    const chip = sourceChip(entry, chain, state.catalog);
    if (chip) chips.set(path, chip);
    const ref = entryRefs(entry, chain, state.catalog)[0];
    if (ref) chipKeys.set(path, lineageKey(ref.chain, ref.path, ref.scope));
  }

  const selected = state.selectedPath ? findDestination(state.tree.root, state.selectedPath) : null;
  replaceChildren($('dest-pane'),
    h('div', { class: 'pane-head' },
      h('h2', {}, 'Destino'),
      h('span', { class: 'root', title: state.schema?.entryPoint ?? '' }, `<${state.tree.rootElementName}>`),
      h('div', { class: 'tools' },
        h('button', { type: 'button', class: 'quiet sm', id: 'btn-auto-map', onclick: openAutoMap, title: 'Sugere origens pelo nome e tipo; você confirma antes' }, 'Sugerir origens'),
        h('button', { type: 'button', class: 'quiet sm', id: 'btn-change-destination-xsd', onclick: () => { state.ui.setupOpen = true; render(); } }, 'Trocar XSD'))),
    h('div', { class: 'pane-tools' },
      h('input', {
        type: 'search', id: 'dest-search', placeholder: 'Buscar campo de destino  /', 'aria-label': 'Buscar campo de destino', value: state.ui.destQuery, 'data-live': '',
        oninput: (e) => { state.ui.destQuery = e.target.value; render(); },
      }),
      (counts.missing + counts.blocked > 0 || state.ui.onlyPending) && h('label', { class: 'toggle' },
        h('input', { type: 'checkbox', id: 'only-pending', checked: state.ui.onlyPending, onchange: (e) => { state.ui.onlyPending = e.target.checked; render(); } }),
        `Só obrigatórios pendentes (${counts.missing + counts.blocked})`),
      counts.missing + counts.blocked > 0 && h('button', {
        type: 'button', class: 'sm', id: 'btn-next-pending', disabled: counts.missing + counts.blocked === 0, onclick: () => goToPending(1),
        'aria-keyshortcuts': 'Alt+ArrowDown', title: 'Próximo obrigatório pendente (Alt+↓)',
      }, 'Próximo pendente'),
      selected && (selected.kind === 'Scalar' || (isRepeatable(selected) && selected !== state.tree.root)) && selected.mappable && h('button', {
        type: 'button', class: 'sm', id: 'btn-map-selected', onclick: (e) => openSourcePicker(e.currentTarget), 'aria-keyshortcuts': 'M', title: 'Mapear o destino selecionado (M)',
      }, icon('search', 'sm'), 'Mapear de…')),
    h('div', { id: 'changes-panel' }, changesPanel()),
    h('div', { class: 'pane-body', id: 'destination-panel' },
      Object.keys(state.mappings).length === 0 && !state.ui.destQuery && !state.ui.onlyPending && h('div', { class: 'banner info' },
        h('strong', {}, 'Comece pelos obrigatórios. '),
        'Arraste um campo da origem até uma linha daqui, ou selecione a linha e clique no campo de origem. Teclado: setas para navegar, M para buscar a origem, Alt+↓ para o próximo pendente. "Sugerir origens" propõe pares pelo nome.'),
      destinationTree({
        root: state.tree.root,
        mappings: state.mappings,
        changes: changeMarks(state.schemaChanges?.report),
        status,
        chips,
        chipKey: (path) => chipKeys.get(path),
        diagnosticsByPath: criticalByPath(state.testResult),
        selectedPath: state.selectedPath,
        collapsed: state.ui.collapsedDest,
        query: state.ui.destQuery,
        onlyPending: state.ui.onlyPending,
        focusKey: state.ui.focusDest,
        onSelect: (path) => {
          state.notice = null;
          state.ui.focusDest = path;
          selectPath(path);
        },
        onDrop: mapSource,
        onToggle: (key, expand) => {
          if (expand) state.ui.collapsedDest.delete(key);
          else state.ui.collapsedDest.add(key);
          state.ui.focusDest = key;
          render();
        },
        onFocusKey: (key) => { state.ui.focusDest = key; },
        onChipHover: (key, on) => document.querySelector(`#source-pane [data-lineage="${CSS.escape(key)}"]`)?.classList.toggle('highlight', on),
      })));
}

function changesPanel() {
  const changes = state.schemaChanges;
  if (!changes || !state.tree) return null;
  const selected = state.selectedPath && findDestination(state.tree.root, state.selectedPath);
  return schemaChangesPanel({
    report: changes.report,
    orphans: changes.orphans,
    inactive: inactiveMappings(state.tree.root, state.mappings).map((item) => ({ ...item, summary: summarize(state.mappings[item.path]) })),
    onDiscardMapping: (path) => update((s) => {
      const { [path]: _, ...rest } = s.mappings;
      s.mappings = rest;
    }),
    selectedPath: state.selectedPath,
    selectedAccepts: (orphan) => Boolean(selected) && accepts(selected, orphan.entry) && !state.mappings[state.selectedPath],
    exists: (path) => Boolean(findDestination(state.tree.root, path)),
    error: state.schemaChangesError,
    onSelect: (path) => selectPath(path, { scroll: true }),
    onMove: (id, targetPath) => {
      const moved = moveOrphan(state.tree.root, state.mappings, changes.orphans, id, targetPath);
      if (moved.error) {
        state.schemaChangesError = moved.error;
        render();
        return;
      }

      update((s) => {
        s.mappings = moved.mappings;
        s.schemaChanges = { ...changes, orphans: moved.orphans };
        s.schemaChangesError = null;
        s.selectedPath = targetPath;
      });
    },
    onDiscard: (id) => update((s) => {
      s.schemaChanges = { ...changes, orphans: discardOrphan(changes.orphans, id) };
      s.schemaChangesError = null;
    }),
    onClose: () => update((s) => {
      s.schemaChanges = null;
      s.schemaChangesError = null;
    }),
  });
}

/** Campos escalares do item de um bloco repetível (sem entrar em repetições internas), para "lista vazia". */
function itemScalars(block) {
  const out = [];
  const walk = (node) => {
    for (const child of node.children ?? []) {
      if (!child.mappable) continue;
      if (child.kind === 'Scalar') out.push({ path: child.path, name: child.name, relative: child.path.slice(block.path.length + 1) });
      else if (child.kind === 'Group' || !isRepeatable(child)) walk(child);
    }
  };
  walk(block);
  return out;
}

function renderRulePanel() {
  const path = state.selectedPath;
  const node = state.tree && path ? findDestination(state.tree.root, path) : null;
  const { scope, label, missingBlock, chain } = scopeFor(path ?? '');
  const forEach = state.mappings[path]?.forEach;
  const itemScope = forEach?.collectionPath && scope ? scopeNode(scope, [forEach.collectionPath]) : null;

  // Lente do mapeamento deste nó: lê sempre o estado atual (ver ui/lens.js).
  const lens = {
    get: () => state.mappings[path],
    set: (entry) => update((s) => {
      if (entry) s.mappings[path] = entry;
      else delete s.mappings[path];
    }),
  };

  replaceChildren($('rule-panel'), rulePanel({
    node,
    repeatable: Boolean(node && node.kind === 'Complex' && isRepeatable(node)),
    onAskAssistant: askAssistantForSelected,
    lens,
    fields: withRootFields(valueFields(scope), chain, sourceRoot()),
    listFields: collectionFields(scope),
    itemFields: withRootFields(valueFields(itemScope), [...chain, forEach?.collectionPath ?? ''], sourceRoot()),
    itemFieldsOf: (list) => {
      const base = list.scope === 'root' ? sourceRoot() : scope;
      const inner = base ? scopeNode(base, [list.path]) : null;
      return withRootFields(valueFields(inner), [...chain, list.path], sourceRoot());
    },
    itemScalars: node && node.kind === 'Complex' && isRepeatable(node) ? itemScalars(node) : [],
    whenEmptyOpen: state.ui.whenEmptyOpen === path,
    onWhenEmptyOpen: (open) => { state.ui.whenEmptyOpen = open ? path : null; render(); },
    operators: state.catalog,
    lookupTableNames: Object.keys(state.lookupTables),
    referenceTables: state.referenceTables,
    requestParameters: state.requestParameters,
    onRequestParameter: (name, value) => updateInputs((s) => {
      const rows = (s.requestParameters ?? []).filter(([n]) => n !== name);
      s.requestParameters = value === '' ? rows : [...rows, [name, value]];
    }),
    scopeLabel: label,
    chain,
    parentBlockMissing: missingBlock,
    onRemoveBlock: () => update((s) => { s.mappings = removeSubtree(s.mappings, path); }),
    onMapFrom: (anchor) => openSourcePicker(anchor),
  }));
}

// Área de teste recolhida por padrão (tela mais limpa); a escolha fica no navegador.
const TEST_COLLAPSED_KEY = 'tradux.testCollapsed';
function testCollapsed() {
  try { return localStorage.getItem(TEST_COLLAPSED_KEY) !== 'false'; } catch { return true; }
}

function setTestCollapsed(collapsed) {
  try { localStorage.setItem(TEST_COLLAPSED_KEY, String(collapsed)); } catch { /* sem armazenamento */ }
  render();
  if (!collapsed) $('sample-xml')?.focus({ preventScroll: true });
}

function renderTestArea() {
  let mappingTemplate = null;
  if (state.tree) {
    try {
      mappingTemplate = buildMappingTemplate(state.tree.root, state.mappings);
    } catch {
      mappingTemplate = null; // expressão incompleta — o validador explica ao testar
    }
  }

  const scrollTo = (path) => selectPath(path, { scroll: true, focus: true });
  replaceChildren($('test-area'), testArea({
    collapsed: testCollapsed(),
    onToggle: () => setTestCollapsed(!testCollapsed()),
    sampleXml: state.sampleXml,
    expectedXml: state.expectedXml,
    requestParameters: state.requestParameters,
    fixedNow: state.fixedNow,
    busy: state.busy,
    stale: Boolean(state.testResult?.stale),
    tab: state.ui.testTab,
    result: state.testResult,
    localProblems: state.localProblems,
    error: state.testError,
    mappingTemplate,
    quality: { result: state.qualityResult, error: state.qualityError, stale: state.qualityStale },
    onSampleXml: (text) => updateInputs((s) => { s.sampleXml = text; }),
    onExpectedXml: (text) => updateInputs((s) => { s.expectedXml = text; }),
    onParameters: (rows) => updateInputs((s) => { s.requestParameters = rows; }),
    onFixedNow: (text) => updateInputs((s) => { s.fixedNow = text; }),
    onUseGenerated: () => updateInputs((s) => { s.expectedXml = s.testResult?.generation?.xml ?? s.expectedXml; }),
    onTest: runTest,
    onQuality: runQuality,
    onTab: (tab) => {
      state.ui.testTab = tab;
      render();
      $(`tab-${tab}`)?.focus();
    },
    onSelectPath: scrollTo,
  }));
}

function renderSidePanel() {
  const side = state.ui.side;
  if (!side) {
    replaceChildren($('side-panel'));
    return;
  }

  const c = state.current;
  const titles = { publish: 'Publicar', versions: 'Versões', layouts: 'Layouts', tables: 'Tabelas do template', assistant: 'Assistente' };
  let body;
  if (side === 'publish') {
    body = publishPanel({
      templateId: c?.templateId ?? '',
      isNew: Boolean(c?.isNew),
      baseVersion: c?.baseVersion ?? null,
      nextVersion: c?.isNew ? 1 : nextVersion(),
      checklist: publishChecklist(readiness()),
      problems: state.publishProblems,
      result: state.publishResult,
      error: state.publishError ?? (api.hasCredential() ? null : 'Conecte-se com a credencial da API para publicar.'),
      busy: state.busy,
      canPublish: api.hasCredential(),
      onTemplateId: (value) => { state.current = { ...state.current, templateId: value.trim() }; save(); },
      onPublish: runPublish,
      onAction: runReadinessAction,
      onSelectPath: (path) => selectPath(path, { scroll: true }),
    });
  } else if (side === 'versions') {
    body = versionsPanel({
      templateId: c?.templateId ?? '',
      isNew: Boolean(c?.isNew),
      versions: state.versions,
      versionsError: state.versionsError,
      error: state.publishError,
      busy: state.busy,
      canPublish: api.hasCredential(),
      onOpenVersion: async (version) => {
        if (await confirmDialog({ title: `Abrir a versão ${version}?`, body: 'A edição atual, se não publicada, é descartada.', confirmLabel: 'Abrir' })) {
          openVersion(c.templateId, version, { confirmed: true, operation: c.operation ?? 'default' });
        }
      },
      onRollback: runRollback,
      owner: c?.owner ?? 'api',
      operation: c?.operation ?? 'default',
      onExport: async (version) => {
        state.publishError = null;
        try {
          await api.downloadPackage(c.templateId, version, c.operation);
          toast({ text: `Pacote da v${version} baixado: coloque o arquivo no repositório de deploy e aponte o manifesto para ele.` });
        } catch (e) {
          state.publishError = e.message;
          render();
        }
      },
    });
  } else if (side === 'layouts') {
    body = layoutsPanel({
      layouts: state.layouts,
      problems: validateLayouts(state.layouts),
      sourceTreeOf: (i) => (i === state.layouts?.active ? state.sourceTree : state.layouts?.variants[i]?.editor?.sourceTree ?? null),
      onEnable: enableLayoutVersions,
      onChange: (mutate, redraw) => changeLayouts(mutate, { redraw }),
      onSwitch: switchLayout,
      onClone: cloneLayout,
      onMove: (index, delta) => { state.layouts = moveVariant(state.layouts, index, delta); save(); render(); },
      onRemove: removeLayout,
      onDisable: () => { state.layouts = null; save(); render(); },
    });
  } else if (side === 'assistant') {
    body = renderAssistant();
  } else {
    body = tablesPanel({
      tables: state.lookupTables,
      onRows: (name, rowsOf) => update((s) => { s.lookupTables[name] = rowsOf(s.lookupTables[name] ?? []); }),
      onDelete: (name) => update((s) => { delete s.lookupTables[name]; }),
      onCreate: (name) => update((s) => { s.lookupTables[name] = [['', '']]; }),
      onPromote: promoteLocalTable,
    });
  }

  replaceChildren($('side-panel'),
    h('div', { class: 'side-head' },
      h('h2', { class: 'side-title' }, titles[side] ?? ''),
      h('button', { type: 'button', class: 'quiet icon-only side-close', 'aria-label': 'Fechar painel', title: 'Fechar (Esc)', onclick: () => { state.ui.side = null; render(); } }, icon('x'))),
    h('div', { class: 'side-body' }, body));
}

// ---------------------------------------------------------------- assistente (ADR-0028)

async function loadAssistantStatus() {
  if (state.assistantStatus === 'available' || state.assistantStatus === 'unavailable') return;
  try {
    const status = await api.assistantStatus();
    state.assistantStatus = status?.available ? 'available' : 'unavailable';
    state.assistantStatusError = null;
  } catch (e) {
    state.assistantStatus = 'error';
    state.assistantStatusError = e.message;
  }

  render();
}

/** Destino que o assistente pode atacar sozinho: campo simples ou bloco repetível mapeável. */
function assistantTarget() {
  const node = state.tree && state.selectedPath ? findDestination(state.tree.root, state.selectedPath) : null;
  if (!node || node.mappable === false || node.signedByCaller) return null;
  if (node.kind === 'Scalar' || (node.kind === 'Complex' && isRepeatable(node))) return { path: node.path, name: node.name };
  return null;
}

/** Mapeamento atual para o assistente: regras incompletas ficam de fora (o servidor não as entende). */
function mappingForAssistant() {
  const usable = {};
  for (const [path, entry] of Object.entries(state.mappings)) {
    if (entry?.forEach || (entry?.value && validate(entry.value, state.operators).length === 0)) usable[path] = entry;
  }

  return buildMappingTemplate(state.tree.root, usable);
}

async function runAssistant(mode) {
  const a = state.assistant;
  const target = assistantTarget();
  a.error = null;
  if (!state.tree || !state.sourceTree) {
    a.error = 'Carregue o XSD de origem e o de destino primeiro.';
    render();
    return;
  }

  if (mode === 'ask' && !a.instruction.trim()) {
    a.error = 'Escreva o pedido antes de enviar.';
    render();
    return;
  }

  const sendSample = a.sendSample && state.sampleXml.trim() !== '';
  let mapping;
  try {
    mapping = mappingForAssistant();
  } catch (e) {
    a.error = `O mapeamento atual não pôde ser montado: ${e.message}`;
    render();
    return;
  }

  const body = {
    schema: state.schema,
    sourceSchema: state.sourceSchema,
    mapping,
    mode,
    targetPath: mode === 'field' ? target?.path : undefined,
    instruction: a.instruction.trim() || undefined,
    lookupTables: tablesForApi(state.lookupTables),
    ...testRequestExtras(),
  };
  if (sendSample) {
    body.sampleXml = state.sampleXml;
    if (state.expectedXml.trim()) body.expectedXml = state.expectedXml;
  }

  a.busy = true;
  a.result = null;
  a.proposals = [];
  render();
  try {
    const result = await api.runAssistant(body);
    const proposed = mappingsFromTemplate(state.tree.root, result.proposedMapping).mappings;
    a.result = result;
    a.proposals = (result.proposals ?? []).map((p) => ({
      path: p.targetPath,
      kind: p.kind,
      entry: proposed[p.targetPath] ?? null,
      text: p.kind === 'repeat' ? `um elemento para cada item de ${p.sourceListPath}` : describeRule(proposed[p.targetPath]?.value),
      explanation: p.explanation,
      replaces: Boolean(state.mappings[p.targetPath]),
      checked: true,
    })).filter((p) => p.entry);
  } catch (e) {
    a.error = e.message;
  } finally {
    a.busy = false;
    render();
  }
}

function applyAssistantProposals() {
  const chosen = state.assistant.proposals.filter((p) => p.checked);
  if (chosen.length === 0) return;
  update((s) => {
    for (const p of chosen) {
      if (p.kind === 'repeat') {
        const current = s.mappings[p.path]?.forEach ?? {};
        s.mappings[p.path] = { forEach: { ...current, ...p.entry.forEach } };
      } else {
        s.mappings[p.path] = p.entry;
      }
    }
  });
  state.assistant.result = null;
  state.assistant.proposals = [];
  render();
  toast({ text: `${chosen.length} mapeamento(s) aplicado(s). Rode o teste para conferir.`, action: { label: 'Desfazer', run: undo } });
}

function renderAssistant() {
  const a = state.assistant;
  return assistantPanel({
    status: state.assistantStatus,
    statusError: state.assistantStatusError,
    hasKey: api.hasAnthropicKey(),
    keyDraft: a.keyDraft,
    busy: a.busy,
    error: a.error,
    result: a.result,
    proposals: a.proposals,
    target: assistantTarget(),
    hasSource: Boolean(state.tree && state.sourceTree),
    hasSample: state.sampleXml.trim() !== '',
    sendSample: a.sendSample,
    instruction: a.instruction,
    onKeyDraft: (v) => { a.keyDraft = v; },
    onSaveKey: () => {
      const key = ($('anthropic-key')?.value ?? a.keyDraft).trim();
      if (!key) { a.error = 'Cole a chave da API da Anthropic.'; render(); return; }
      api.setAnthropicKey(key);
      a.keyDraft = '';
      a.error = null;
      render();
      $('btn-assistant-pending')?.focus();
    },
    onForgetKey: () => { api.setAnthropicKey(null); render(); },
    onRun: runAssistant,
    onInstruction: (v) => { a.instruction = v; },
    onSendSample: (b) => { a.sendSample = b; render(); },
    onToggle: (path) => { const p = a.proposals.find((x) => x.path === path); if (p) p.checked = !p.checked; render(); },
    onToggleAll: (b) => { a.proposals.forEach((p) => { p.checked = b; }); render(); },
    onApply: applyAssistantProposals,
    onDismiss: () => { a.result = null; a.proposals = []; render(); },
    onSelectPath: (path) => selectPath(path, { scroll: true }),
  });
}

/** "Sugerir com o Claude" no painel Regra: abre o assistente já pedindo para o campo selecionado. */
function askAssistantForSelected() {
  state.ui.side = 'assistant';
  loadAssistantStatus();
  if (api.hasAnthropicKey() && assistantTarget()) runAssistant('field');
  else render();
}

// ---------------------------------------------------------------- divisores e teclado

function wireSplitters() {
  const prefs = (() => { try { return JSON.parse(localStorage.getItem('tradux.layout') ?? '{}'); } catch { return {}; } })();
  const workspace = $('workspace');
  const editor = $('editor-view');
  const apply = () => {
    if (prefs.source) css(workspace, { '--pane-source': `${prefs.source}%` });
    if (prefs.rule) css(workspace, { '--pane-rule': `${prefs.rule}%` });
    if (prefs.test) css(editor, { '--test-h': `${prefs.test}px` });
    try { localStorage.setItem('tradux.layout', JSON.stringify(prefs)); } catch { /* sem armazenamento */ }
  };
  apply();

  const drag = (id, onMove) => {
    const el = $(id);
    el.addEventListener('pointerdown', (e) => {
      el.setPointerCapture(e.pointerId);
      const move = (ev) => { onMove(ev); apply(); };
      const up = () => { el.removeEventListener('pointermove', move); el.removeEventListener('pointerup', up); };
      el.addEventListener('pointermove', move);
      el.addEventListener('pointerup', up);
    });
  };
  const clamp = (v, min, max) => Math.max(min, Math.min(max, v));
  drag('split-source', (e) => { const r = workspace.getBoundingClientRect(); prefs.source = clamp(((e.clientX - r.left) / r.width) * 100, 14, 45); });
  drag('split-rule', (e) => { const r = workspace.getBoundingClientRect(); prefs.rule = clamp(((r.right - e.clientX) / r.width) * 100, 22, 55); });
  drag('split-test', (e) => { const r = editor.getBoundingClientRect(); prefs.test = clamp(r.bottom - e.clientY, 120, r.height - 260); });

  const keys = (id, prop, step, min, max, fallback) => $(id).addEventListener('keydown', (e) => {
    const delta = { ArrowLeft: -step, ArrowUp: step, ArrowRight: step, ArrowDown: -step }[e.key];
    if (delta === undefined) return;
    e.preventDefault();
    const sign = id === 'split-rule' ? -1 : 1;
    prefs[prop] = clamp((prefs[prop] ?? fallback) + delta * sign, min, max);
    apply();
  });
  keys('split-source', 'source', 2, 14, 45, 24);
  keys('split-rule', 'rule', 2, 22, 55, 34);
  keys('split-test', 'test', 24, 120, 900, 340);
}

function onGlobalKey(e) {
  const target = e.target;
  const inText = isTextEntry(target) || target instanceof HTMLSelectElement;
  if (document.querySelector('dialog[open]')) return;
  if (e.key === 'Escape' && state.ui.side && !isPickerOpen()) {
    state.ui.side = null;
    render();
    return;
  }

  if (state.view !== 'editor') return;
  if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
    e.preventDefault();
    runTest();
    return;
  }

  if (inText) return;
  if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === 'z') {
    e.preventDefault();
    undo();
  } else if ((e.ctrlKey || e.metaKey) && (e.key.toLowerCase() === 'y' || (e.shiftKey && e.key.toLowerCase() === 'z'))) {
    e.preventDefault();
    redo();
  } else if (e.altKey && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
    e.preventDefault();
    goToPending(e.key === 'ArrowDown' ? 1 : -1);
  } else if (e.key === '/' && !e.ctrlKey && !e.altKey) {
    e.preventDefault();
    (target.closest?.('#source-pane') ? $('source-search') : $('dest-search'))?.focus();
  } else if ((e.key === 'm' || e.key === 'M') && !e.ctrlKey && !e.altKey && !e.metaKey) {
    e.preventDefault();
    const row = target.closest?.('.dest-node');
    if (row?.dataset.key && row.dataset.key !== state.selectedPath) {
      state.selectedPath = row.dataset.key;
      render();
    }

    openSourcePicker(document.querySelector(`#dest-pane .dest-node[data-key="${CSS.escape(state.selectedPath ?? '')}"]`));
  }
}

// ---------------------------------------------------------------- início

async function start() {
  $('btn-connect').addEventListener('click', connect);
  $('api-key').addEventListener('keydown', (e) => {
    if (e.key === 'Enter') connect();
  });
  document.addEventListener('keydown', onGlobalKey);
  window.addEventListener('hashchange', route);
  wireSplitters();

  restore();
  route();
  await Promise.all([loadOperators(), loadReferenceSummary()]);
  render();
}

// A credencial fica só na sessão do navegador; o campo é limpo depois de usada.
async function connect() {
  api.setCredential($('api-key').value);
  $('api-key').value = '';
  state.connectOpen = false;
  await Promise.all([loadOperators(), loadTemplates(), loadReferenceSummary()]);
  if (state.view === 'tables') await loadReferenceTables();
  if (state.view === 'editor') await loadVersions();
  render();
}

/**
 * Catálogo de transformações carregado? Sem ele, toda transformação pareceria "não existe no
 * catálogo" (ex.: o editor abriu enquanto a API reiniciava): tenta carregar de novo.
 */
async function ensureCatalog() {
  if (!state.operators?.length) await loadOperators();
  return Boolean(state.operators?.length);
}

async function loadOperators() {
  state.apiError = null;
  try {
    state.operators = await api.listOperators();
    state.catalog = normalizeCatalog(state.operators);
  } catch (e) {
    state.apiError = e.message;
  }

  render();
}

start();
