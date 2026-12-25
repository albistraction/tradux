// Tela Templates: os templates do serviço, a criação de um novo DE-PARA e
// como o integrador converte. Só h()/textContent.

import { h, dateTime } from './dom.js';

/**
 * props: { hasCredential, templates (null = carregando), templatesError, homeError, busy, current, newTemplateName, query,
 *          onNewTemplateName(value), onQuery(value), onCreate(), onOpen(templateId, version, operation), onContinue() }
 */
export function homeView(props) {
  const { hasCredential, templates, templatesError, homeError, busy, current, newTemplateName, query = '' } = props;
  const q = query.trim().toLowerCase();
  const shown = (templates ?? []).filter((t) => !q || t.templateId.toLowerCase().includes(q));

  const list = !hasCredential
    ? h('p', { class: 'hint' }, 'Conecte-se com a credencial da API para ver os templates da sua organização.')
    : templatesError
      ? h('p', { class: 'banner error', role: 'alert' }, templatesError)
      : templates === null
        ? h('p', { class: 'muted', role: 'status' }, 'Carregando templates…')
        : templates.length === 0
          ? h('div', { class: 'empty', id: 'no-templates' },
            h('strong', {}, 'Nenhum template publicado ainda'),
            h('span', {}, 'Um template traduz o XML de um layout de origem para um layout de destino. Dê um nome acima e crie o primeiro.'))
          : h('table', { class: 'data templates ledger', id: 'templates-table' },
            h('thead', {}, h('tr', {}, h('th', {}, 'Template'), h('th', {}, 'Operação'), h('th', { class: 'num' }, 'Versão ativa'), h('th', {}, 'Publicada em'))),
            h('tbody', {}, shown.length === 0
              ? h('tr', {}, h('td', { colspan: '4', class: 'muted' }, 'Nenhum template com esse nome.'))
              : shown.map((t) => h('tr', {
                onclick: (e) => { if (!e.target.closest('button')) props.onOpen(t.templateId, t.activeVersion, t.operation); },
              },
              h('td', {}, h('button', {
                type: 'button', class: 'link template-name', disabled: busy, 'data-template': t.templateId, title: `Abrir ${t.templateId}`,
                onclick: () => props.onOpen(t.templateId, t.activeVersion, t.operation),
              }, t.templateId)),
              h('td', { class: 'muted' }, t.operation !== 'default' ? t.operation : ''),
              h('td', { class: 'num' }, h('span', { class: 'version-tag' }, `v${t.activeVersion}`)),
              h('td', { class: 'muted' }, dateTime(t.publishedAtUtc))))));

  return h('div', { class: 'page home' },
    h('div', { class: 'home-head' },
      h('div', { class: 'grow' },
        h('h1', { id: 'home-title' }, 'Templates'),
        h('p', { class: 'hint' }, 'Cada template traduz o XML de um layout de origem para o XML de um layout de destino. O serviço guarda as versões.')),
      h('form', { class: 'new-template', id: 'new-template-form', 'aria-label': 'Novo template', onsubmit: (e) => { e.preventDefault(); props.onCreate(); } },
        h('label', { class: 'field' }, h('span', {}, 'Novo template'),
          h('input', {
            id: 'new-template-name', type: 'text', spellcheck: 'false', placeholder: 'dps-municipio', value: newTemplateName, autocomplete: 'off',
            'aria-describedby': 'new-template-help', oninput: (e) => props.onNewTemplateName(e.target.value),
          })),
        h('button', { type: 'submit', class: 'primary', id: 'btn-new-template' }, 'Criar DE-PARA'),
        h('p', { class: 'hint', id: 'new-template-help' }, 'Letras, dígitos, ".", "-" ou "_". O nome entra na rota de conversão.'))),
    homeError && h('p', { class: 'banner error', role: 'alert' }, homeError),
    current && h('div', { class: 'draft-note' },
      h('span', { class: 'grow' }, `Edição não publicada de "${current.templateId}"`, h('span', { class: 'muted' }, current.isNew ? ' (template novo)' : ` (a partir da v${current.baseVersion})`)),
      h('button', { type: 'button', class: 'sm primary', id: 'btn-continue', onclick: props.onContinue }, 'Continuar editando')),
    h('section', { class: 'home-list', 'aria-labelledby': 'list-title' },
      h('div', { class: 'list-head' },
        h('h2', { id: 'list-title', class: 'grow' }, 'Da organização', templates?.length > 0 ? h('span', { class: 'count' }, String(templates.length)) : null),
        templates?.length > 0 && h('input', {
          type: 'search', placeholder: 'Buscar template', 'aria-label': 'Buscar template', value: query, id: 'templates-search', 'data-live': '',
          oninput: (e) => props.onQuery(e.target.value),
        })),
      list),
    h('details', { class: 'how-to' },
      h('summary', {}, 'Como o integrador converte'),
      h('p', { class: 'hint' }, 'Envie o XML de origem para o template; a resposta é o XML convertido pela versão ativa. Parâmetros da requisição vão na URL como ?param.nome=valor.'),
      h('pre', {}, 'POST /v1/templates/{nome}/convert\nAuthorization: ApiKey <credencial com template.use>\nContent-Type: application/xml\n\n<xml de origem/>')));
}
