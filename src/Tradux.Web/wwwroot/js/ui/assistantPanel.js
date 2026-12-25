// Painel "Assistente" (ADR-0028): o Claude propõe mapeamentos para o rascunho; o
// autor revisa e aplica os que quiser (entra no desfazer). Só h()/textContent: o
// texto do modelo nunca vira HTML.

import { h } from './dom.js';
import { icon } from './icons.js';

/**
 * props: { status ('loading'|'available'|'unavailable'|'error'), statusError, hasKey, keyDraft, busy, error, result,
 *          proposals: [{ path, kind, text, explanation, replaces, checked }], target: { path, name }|null,
 *          hasSample, sendSample, instruction, hasSource,
 *          onKeyDraft(v), onSaveKey(), onForgetKey(), onRun(mode), onInstruction(v), onSendSample(b),
 *          onToggle(path), onToggleAll(b), onApply(), onDismiss(), onSelectPath(path) }
 */
export function assistantPanel(props) {
  const { status, hasKey, busy, result } = props;

  if (status === 'unavailable') {
    return h('div', { class: 'assistant' }, h('p', { class: 'banner warning', role: 'status' },
      'O assistente está desligado neste servidor. Quem administra o serviço liga em Assistant:Enabled.'));
  }

  if (status === 'error') {
    return h('div', { class: 'assistant' }, h('p', { class: 'banner error', role: 'alert' }, props.statusError));
  }

  return h('div', { class: 'assistant' },
    h('p', { class: 'hint' },
      'O Claude lê os dois XSDs e o mapeamento atual e propõe regras. Nada muda até você aplicar, e o que aplicar entra no desfazer.'),
    keySection(props),
    hasKey && askSection(props),
    busy && h('p', { class: 'assistant-busy', role: 'status', 'aria-live': 'polite' },
      h('span', { class: 'spinner', 'aria-hidden': 'true' }), 'O Claude está analisando o rascunho. Pode levar um ou dois minutos.'),
    props.error && h('p', { class: 'banner error', role: 'alert' }, props.error),
    result && !busy && resultSection(props));
}

function keySection(props) {
  if (props.hasKey) {
    return h('div', { class: 'assistant-key ok' },
      icon('key', 'sm'),
      h('span', { class: 'grow' }, 'Chave da Anthropic definida nesta aba.'),
      h('button', { type: 'button', class: 'link', onclick: props.onForgetKey }, 'Esquecer chave'));
  }

  return h('form', { class: 'assistant-key', onsubmit: (e) => { e.preventDefault(); props.onSaveKey(); } },
    h('label', { class: 'field' },
      h('span', {}, 'Chave da API da Anthropic'),
      h('input', {
        type: 'password', id: 'anthropic-key', autocomplete: 'off', spellcheck: 'false', placeholder: 'sk-ant-…',
        value: props.keyDraft ?? '', 'aria-describedby': 'anthropic-key-help', oninput: (e) => props.onKeyDraft(e.target.value),
      })),
    h('p', { class: 'hint', id: 'anthropic-key-help' },
      'Não é o login do claude.ai: é uma chave da API, criada em console.anthropic.com, com uso cobrado na sua conta. ',
      'Ela fica só nesta aba do navegador e vai junto de cada pedido. O servidor não a guarda.'),
    h('div', {}, h('button', { type: 'submit', class: 'primary sm' }, 'Usar esta chave')));
}

function askSection(props) {
  const { busy, target, hasSource } = props;
  const blocked = busy || !hasSource;
  return h('div', { class: 'assistant-ask' },
    !hasSource && h('p', { class: 'banner warning' }, 'Carregue o XSD de origem e o de destino para o assistente saber o que mapear.'),
    h('div', { class: 'assistant-actions' },
      h('button', { type: 'button', class: 'primary', id: 'btn-assistant-pending', disabled: blocked, onclick: () => props.onRun('pending') },
        icon('wand', 'sm'), 'Mapear obrigatórios pendentes'),
      h('button', {
        type: 'button', id: 'btn-assistant-field', disabled: blocked || !target, onclick: () => props.onRun('field'),
        title: target ? target.path : 'Selecione um campo na árvore de destino',
      }, target ? `Sugerir para "${target.name}"` : 'Sugerir para o campo selecionado')),
    h('label', { class: 'field' },
      h('span', {}, 'Pedido ao Claude (opcional)'),
      h('textarea', {
        id: 'assistant-instruction', rows: '3', maxlength: '4000', spellcheck: 'true', value: props.instruction ?? '',
        placeholder: 'Ex.: o código de serviço vem de ItemServico.Codigo sem pontos; a alíquota vem em percentual.',
        oninput: (e) => props.onInstruction(e.target.value),
      })),
    h('div', { class: 'assistant-row' },
      h('button', { type: 'button', class: 'sm', disabled: blocked, onclick: () => props.onRun('ask') }, icon('send', 'sm'), 'Enviar pedido'),
      h('span', { class: 'muted' }, 'O pedido também vale para os botões acima.')),
    h('fieldset', { class: 'assistant-privacy' },
      h('legend', {}, 'O que vai para a Anthropic'),
      h('p', { class: 'hint' }, 'Sempre: a estrutura dos XSDs, o mapeamento atual e os nomes e colunas das tabelas de referência (sem as linhas).'),
      h('label', { class: 'check' },
        h('input', { type: 'checkbox', id: 'assistant-send-sample', checked: props.sendSample && props.hasSample, disabled: !props.hasSample, onchange: (e) => props.onSendSample(e.target.checked) }),
        h('span', {}, props.hasSample
          ? 'Enviar também o XML de exemplo e o esperado. Eles têm os dados do documento (CPF/CNPJ, nomes, valores). Com eles o Claude testa as propostas.'
          : 'Sem XML de exemplo na área de teste: as propostas são validadas, mas não testadas.'))));
}

function resultSection(props) {
  const { result, proposals } = props;
  const chosen = proposals.filter((p) => p.checked).length;
  const usage = result.usage;
  return h('section', { class: 'assistant-result', 'aria-labelledby': 'assistant-result-title' },
    h('h3', { id: 'assistant-result-title' }, proposals.length > 0 ? `${proposals.length} proposta(s)` : 'Resposta'),
    h('div', { class: 'assistant-message' }, result.message),
    result.truncated && h('p', { class: 'banner warning' }, 'O Claude atingiu o limite de etapas deste pedido. Aplique o que servir e peça de novo para continuar.'),
    testLine(result.test),
    proposals.length > 0 && h('div', { class: 'assistant-proposals' },
      h('label', { class: 'check select-all' },
        h('input', { type: 'checkbox', checked: chosen === proposals.length, onchange: (e) => props.onToggleAll(e.target.checked) }),
        h('span', {}, 'Selecionar todas')),
      h('ul', { class: 'proposal-list' }, proposals.map((p) => h('li', { class: 'proposal' },
        h('label', { class: 'check' },
          h('input', { type: 'checkbox', checked: p.checked, 'aria-label': `Aplicar proposta para ${p.path}`, onchange: () => props.onToggle(p.path) })),
        h('div', { class: 'proposal-body' },
          h('button', { type: 'button', class: 'link path', onclick: () => props.onSelectPath(p.path), title: 'Mostrar na árvore de destino' }, p.path),
          h('code', { class: 'formula' }, p.text),
          p.explanation && h('p', { class: 'hint' }, p.explanation),
          p.replaces && h('span', { class: 'chip chip-pending' }, 'substitui a regra atual'))))),
      h('div', { class: 'assistant-row' },
        h('button', { type: 'button', class: 'primary', id: 'btn-assistant-apply', disabled: chosen === 0, onclick: props.onApply }, icon('check', 'sm'), `Aplicar ${chosen} selecionada(s)`),
        h('button', { type: 'button', class: 'quiet', onclick: props.onDismiss }, 'Descartar'))),
    result.rejected?.length > 0 && h('details', { class: 'assistant-rejected' },
      h('summary', {}, `${result.rejected.length} tentativa(s) recusada(s) pela validação`),
      h('ul', {}, result.rejected.map((r) => h('li', {}, h('code', {}, r.targetPath), ` ${r.reason}`)))),
    usage && h('p', { class: 'muted usage' },
      `Uso: ${fmt(usage.inputTokens + usage.cacheReadInputTokens + usage.cacheCreationInputTokens)} tokens de entrada (${fmt(usage.cacheReadInputTokens)} do cache), `
      + `${fmt(usage.outputTokens)} de saída, ${usage.modelCalls} chamada(s) ao modelo.`));
}

function testLine(test) {
  if (!test) return null;
  const ok = test.generation?.success;
  const match = test.expectedXmlMatches;
  return h('p', { class: `assistant-test ${ok ? 'ok' : 'bad'}` },
    icon(ok ? 'checkCircle' : 'alertCircle', 'sm'),
    ok ? 'Com as propostas, o XML de exemplo gera um documento válido' : 'Com as propostas, o XML de exemplo ainda não gera um documento válido',
    match === true ? ' e igual ao esperado.' : match === false ? ', mas diferente do esperado.' : '.');
}

const fmt = (n) => Number(n ?? 0).toLocaleString('pt-BR');
