// Teste do DE-PARA, recolhível (recolhido = uma linha com Testar): XML de exemplo (entrada) → XML gerado →
// comparação com o XML esperado (ex.: a saída do conversor antigo). A decisão
// igual/diferente é do serviço (comparação semântica); a diferença de linhas é
// só para achar onde está.

import { h } from './dom.js';
import { icon } from './icons.js';
import { xpathToPath, testDiagnostics } from '../model/diagnostics.js';
import { decodeXml } from '../model/files.js';
import { formatXml, diffLines, diffStats } from '../model/xmlDiff.js';
import { qualityPanel } from './qualityPanel.js';

const SEVERITY_LABEL = { Critical: 'crítico', Warning: 'aviso', Info: 'informação' };

const TABS = [
  { id: 'result', label: 'Resultado' },
  { id: 'xml', label: 'XML gerado' },
  { id: 'diff', label: 'Comparação' },
  { id: 'quality', label: 'Relatório estrutural' },
  { id: 'rule', label: 'Regra montada' },
];

/**
 * props: { sampleXml, expectedXml, requestParameters [[nome, valor]], fixedNow, busy, stale, tab,
 *          result, localProblems, error, mappingTemplate, quality: { result, error, stale },
 *          collapsed, onToggle(),
 *          onSampleXml, onExpectedXml, onParameters(rows), onFixedNow(text), onTest, onQuality, onTab(id), onUseGenerated(), onSelectPath }
 */
export function testArea(props) {
  if (props.collapsed) return collapsedBar(props);
  return [
    inputColumn(props),
    expectedColumn(props),
    resultColumn(props),
  ];
}

// Recolhido: só o que leva ao teste. O resultado aparece ao abrir (Testar abre sozinho).
function collapsedBar(props) {
  const { result, busy } = props;
  const problems = result ? testDiagnostics(result).length : 0;
  const status = props.error ? 'o último teste falhou'
    : !result ? 'nenhum teste ainda'
      : props.stale ? 'resultado desatualizado'
        : problems > 0 ? `${problems} problema(s) no último teste` : 'último teste sem problemas';
  return h('div', { class: 'test-bar' },
    h('button', { type: 'button', class: 'quiet sm', id: 'btn-toggle-test', 'aria-expanded': 'false', onclick: props.onToggle }, icon('chevronRight', 'sm'), 'Teste'),
    h('span', { class: `test-bar-status${problems > 0 || props.error ? ' bad' : ''}` }, status),
    h('div', { class: 'tools' }, testButtons(props, busy)));
}

function testButtons(props, busy) {
  return [
    h('button', { type: 'button', class: 'primary sm', id: 'btn-test', disabled: busy, 'aria-busy': busy ? 'true' : null, onclick: props.onTest, 'aria-keyshortcuts': 'Control+Enter', title: 'Testar (Ctrl+Enter)' }, icon('play', 'sm'), 'Testar'),
    h('button', { type: 'button', class: 'sm quiet', id: 'run-quality', disabled: busy, onclick: props.onQuality, title: 'Gera dados sintéticos do XSD e testa obrigatórios, limites, enumerações, repetições, nulos e casos inválidos' }, 'Testes estruturais'),
  ];
}

function inputColumn(props) {
  const rows = props.requestParameters ?? [];
  const setRow = (i, column, value) => props.onParameters(rows.map((r, j) => (j === i ? r.map((c, k) => (k === column ? value : c)) : r)));
  return h('section', { class: 'test-col', 'aria-labelledby': 'sample-title' },
    h('div', { class: 'test-col-head' },
      h('h2', { id: 'sample-title' }, h('label', { for: 'sample-xml' }, 'XML de exemplo (entrada)')),
      h('div', { class: 'tools' },
        h('label', { class: 'btn sm', for: 'sample-file', title: 'Carregar de um arquivo .xml' }, icon('upload', 'sm'), 'Arquivo'),
        h('input', {
          id: 'sample-file', class: 'visually-hidden', type: 'file', accept: '.xml,application/xml,text/xml', 'aria-label': 'Carregar XML de exemplo de arquivo',
          onchange: async (e) => {
            const file = e.target.files[0];
            if (file) props.onSampleXml(decodeXml(await file.arrayBuffer()));
          },
        }))),
    h('textarea', {
      id: 'sample-xml', spellcheck: 'false', value: props.sampleXml,
      placeholder: 'Cole aqui um XML real no formato do XSD de origem.',
      oninput: (e) => props.onSampleXml(e.target.value),
    }),
    h('details', { class: 'test-params', open: rows.length > 0 || Boolean(props.fixedNow) },
      h('summary', {}, `Parâmetros da requisição${rows.length ? ` (${rows.length})` : ''}`),
      h('p', { class: 'hint' }, 'Valores de teste dos parâmetros que o integrador envia junto com o XML (?param.nome=valor). Para usar um numa tag, escolha "Parâmetro da requisição" na regra dela. O valor de teste é gravado no cenário publicado: não use dado real sigiloso.'),
      rows.length > 0 && h('table', {},
        h('tbody', {}, rows.map(([name, value], i) => h('tr', {},
          h('td', {}, h('input', { type: 'text', value: name, placeholder: 'nome', 'aria-label': `Nome do parâmetro ${i + 1}`, spellcheck: 'false', oninput: (e) => setRow(i, 0, e.target.value) })),
          h('td', {}, h('input', { type: 'text', value, placeholder: 'valor', 'aria-label': `Valor do parâmetro ${i + 1}`, spellcheck: 'false', oninput: (e) => setRow(i, 1, e.target.value) })),
          h('td', {}, h('button', { type: 'button', class: 'quiet icon-only', 'aria-label': `Remover parâmetro ${i + 1}`, onclick: () => props.onParameters(rows.filter((_, j) => j !== i)) }, icon('x', 'sm'))))))),
      h('div', { class: 'row' },
        h('button', { type: 'button', class: 'link', onclick: () => props.onParameters([...rows, ['', '']]) }, '+ parâmetro'),
        h('label', { class: 'inline' }, 'Data e hora fixas',
          h('input', {
            type: 'text', value: props.fixedNow ?? '', placeholder: '2026-01-31T10:00:00-03:00', spellcheck: 'false',
            'aria-label': 'Data e hora fixas da geração (opcional)', title: 'Deixa o XML esperado determinístico quando a regra usa "data e hora atual".',
            oninput: (e) => props.onFixedNow(e.target.value),
          })))));
}

function expectedColumn(props) {
  return h('section', { class: 'test-col', 'aria-labelledby': 'expected-title' },
    h('div', { class: 'test-col-head' },
      h('h2', { id: 'expected-title' }, h('label', { for: 'expected-xml' }, 'XML esperado')),
      h('div', { class: 'tools' },
        props.result?.generation?.xml && h('button', {
          type: 'button', class: 'sm quiet', id: 'btn-use-generated', title: 'Copia o XML gerado pelo último teste para o XML esperado',
          onclick: props.onUseGenerated,
        }, icon('copy', 'sm'), 'Usar o gerado'))),
    h('textarea', {
      id: 'expected-xml', spellcheck: 'false', value: props.expectedXml,
      placeholder: 'Cole a saída esperada (ex.: do conversor atual). Obrigatório para publicar: vira o cenário com resultado esperado.',
      oninput: (e) => props.onExpectedXml(e.target.value),
    }));
}

function resultColumn(props) {
  const { result, busy, tab = 'result' } = props;
  const diagnostics = result ? testDiagnostics(result) : [];
  const counts = {
    result: diagnostics.length || null,
    quality: props.quality.result ? (props.quality.result.report?.cases ?? []).filter((c) => !c.passed).length || null : null,
  };

  return h('section', { class: 'test-col', 'aria-labelledby': 'result-title' },
    h('div', { class: 'test-col-head' },
      h('h2', { id: 'result-title', class: 'visually-hidden' }, 'Resultado do teste'),
      h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Resultado do teste' },
        TABS.map((t) => h('button', {
          type: 'button', class: 'tab', role: 'tab', id: `tab-${t.id}`, 'aria-selected': String(tab === t.id), 'aria-controls': `tabpanel-${t.id}`,
          tabindex: tab === t.id ? '0' : '-1',
          onclick: () => props.onTab(t.id),
          onkeydown: (e) => {
            const i = TABS.findIndex((x) => x.id === t.id);
            const next = e.key === 'ArrowRight' ? TABS[(i + 1) % TABS.length] : e.key === 'ArrowLeft' ? TABS[(i + TABS.length - 1) % TABS.length] : null;
            if (next) { e.preventDefault(); props.onTab(next.id); }
          },
        }, t.label, counts[t.id] ? h('span', { class: 'count' }, `(${counts[t.id]})`) : null))),
      h('div', { class: 'tools' },
        testButtons(props, busy),
        props.onToggle && h('button', { type: 'button', class: 'quiet icon-only', id: 'btn-toggle-test', 'aria-expanded': 'true', 'aria-label': 'Recolher o teste', title: 'Recolher o teste', onclick: props.onToggle }, icon('chevronDown', 'sm')))),
    h('div', { class: 'test-result', id: 'test-panel' },
      tabPanel('result', tab, resultSummary(props, diagnostics)),
      tabPanel('xml', tab, generatedXml(props)),
      tabPanel('diff', tab, comparison(props)),
      tabPanel('quality', tab, h('section', { id: 'quality-panel', 'aria-label': 'Testes estruturais' },
        !props.quality.result && !props.quality.error && h('p', { class: 'hint' }, 'Os testes estruturais geram dados a partir do XSD de destino e conferem obrigatórios, limites, enumerações, repetições, nulos e casos inválidos. A publicação roda os mesmos.'),
        qualityPanel({ ...props.quality, onSelectPath: props.onSelectPath }))),
      tabPanel('rule', tab, props.mappingTemplate
        ? h('div', { class: 'template-json' }, h('p', { class: 'hint' }, 'O JSON que o serviço recebe (somente leitura).'), h('pre', {}, JSON.stringify(props.mappingTemplate, null, 2)))
        : h('p', { class: 'hint' }, 'A regra montada aparece quando todas as expressões estiverem completas.'))));
}

const tabPanel = (id, active, content) => h('div', { role: 'tabpanel', id: `tabpanel-${id}`, 'aria-labelledby': `tab-${id}`, hidden: id !== active }, content);

function resultSummary(props, diagnostics) {
  const { result, localProblems, error, busy } = props;
  const parts = [];
  if (busy) parts.push(h('p', { class: 'muted' }, 'Testando…'));
  if (error) parts.push(h('p', { class: 'banner error', role: 'alert' }, error));
  if (localProblems.length > 0) {
    parts.push(h('div', { class: 'banner warning', role: 'alert' },
      h('strong', {}, 'Complete o DE-PARA antes de testar:'),
      h('ul', {}, localProblems.map((p) => h('li', {}, p)))));
  }

  if (!result && !error && localProblems.length === 0 && !busy) {
    parts.push(h('div', { class: 'empty' },
      h('strong', {}, 'Nenhum teste ainda'),
      h('span', {}, 'Cole um XML de exemplo à esquerda e use Testar (Ctrl+Enter). Com o XML esperado preenchido, o resultado compara os dois.')));
  }

  if (result) {
    parts.push(h('div', { class: `banner ${result.publishable ? 'ok' : 'error'}`, role: 'status' },
      icon(result.publishable ? 'checkCircle' : 'alertCircle'),
      result.publishable
        ? `DE-PARA válido: gera XML válido contra o XSD${result.expectedXmlMatches ? ' e igual ao XML esperado.' : result.expectedXmlMatches === false ? ', mas diferente do XML esperado.' : '.'}`
        : 'DE-PARA ainda não é válido — veja os diagnósticos.',
      props.stale ? h('span', { class: 'muted' }, ' O DE-PARA mudou desde este teste.') : null));

    if (diagnostics.length > 0) {
      parts.push(h('ul', { class: 'diagnostics' }, diagnostics.map((d) => {
        const path = xpathToPath(d.destinationXPath);
        return h('li', { class: `diag severity-${d.severity}` },
          h('div', { class: 'row' },
            h('span', { class: 'badge' }, SEVERITY_LABEL[d.severity] ?? d.severity),
            path ? h('button', { type: 'button', class: 'link', onclick: () => props.onSelectPath(path), title: 'Ir para o campo' }, d.destinationXPath) : null,
            h('code', {}, d.code)),
          h('div', {}, d.message),
          d.suggestion && h('div', { class: 'hint' }, `Sugestão: ${d.suggestion}`));
      })));
    }
  }

  return parts;
}

function generatedXml(props) {
  const xml = props.result?.generation?.xml;
  if (!xml) return h('p', { class: 'hint' }, 'O XML gerado aparece aqui depois de um teste que gera XML.');
  return h('pre', { class: 'xml' }, xml);
}

function comparison(props) {
  const result = props.result;
  const generated = result?.generation?.xml;
  const expected = result?.testedExpectedXml ?? '';
  if (!generated) return h('p', { class: 'hint' }, 'Teste com um XML esperado preenchido para comparar.');
  if (!expected.trim()) return h('p', { class: 'hint' }, 'Este teste foi feito sem XML esperado. Preencha o XML esperado e teste de novo.');
  const noDeclaration = (xml) => xml.replace(/^\s*<\?xml[^>]*\?>/, '');
  const diff = diffLines(formatXml(noDeclaration(expected)), formatXml(noDeclaration(generated)));
  const stats = diffStats(diff);
  if (result.expectedXmlMatches) {
    return h('div', { class: 'banner ok', role: 'note' }, icon('checkCircle'),
      'O serviço considera os dois XML iguais (comparação semântica: ignora prefixos de namespace, ordem de atributos e formatação).');
  }

  return [
    h('div', { class: `banner ${result.expectedXmlMatches ? 'ok' : 'warning'}`, role: 'note' },
      result.expectedXmlMatches
        ? 'O serviço considera os dois XML iguais (comparação semântica: ignora prefixos de namespace e formatação).'
        : `O XML gerado é diferente do esperado. ${stats.removed} linha(s) só no esperado, ${stats.added} só no gerado.`),
    h('div', { class: 'diff-legend' },
      h('span', {}, '− só no esperado'), h('span', {}, '+ só no gerado'),
      h('span', {}, 'Os dois foram formatados do mesmo jeito para a comparação.')),
    h('div', { class: 'diff', role: 'region', 'aria-label': 'Diferenças por linha' },
      diff.map((d) => h('div', { class: d.type }, h('span', { class: 'visually-hidden' }, d.type === 'added' ? 'só no gerado: ' : d.type === 'removed' ? 'só no esperado: ' : ''), d.text))),
  ];
}
