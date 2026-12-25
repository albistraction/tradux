// Tela "Tabelas de referência" (ADR-0027): tabelas da organização usadas
// pelas regras (traduzir por tabela, ler coluna, existe na tabela), com várias
// colunas — a primeira é a chave. Cada gravação ou importação vira uma nova
// versão; templates publicados continuam com a versão que fixaram até serem
// republicados. Só h()/textContent.

import { h, dateTime } from './dom.js';
import { icon } from './icons.js';
import { duplicateKeySet } from '../model/referenceTables.js';

const PAGE = 100;
const SOURCE_LABEL = { csv: 'Importada (CSV)', json: 'Importada (JSON)', api: 'Gravada pela API', manual: 'Editada no editor', editor: 'Editada no editor' };
const sourceLabel = (s) => SOURCE_LABEL[s] ?? s ?? '—';

/**
 * props: { rt (estado da tela), hasCredential, actions: { onQuery, onNewName, onCreate, onOpen, onBack, onTab, onCell, onColumn,
 *   onAddRow, onRemoveRow, onAddColumn, onRemoveColumn, onSave, onDiscard, onImport, onArchive, onRepublish, onPage, onFilter, onReload } }
 */
export function referenceTablesView({ rt, hasCredential, actions }) {
  if (!hasCredential) {
    return h('div', { class: 'page' }, h('h1', {}, 'Tabelas de referência'),
      h('p', { class: 'hint' }, 'Conecte-se com a credencial da API para ver as tabelas da sua organização.'));
  }

  if (rt.unavailable) {
    return h('div', { class: 'page' },
      h('h1', {}, 'Tabelas de referência'),
      h('div', { class: 'banner warning', role: 'alert', id: 'reference-tables-unavailable' },
        h('strong', {}, 'Este servidor ainda não oferece tabelas de referência. '),
        'A API respondeu 404 em /v1/reference-tables: atualize o serviço Tradux. As tabelas guardadas em cada template continuam funcionando.'),
      h('div', {}, h('button', { type: 'button', onclick: actions.onReload }, 'Tentar de novo')));
  }

  return rt.current ? detailView(rt, actions) : listView(rt, actions);
}

function listView(rt, actions) {
  const q = (rt.query ?? '').trim().toLowerCase();
  const list = (rt.list ?? []).filter((t) => !q || t.name.toLowerCase().includes(q) || t.columns?.some((c) => c.toLowerCase().includes(q)));
  return h('div', { class: 'page', id: 'reference-tables' },
    h('div', { class: 'page-head' },
      h('div', { class: 'grow' },
        h('h1', {}, 'Tabelas de referência'),
        h('p', { class: 'hint' }, 'Tabelas compartilhadas por todos os templates da organização: códigos de município, CFOP, alíquotas… A primeira coluna é a chave. Podem ser editadas aqui, importadas de CSV/JSON ou mantidas por outro sistema pela API.')),
      h('button', { type: 'button', id: 'btn-import-table', onclick: () => actions.onImport(null) }, icon('upload', 'sm'), 'Importar arquivo')),
    h('section', { class: 'page-section', 'aria-labelledby': 'new-table-title' },
      h('header', {}, h('h2', { id: 'new-table-title' }, 'Nova tabela')),
      h('div', { class: 'body' },
        h('form', { class: 'new-template', onsubmit: (e) => { e.preventDefault(); actions.onCreate(); } },
          h('label', { class: 'field' }, h('span', {}, 'Nome da tabela'),
            h('input', { id: 'new-table-name', type: 'text', placeholder: 'municipios-ibge', spellcheck: 'false', value: rt.newName ?? '', oninput: (e) => actions.onNewName(e.target.value) })),
          h('button', { type: 'submit', class: 'primary' }, 'Criar tabela')),
        rt.createError && h('p', { class: 'banner error', role: 'alert' }, rt.createError))),
    h('section', { class: 'page-section', 'aria-labelledby': 'tables-title' },
      h('header', {},
        h('h2', { id: 'tables-title', class: 'grow' }, 'Tabelas da organização'),
        (rt.list?.length ?? 0) > 0 && h('input', { type: 'search', placeholder: 'Buscar por nome ou coluna…', 'aria-label': 'Buscar tabela', value: rt.query ?? '', 'data-live': '', oninput: (e) => actions.onQuery(e.target.value) })),
      h('div', { class: 'body' },
        rt.error && h('p', { class: 'banner error', role: 'alert' }, rt.error),
        rt.list === null && !rt.error && h('p', { class: 'muted', role: 'status' }, 'Carregando tabelas…'),
        rt.list?.length === 0 && h('div', { class: 'empty' },
          h('strong', {}, 'Nenhuma tabela de referência ainda'),
          h('span', {}, 'Crie uma tabela acima ou importe um CSV (cabeçalho = nomes das colunas; a primeira coluna é a chave). Depois use-a numa regra com "traduzir por tabela" ou "ler coluna de tabela".')),
        list.length > 0 && h('table', { class: 'data', id: 'reference-tables-table' },
          h('thead', {}, h('tr', {}, ['Tabela', 'Colunas', 'Linhas', 'Versão', 'Origem', 'Atualizada em'].map((c) => h('th', {}, c)), h('th', {}, h('span', { class: 'visually-hidden' }, 'Ações')))),
          h('tbody', {}, list.map((t) => h('tr', { onclick: (e) => { if (!e.target.closest('button')) actions.onOpen(t.name); } },
            h('td', {}, h('strong', {}, t.name)),
            h('td', {}, h('span', { title: (t.columns ?? []).join(', ') }, `${t.columns?.length ?? 0}`), h('span', { class: 'muted' }, ` (${(t.columns ?? []).slice(0, 3).join(', ')}${(t.columns?.length ?? 0) > 3 ? '…' : ''})`)),
            h('td', {}, String(t.rowCount ?? '—')),
            h('td', {}, `v${t.version}`),
            h('td', {}, sourceLabel(t.source)),
            h('td', {}, dateTime(t.createdAtUtc), t.createdBy ? h('span', { class: 'muted' }, ` · ${t.createdBy}`) : null),
            h('td', {}, h('button', { type: 'button', class: 'sm', 'aria-label': `Abrir a tabela ${t.name}`, onclick: () => actions.onOpen(t.name) }, 'Abrir')))))))));
}

function detailView(rt, actions) {
  const table = rt.table;
  const saved = rt.saved;
  const outdated = (saved?.dependents ?? []).filter((d) => !d.upToDate);
  const dirty = rt.dirty;
  const tabs = [
    { id: 'data', label: 'Dados' },
    { id: 'usage', label: `Usada por${saved?.dependents?.length ? ` (${saved.dependents.length})` : ''}` },
    { id: 'history', label: 'Histórico' },
    { id: 'api', label: 'Atualizar por outro sistema' },
  ];
  const tab = rt.tab ?? 'data';

  return h('div', { class: 'page', id: 'reference-table-detail' },
    h('div', {}, h('button', { type: 'button', class: 'link', id: 'btn-tables-back', onclick: actions.onBack }, icon('arrowLeft', 'sm'), 'Tabelas de referência')),
    h('div', { class: 'page-head' },
      h('div', { class: 'grow' },
        h('h1', {}, table?.name ?? rt.current),
        h('p', { class: 'hint' },
          saved ? `Versão ${saved.version} · ${sourceLabel(saved.source)} · ${dateTime(saved.createdAtUtc)}${saved.createdBy ? ` por ${saved.createdBy}` : ''}` : 'Tabela nova, ainda não gravada.',
          dirty ? h('span', { class: 'unpublished' }, ' alterações não gravadas') : null)),
      h('div', { class: 'row' },
        h('button', { type: 'button', onclick: () => actions.onImport(rt.current) }, icon('upload', 'sm'), 'Importar arquivo'),
        dirty && saved && h('button', { type: 'button', class: 'quiet', onclick: actions.onDiscard }, 'Descartar alterações'),
        h('button', { type: 'button', class: 'primary', id: 'btn-save-table', disabled: rt.busy, 'aria-busy': rt.busy ? 'true' : null, onclick: actions.onSave },
          saved ? 'Gravar nova versão' : 'Gravar tabela'))),
    rt.loading && h('p', { class: 'muted', role: 'status' }, 'Carregando…'),
    rt.error && h('p', { class: 'banner error', role: 'alert' }, rt.error),
    rt.problems?.length > 0 && h('div', { class: 'banner warning', role: 'alert' }, h('strong', {}, 'Corrija antes de gravar:'), h('ul', {}, rt.problems.map((p) => h('li', {}, p)))),
    outdated.length > 0 && h('div', { class: 'banner warning', id: 'table-outdated' },
      h('strong', {}, `Tabela atualizada — ${outdated.length} template(s) usam versão anterior. `),
      'Eles continuam convertendo com a versão que fixaram na publicação. ',
      h('button', { type: 'button', class: 'link', onclick: () => actions.onRepublish(true) }, 'Ver impacto e republicar')),
    table && h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Seções da tabela' },
      tabs.map((t) => h('button', {
        type: 'button', class: 'tab', role: 'tab', 'aria-selected': String(tab === t.id), tabindex: tab === t.id ? '0' : '-1', onclick: () => actions.onTab(t.id),
      }, t.label))),
    table && tab === 'data' && dataGrid(rt, actions),
    table && tab === 'usage' && usage(saved, actions),
    table && tab === 'history' && history(rt),
    table && tab === 'api' && apiHelp(table.name),
    saved && tab === 'data' && h('div', {}, h('button', { type: 'button', class: 'link danger', onclick: actions.onArchive }, 'Arquivar tabela')));
}

function dataGrid(rt, actions) {
  const table = rt.table;
  const duplicates = duplicateKeySet(table);
  const filter = (rt.filter ?? '').trim().toLowerCase();
  const indexes = table.rows.map((_, i) => i).filter((i) => !filter || table.rows[i].some((c) => c.toLowerCase().includes(filter)));
  const pages = Math.max(1, Math.ceil(indexes.length / PAGE));
  const page = Math.min(rt.page ?? 0, pages - 1);
  const shown = indexes.slice(page * PAGE, page * PAGE + PAGE);

  return h('div', { class: 'stack' },
    h('div', { class: 'toolbar' },
      h('input', { type: 'search', placeholder: 'Filtrar linhas…', 'aria-label': 'Filtrar linhas', value: rt.filter ?? '', 'data-live': '', oninput: (e) => actions.onFilter(e.target.value) }),
      h('span', { class: 'muted' }, `${table.rows.length} linha(s) · ${table.columns.length} coluna(s)`),
      h('span', { class: 'grow' }),
      h('button', { type: 'button', class: 'sm', onclick: actions.onAddColumn }, icon('plus', 'sm'), 'Coluna'),
      h('button', { type: 'button', class: 'sm', onclick: actions.onAddRow }, icon('plus', 'sm'), 'Linha')),
    table.rows.length === 0 && h('p', { class: 'hint' }, 'Sem linhas. Acrescente linhas, cole de uma planilha linha por linha, ou importe um CSV.'),
    h('div', { class: 'table-grid-wrap' },
      h('table', { class: 'grid', 'aria-label': `Dados da tabela ${table.name}` },
        h('thead', {}, h('tr', {},
          h('th', {}, h('span', { class: 'visually-hidden' }, 'Linha')),
          table.columns.map((col, c) => h('th', { scope: 'col' },
            h('div', { class: 'col-head' },
              c === 0 && h('span', { title: 'Chave: valor único por linha, usado na busca' }, icon('key', 'sm'), h('span', { class: 'visually-hidden' }, 'chave')),
              h('input', { type: 'text', value: col, 'aria-label': c === 0 ? 'Nome da coluna-chave' : `Nome da coluna ${c + 1}`, spellcheck: 'false', oninput: (e) => actions.onColumn(c, e.target.value) }),
              c > 0 && h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': `Remover a coluna ${col}`, onclick: () => actions.onRemoveColumn(c) }, icon('x', 'sm'))))),
          h('th', {}, h('span', { class: 'visually-hidden' }, 'Remover')))),
        h('tbody', {}, shown.map((r) => h('tr', {},
          h('td', { class: 'rownum' }, String(r + 1)),
          table.rows[r].map((cell, c) => h('td', { class: c === 0 ? 'key' : null },
            h('input', {
              type: 'text', value: cell, spellcheck: 'false', 'aria-label': `${table.columns[c] || `coluna ${c + 1}`}, linha ${r + 1}`,
              class: c === 0 && (cell === '' || duplicates.has(cell)) ? 'invalid' : null,
              'aria-invalid': c === 0 && duplicates.has(cell) ? 'true' : null,
              oninput: (e) => actions.onCell(r, c, e.target.value),
            }))),
          h('td', {}, h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': `Remover a linha ${r + 1}`, onclick: () => actions.onRemoveRow(r) }, icon('x', 'sm')))))))),
    duplicates.size > 0 && h('p', { class: 'warning' }, icon('alert', 'sm'), ` Chave repetida: ${[...duplicates].slice(0, 10).join(', ')}.`),
    pages > 1 && h('div', { class: 'row' },
      h('button', { type: 'button', class: 'sm', disabled: page === 0, onclick: () => actions.onPage(page - 1) }, 'Anterior'),
      h('span', { class: 'muted' }, `Página ${page + 1} de ${pages}`),
      h('button', { type: 'button', class: 'sm', disabled: page >= pages - 1, onclick: () => actions.onPage(page + 1) }, 'Próxima')));
}

function usage(saved, actions) {
  const dependents = saved?.dependents ?? [];
  if (dependents.length === 0) {
    return h('div', { class: 'empty' }, h('strong', {}, 'Nenhum template publicado usa esta tabela'),
      h('span', {}, 'Numa regra, use "traduzir por tabela", "ler coluna de tabela" ou "existe na tabela" e escolha esta tabela. A versão vigente é fixada quando o template é publicado.'));
  }

  return h('div', { class: 'stack' },
    h('table', { class: 'data' },
      h('thead', {}, h('tr', {}, ['Template', 'Versão ativa', 'Versão da tabela fixada', 'Situação'].map((c) => h('th', {}, c)))),
      h('tbody', {}, dependents.map((d) => h('tr', {},
        h('td', {}, d.templateId, d.operation && d.operation !== 'default' ? h('span', { class: 'muted' }, ` (${d.operation})`) : null),
        h('td', {}, `v${d.activeVersion}`),
        h('td', {}, `v${d.pinnedTableVersion}`),
        h('td', {}, d.upToDate
          ? h('span', { class: 'chip chip-ok' }, icon('check', 'sm'), 'usa a versão vigente')
          : h('span', { class: 'chip chip-pending' }, icon('alert', 'sm'), 'usa versão anterior')))))),
    dependents.some((d) => !d.upToDate) && h('div', {}, h('button', { type: 'button', class: 'primary', onclick: () => actions.onRepublish(true) }, 'Ver impacto e republicar')));
}

function history(rt) {
  const versions = rt.versions;
  if (!versions) return h('p', { class: 'muted' }, 'Carregando histórico…');
  if (versions.length === 0) return h('p', { class: 'hint' }, 'Sem versões gravadas.');
  return h('table', { class: 'data' },
    h('thead', {}, h('tr', {}, ['Versão', 'Gravada em', 'Por', 'Origem', 'Linhas', 'Colunas'].map((c) => h('th', {}, c)))),
    h('tbody', {}, versions.map((v) => h('tr', {},
      h('td', {}, `v${v.version}`), h('td', {}, dateTime(v.createdAtUtc)), h('td', {}, v.createdBy ?? '—'),
      h('td', {}, sourceLabel(v.source)), h('td', {}, String(v.rowCount ?? '—')), h('td', {}, (v.columns ?? []).join(', '))))));
}

function apiHelp(name) {
  return h('div', { class: 'stack how-to' },
    h('p', { class: 'hint' }, 'Um ERP ou outro sistema pode manter esta tabela pela API. Cada envio vira uma nova versão (conteúdo idêntico não cria versão). Templates publicados só passam a usá-la quando republicados.'),
    h('h3', {}, 'Tabela inteira em JSON'),
    h('pre', {}, `PUT /v1/reference-tables/${name}\nAuthorization: ApiKey <credencial com template.edit>\nContent-Type: application/json\n\n{ "columns": ["codigo", "descricao"], "rows": [["1", "Exemplo"]] }`),
    h('h3', {}, 'Arquivo CSV (cabeçalho = colunas)'),
    h('pre', {}, `POST /v1/reference-tables/${name}/import?delimiter=;\nAuthorization: ApiKey <credencial com template.edit>\nContent-Type: text/csv\n\ncodigo;descricao\n1;Exemplo`),
    h('h3', {}, 'Republicar os templates que usam versão anterior'),
    h('pre', {}, `POST /v1/reference-tables/${name}/republish?dryRun=true   (só avalia)\nPOST /v1/reference-tables/${name}/republish               (publica)`));
}

/** Conteúdo do diálogo de impacto/resultado da republicação. */
export function republishReport(result) {
  const LABEL = {
    'would-republish': ['ok', 'seria republicado'], republished: ['ok', 'republicado'],
    'would-fail': ['danger', 'os testes reprovariam: continua na versão atual'], failed: ['danger', 'testes reprovados: continua na versão atual'],
    'up-to-date': ['ok', 'já usa a versão vigente'],
  };
  return h('div', { class: 'stack' },
    h('p', {}, result.dryRun
      ? `Avaliação para a versão ${result.version} da tabela ${result.name}. Nada foi publicado ainda.`
      : `Resultado da republicação com a versão ${result.version} da tabela ${result.name}.`),
    (result.templates ?? []).length === 0
      ? h('p', { class: 'hint' }, 'Nenhum template usa uma versão anterior desta tabela.')
      : h('table', { class: 'data' },
        h('thead', {}, h('tr', {}, ['Template', 'Versão ativa', 'Tabela fixada', 'Resultado'].map((c) => h('th', {}, c)))),
        h('tbody', {}, result.templates.map((t) => {
          const [tone, text] = LABEL[t.outcome] ?? ['', t.outcome];
          return h('tr', {},
            h('td', {}, t.templateId),
            h('td', {}, `v${t.activeVersion}${t.newVersion ? ` → v${t.newVersion}` : ''}`),
            h('td', {}, `v${t.pinnedTableVersion}`),
            h('td', {}, h('span', { class: `chip chip-${tone || 'pending'}` }, icon(tone === 'danger' ? 'alert' : 'check', 'sm'), text),
              (t.diagnostics ?? []).length > 0 && h('ul', { class: 'diagnostics' }, t.diagnostics.slice(0, 5).map((d) => h('li', { class: `diag severity-${d.severity}` }, h('code', {}, d.code), ' ', d.message)))));
        }))));
}
