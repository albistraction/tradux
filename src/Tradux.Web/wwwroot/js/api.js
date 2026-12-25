// Cliente HTTP do microsserviço (o editor só fala HTTP com Tradux.Api —
// CONTAINERS.md): endpoints de desenho, sem estado, e os templates
// versionados pelo próprio serviço (/v1/templates, ADR-0025).

const baseUrl = () => (globalThis.TRADUX_EDITOR_CONFIG?.apiBaseUrl ?? '').replace(/\/$/, '');

export class ApiError extends Error {
  constructor(message, status) {
    super(message);
    this.status = status;
  }
}

// Credencial da API (Fase 9): só na sessão do navegador — nunca em
// localStorage nem na edição guardada; vai no cabeçalho Authorization.
const CREDENTIAL_KEY = 'tradux.apiKey';
let credential = null;
try {
  credential = sessionStorage.getItem(CREDENTIAL_KEY);
} catch {
  credential = null;
}

export function setCredential(secret) {
  credential = secret?.trim() || null;
  try {
    if (credential) sessionStorage.setItem(CREDENTIAL_KEY, credential);
    else sessionStorage.removeItem(CREDENTIAL_KEY);
  } catch {
    // armazenamento indisponível: a credencial vale só nesta página
  }
}

export const hasCredential = () => Boolean(credential);

/**
 * Chama a API e devolve o corpo. `answers`: status que não são sucesso HTTP mas
 * trazem um resultado a mostrar (ex.: 422 de publicação recusada pelos gates).
 */
async function request(method, path, body, { answers = [], forbidden = 'A credencial não tem permissão para esta ação.', contentType = null, headers: extra = {} } = {}) {
  const headers = { ...(body === undefined ? {} : { 'Content-Type': contentType ?? 'application/json' }), ...extra };
  if (credential) headers.Authorization = `ApiKey ${credential}`;
  let response;
  try {
    response = await fetch(`${baseUrl()}${path}`, {
      method,
      headers,
      body: body === undefined ? undefined : contentType ? body : JSON.stringify(body),
    });
  } catch {
    throw new ApiError(`Não foi possível falar com a API em ${baseUrl() || '(mesma origem)'}. Ela está em execução?`, 0);
  }

  const text = await response.text();
  let payload = null;
  try {
    payload = text ? JSON.parse(text) : null;
  } catch {
    payload = { detail: text.slice(0, 300) };
  }
  if (response.ok || answers.includes(response.status)) return payload;
  if (response.status === 401) throw new ApiError('Credencial ausente ou inválida: informe a credencial da API no topo da página.', 401);
  if (response.status === 403) throw new ApiError(forbidden, 403);
  if (response.status === 404 && !payload?.detail) throw new ApiError('Não encontrado (HTTP 404).', 404);
  // ProblemDetails (400) traz a explicação em "detail".
  throw new ApiError(payload?.detail ?? payload?.title ?? `Erro HTTP ${response.status}.`, response.status);
}

export const listOperators = () => request('GET', '/v1/design/operators');

/** schema: { files: [{ name, contentBase64 }], entryPoint, rootElementName? } */
export const describeSchema = (schema) => request('POST', '/v1/design/schema', schema);

/** XSD de origem (Fase 12): mesma forma do schema; devolve a árvore de campos de origem. */
export const describeSourceSchema = (schema) => request('POST', '/v1/design/source-schema', schema);

/** XSD de destino atual × novo, com o mapeamento atual: mudanças e o que remapear (Fase 14, ADR-0017). */
export const compareSchemas = (body) => request('POST', '/v1/design/schema-changes', body);

/** draft: { schema, mapping, sourceSchema, sourceXml, lookupTables, expectedXml? } */
export const testDraft = (draft) => request('POST', '/v1/design/test', draft);

const template = (templateId) => `/v1/templates/${encodeURIComponent(templateId)}`;

/** Operação do template: `default` vai sem query; outras (cadastros anteriores ao ADR-0025) vão em ?operation=. */
const op = (operation) => (operation && operation !== 'default' ? `?operation=${encodeURIComponent(operation)}` : '');

/** Templates da organização da credencial, com a versão ativa. */
export const listTemplates = () => request('GET', '/v1/templates');

/** Histórico de versões (mais nova primeiro). */
export const listVersions = (templateId, operation) => request('GET', `${template(templateId)}/versions${op(operation)}`);

/** Conteúdo de uma versão: { schema, sourceSchema, mapping, lookupTables, scenarios, ... }. */
export const getVersion = (templateId, version, operation) => request('GET', `${template(templateId)}/versions/${version}${op(operation)}`);

/** Reativa uma versão anterior: 200 = { success, activeVersion }; 409 = recusado (devolve o motivo). */
export const rollback = (templateId, version, operation) => request('POST', `${template(templateId)}/rollback${op(operation)}`, { version },
  { answers: [409], forbidden: 'A credencial não tem permissão para reativar versões (template.publish).' });

/**
 * Publica a próxima versão do template (PUT /v1/templates/{nome}): 200 = publicada;
 * 422 = recusada pelos gates (devolve o resultado com diagnósticos e relatório, sem lançar).
 */
export const publishTemplate = (templateId, body, operation) => request('PUT', `${template(templateId)}${op(operation)}`, body,
  { answers: [409, 422], forbidden: 'A credencial não tem permissão para publicar (template.publish).' });

/**
 * Baixa o pacote da versão (.traduxpkg, ADR-0031) para o repositório de deploy: o arquivo vai
 * para o Git e o serviço em produção o carrega pelo manifesto.
 */
export async function downloadPackage(templateId, version, operation) {
  const headers = credential ? { Authorization: `ApiKey ${credential}` } : {};
  let response;
  try {
    response = await fetch(`${baseUrl()}${template(templateId)}/versions/${version}/package${op(operation)}`, { headers });
  } catch {
    throw new ApiError(`Não foi possível falar com a API em ${baseUrl() || '(mesma origem)'}. Ela está em execução?`, 0);
  }

  if (response.status === 403) throw new ApiError('A credencial não tem permissão para exportar (template.export).', 403);
  if (!response.ok) {
    const text = await response.text();
    let detail = null;
    try { detail = JSON.parse(text)?.detail; } catch { detail = null; }
    throw new ApiError(detail ?? `Exportação recusada (HTTP ${response.status}).`, response.status);
  }

  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement('a');
  link.href = url;
  link.download = `${templateId}-v${version}.traduxpkg`;
  document.body.append(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** draft: { schema, mapping, lookupTables } — testes estruturais automáticos (Fase 8). */
export const checkQuality = (draft) => request('POST', '/v1/design/quality', draft);

// ---------------------------------------------------------------- tabelas de referência (ADR-0027)

const referenceTable = (name) => `/v1/reference-tables/${encodeURIComponent(name)}`;

/** Versão vigente de cada tabela da organização (sem as linhas). */
export const listReferenceTables = () => request('GET', '/v1/reference-tables');

/** Conteúdo da versão vigente (ou `version`) e os templates que dependem dela (`dependents`). */
export const getReferenceTable = (name, version) => request('GET', `${referenceTable(name)}${version ? `?version=${version}` : ''}`);

export const listReferenceTableVersions = (name) => request('GET', `${referenceTable(name)}/versions`);

/** Grava a tabela inteira como nova versão: { columns, rows }. */
export const saveReferenceTable = (name, body) => request('PUT', referenceTable(name), body,
  { forbidden: 'A credencial não tem permissão para editar tabelas (template.edit).' });

/** Importa CSV (text/csv) ou JSON como nova versão. */
export const importReferenceTable = (name, content, format) => request('POST', `${referenceTable(name)}/import`, content,
  { contentType: format === 'json' ? 'application/json' : 'text/csv; charset=utf-8', forbidden: 'A credencial não tem permissão para importar tabelas (template.edit).' });

/** Arquiva; 409 = recusado porque algum template ativo usa a tabela (devolve { usedBy }). */
export const archiveReferenceTable = (name) => request('DELETE', referenceTable(name), undefined,
  { answers: [409], forbidden: 'A credencial não tem permissão para arquivar tabelas (template.edit).' });

/** Republica os templates que fixam versão anterior; dryRun = só avalia o impacto. */
export const republishReferenceTable = (name, dryRun) => request('POST', `${referenceTable(name)}/republish${dryRun ? '?dryRun=true' : ''}`, undefined,
  { forbidden: 'A credencial não tem permissão para republicar (template.publish).' });

// ---------------------------------------------------------------- assistente (ADR-0028)

// Chave da API da Anthropic do usuário: só nesta aba (sessionStorage), nunca na edição
// guardada nem no servidor — vai por pedido no cabeçalho X-Anthropic-Api-Key.
const ANTHROPIC_KEY = 'tradux.anthropicKey';
let anthropicKey = null;
try {
  anthropicKey = sessionStorage.getItem(ANTHROPIC_KEY);
} catch {
  anthropicKey = null;
}

export function setAnthropicKey(secret) {
  anthropicKey = secret?.trim() || null;
  try {
    if (anthropicKey) sessionStorage.setItem(ANTHROPIC_KEY, anthropicKey);
    else sessionStorage.removeItem(ANTHROPIC_KEY);
  } catch {
    // armazenamento indisponível: a chave vale só nesta página
  }
}

export const hasAnthropicKey = () => Boolean(anthropicKey);

/** { available }: se o assistente está ligado no servidor. */
export const assistantStatus = () => request('GET', '/v1/design/assistant', undefined,
  { forbidden: 'A credencial não tem permissão para usar o assistente (assistant.use).' });

/** body: { schema, sourceSchema, mapping, mode, targetPath?, instruction?, sampleXml?, expectedXml?, lookupTables, parameters?, now? } */
export const runAssistant = (body) => request('POST', '/v1/design/assistant', body, {
  headers: anthropicKey ? { 'X-Anthropic-Api-Key': anthropicKey } : {},
  forbidden: 'A credencial não tem permissão para usar o assistente (assistant.use).',
});
