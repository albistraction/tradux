// Painéis laterais "Publicar" e "Versões": o que falta para publicar, a
// publicação da próxima versão e o histórico (abrir uma versão, reativá-la).
// Só h()/textContent.

import { h, dateTime } from './dom.js';
import { icon } from './icons.js';
import { describePublication } from '../model/publish.js';
import { qualityReport } from './qualityPanel.js';

/**
 * props: { templateId, isNew, baseVersion, nextVersion, checklist [{ text, ok, action }], problems, result, error, busy, canPublish,
 *          onTemplateId(value), onPublish(), onAction(action), onSelectPath(path) }
 */
export function publishPanel(props) {
  const { templateId, isNew, baseVersion, nextVersion, checklist, problems, result, error, busy, canPublish } = props;
  const summary = describePublication(result);
  return h('div', { class: 'stack', id: 'publish-panel' },
    h('p', { class: 'hint' }, 'Cada publicação vira a próxima versão do template no serviço. A versão ativa é a que converte os XML do integrador.'),
    h('ul', { class: 'checklist', 'aria-label': 'Antes de publicar' },
      checklist.map((c) => h('li', { class: c.ok ? 'ok' : 'todo' },
        icon(c.ok ? 'checkCircle' : 'alertCircle'),
        h('span', { class: 'grow' }, c.text, h('span', { class: 'visually-hidden' }, c.ok ? ': pronto' : ': pendente')),
        !c.ok && c.action && h('button', { type: 'button', class: 'link', onclick: () => props.onAction(c.action) }, 'resolver'))),
      h('li', { class: 'server' }, icon('info'), h('span', {}, 'Ao publicar, o serviço compila, roda os testes estruturais e o cenário; se algo falhar, a versão ativa não muda.'))),
    h('div', { class: 'publish-target' },
      h('label', { class: 'publish-field' }, 'Template',
        h('input', {
          type: 'text', id: 'publish-templateId', value: templateId ?? '', spellcheck: 'false', placeholder: 'dps-municipio',
          disabled: !isNew, oninput: (e) => props.onTemplateId(e.target.value),
        })),
      h('button', { type: 'button', class: 'primary', id: 'btn-publish', disabled: busy || !canPublish, 'aria-busy': busy ? 'true' : null, onclick: props.onPublish },
        `Publicar versão ${nextVersion}`)),
    !isNew && baseVersion != null && h('p', { class: 'muted', id: 'publish-base' }, `Editando a partir da versão ${baseVersion}.`),
    problems.length > 0 && h('div', { class: 'banner warning', role: 'alert' }, h('strong', {}, 'Ainda não dá para publicar:'), h('ul', {}, problems.map((p) => h('li', {}, p)))),
    error && h('p', { class: 'banner error', role: 'alert' }, error),
    summary && h('div', { class: `banner ${summary.ok ? 'ok' : 'error'}`, role: 'status', id: 'publish-status' }, icon(summary.ok ? 'checkCircle' : 'alertCircle'), summary.text),
    summary && !summary.ok && result.diagnostics?.length > 0 && h('ul', { class: 'diagnostics' }, result.diagnostics.slice(0, 20).map((d) =>
      h('li', { class: `diag severity-${d.severity}` }, h('code', {}, d.code), ' ', d.destinationXPath ?? '', h('div', {}, d.message)))),
    summary && result.report && h('div', {}, qualityReport({ report: result.report, passed: result.report.passed, onSelectPath: props.onSelectPath })));
}

/** props: { templateId, isNew, versions, versionsError, error, busy, canPublish, owner, onOpenVersion(v), onRollback(v), onExport(v) } */
export function versionsPanel(props) {
  const { templateId, isNew, versions, versionsError, busy, canPublish } = props;
  if (isNew) {
    return h('div', { class: 'empty' }, h('strong', {}, 'Ainda sem versões'), h('span', {}, 'A primeira publicação cria a versão 1 deste template.'));
  }

  if (!versions && !versionsError) {
    return h('p', { class: 'hint', role: 'status' }, 'Carregando as versões do serviço…');
  }

  const active = versions?.find((v) => v.status === 'Active');
  return h('section', { class: 'versions stack', 'aria-label': `Versões de ${templateId}` },
    versionsError && h('p', { class: 'banner error', role: 'alert' }, versionsError),
    props.error && h('p', { class: 'banner error', role: 'alert' }, props.error),
    active && h('p', { class: 'hint' }, `O serviço converte com a v${active.version}: POST /v1/templates/${templateId}/convert${props.operation && props.operation !== 'default' ? `?operation=${props.operation}` : ''}`),
    props.owner === 'seed' && h('p', { class: 'banner warning', role: 'note' },
      'Este template é carregado do manifesto de deploy: a versão no ar só muda pelo pacote no repositório. ',
      'Edite, teste, exporte o pacote da nova versão e troque o arquivo no repositório.'),
    versions?.length > 0 && h('table', { class: 'data', id: 'versions-table' },
      h('thead', {}, h('tr', {}, h('th', {}, 'Versão'), h('th', {}, 'Publicada em'), h('th', {}, 'Situação'), h('th', {}, h('span', { class: 'visually-hidden' }, 'Ações')))),
      h('tbody', {}, versions.map((v) => h('tr', { class: v.status === 'Active' ? 'active' : null },
        h('td', {}, `v${v.version}`),
        h('td', {}, dateTime(v.publishedAtUtc)),
        h('td', {}, v.status === 'Active' ? h('span', { class: 'chip chip-ok' }, icon('check', 'sm'), 'ativa') : 'anterior'),
        h('td', { class: 'nowrap' },
          h('button', { type: 'button', class: 'sm quiet', disabled: busy, onclick: () => props.onOpenVersion(v.version), 'aria-label': `Abrir a versão ${v.version} no editor` }, 'Abrir'),
          h('button', {
            type: 'button', class: 'sm quiet', disabled: busy, onclick: () => props.onExport?.(v.version), 'aria-label': `Exportar o pacote da versão ${v.version}`,
            title: 'Baixa o pacote (.traduxpkg) para o repositório de deploy',
          }, 'Exportar'),
          v.status !== 'Active' && props.owner !== 'seed' && h('button', {
            type: 'button', class: 'sm', disabled: busy || !canPublish, onclick: () => props.onRollback(v.version), 'aria-label': `Reativar a versão ${v.version}`,
          }, 'Reativar')))))));
}
