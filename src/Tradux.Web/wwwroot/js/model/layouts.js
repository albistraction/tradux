// Versões de layout de um template (ADR-0030): cada versão (ex.: 1.01, 1.04) tem XSD de origem,
// DE-PARA e XSD de destino próprios, e condições que a identificam no XML de entrada (uma ou
// várias tags: atributo, texto de elemento ou namespace). A ordem da lista é a ordem de
// tentativa quando o XML não declara a versão. Módulo puro.
//
// Estado no editor: { require, active, variants: [{ label, target, conditions: [{ path, values, match }], editor }] }.
// match: 'value' (o valor da tag é um dos aceitos; padrão) ou 'present' (a tag existe, qualquer conteúdo).
// A versão em edição vive nos campos normais do editor (state.schema, state.mappings...); as
// outras guardam esses campos em `editor`. `values` é o texto digitado ("1.01, 1.02").

/** Campos do editor que pertencem a uma versão de layout. */
export const VARIANT_FIELDS = [
  'schema', 'tree', 'sourceSchema', 'sourceTree', 'pickers', 'sampleXml', 'requestParameters', 'fixedNow', 'mappings',
  'schemaChanges', 'schemaChangesError', 'lookupTables', 'selectedPath', 'expectedXml', 'testResult', 'testError',
  'qualityResult', 'qualityError', 'qualityStale', 'history', 'baseline',
];

export const LABEL = /^[A-Za-z0-9._-]{1,32}$/;
export const MAX_LAYOUTS = 8;
export const DEFAULT_PATH = '/*/@versao';

/** Caminhos de exemplo para o autor (mesma sintaxe restrita do serviço). */
export const PATH_EXAMPLES = [
  ['/*/@versao', 'atributo "versao" da raiz'],
  ['/*/infDPS/@versao', 'atributo de um filho da raiz'],
  ['/*/Cabecalho/Versao', 'texto de um elemento'],
  ['/*/#namespace', 'namespace da raiz'],
];

export const MATCH_VALUE = 'value';
export const MATCH_PRESENT = 'present';

/** Modo de uma condição ('present' só quando explícito; o serviço devolve "Present"). */
export const matchOf = (condition) => (String(condition?.match ?? '').toLowerCase() === MATCH_PRESENT ? MATCH_PRESENT : MATCH_VALUE);

const MAX_STEPS = 8;

/**
 * Tags e atributos do XSD de origem para escolher na condição (sem digitar caminho): cada opção é
 * { value: caminho restrito do serviço, label: "DPS › infDPS › @versao" }. Elementos de lista entram
 * pela estrutura do item (vale a primeira ocorrência no XML). Até 8 elementos de profundidade.
 */
export function tagOptions(sourceTree) {
  const rootName = sourceTree?.rootElementName;
  if (!rootName || !sourceTree.root) return [];
  const out = [];
  const visit = (node, steps) => {
    const children = node.type === 'list' ? node.item?.children : node.children;
    for (const child of children ?? []) {
      if (child.name === '$index' || child.name === '$value') continue;
      if (child.name.startsWith('@')) {
        out.push({ value: `/${steps.join('/')}/${child.name}`, label: [...steps, child.name].join(' › ') });
        continue;
      }

      if (steps.length >= MAX_STEPS) continue;
      const path = [...steps, child.name];
      out.push({ value: `/${path.join('/')}`, label: path.join(' › ') });
      if (child.type === 'object' || child.type === 'list') visit(child, path);
    }
  };
  visit(sourceTree.root, [rootName]);
  return out;
}

/** Caminho restrito → texto legível (ex.: "/DPS/infDPS/@versao" → "DPS › infDPS › @versao"; "*" = qualquer elemento). */
export function pathLabel(path) {
  const parts = String(path ?? '').trim().replace(/^\//, '').split('/').filter(Boolean);
  return parts.map((p, i) => (p === '*' ? (i === 0 ? '(raiz)' : '(qualquer)') : p === '#namespace' ? 'namespace' : p)).join(' › ');
}

/** Primeira condição de uma versão nova: o atributo versao da raiz, se o XSD de origem tiver. */
export function defaultCondition(sourceTree, label) {
  const versao = tagOptions(sourceTree).find((o) => /^\/[^/]+\/@versao$/i.test(o.value));
  return { path: versao?.value ?? DEFAULT_PATH, values: String(label ?? '').trim(), match: MATCH_VALUE };
}

/** Os campos de versão do editor, copiados (a versão guardada não muda com a edição da ativa). */
export function captureEditor(state) {
  return Object.fromEntries(VARIANT_FIELDS.map((key) => [key, state[key]]));
}

/** Cópia independente de uma versão (clonar = DE-PARA igual, editável sem afetar a original). */
export function cloneEditor(editor) {
  const { history: _history, ...rest } = editor;
  return { ...structuredClone(rest), testResult: null, testError: null, qualityResult: null, qualityStale: false, baseline: null };
}

/** Liga as versões de layout: a edição atual vira a principal. */
export function enableLayouts(label, target, sourceTree = null) {
  return { require: false, active: 0, variants: [variant(label, target, null, sourceTree)] };
}

const variant = (label, target, editor, sourceTree) => ({
  label: label.trim(),
  target: (target ?? '').trim(),
  conditions: [defaultCondition(sourceTree, label)],
  editor,
});

/** Nova versão de layout copiada da ativa (o editor da ativa já capturado em `editor`), no fim da lista. */
export function addVariant(layouts, label, target, editor) {
  return { ...layouts, variants: [...layouts.variants, variant(label, target, cloneEditor(editor), editor?.sourceTree)] };
}

export function moveVariant(layouts, index, delta) {
  const to = index + delta;
  if (to < 0 || to >= layouts.variants.length) return layouts;
  const variants = [...layouts.variants];
  [variants[index], variants[to]] = [variants[to], variants[index]];
  const active = layouts.active === index ? to : layouts.active === to ? index : layouts.active;
  return { ...layouts, variants, active };
}

/** Remove uma versão que não é a ativa. */
export function removeVariant(layouts, index) {
  if (index === layouts.active || layouts.variants.length <= 1) return layouts;
  const variants = layouts.variants.filter((_, i) => i !== index);
  return { ...layouts, variants, active: layouts.active > index ? layouts.active - 1 : layouts.active };
}

/** Valores aceitos digitados ("1.01, 1.02") → lista. */
export const splitValues = (text) => String(text ?? '').split(/[,;]/).map((v) => v.trim()).filter(Boolean);

/** Mesma sintaxe restrita do serviço (LayoutPath): /passo/passo[/@atributo|/#namespace]. */
export function pathProblem(path) {
  const text = String(path ?? '').trim();
  if (!text.startsWith('/')) return 'comece pela raiz, ex.: /*/@versao';
  const parts = text.slice(1).split('/');
  const name = /^[\p{L}_][\p{L}\p{N}._-]{0,127}$/u;
  let steps = 0;
  for (let i = 0; i < parts.length; i++) {
    const part = parts[i];
    const last = i === parts.length - 1;
    if (!part) return 'passo vazio (não use // nem / no fim)';
    if (part.startsWith('@') || part === '#namespace') {
      if (!last || steps === 0) return 'atributo (@nome) ou #namespace só no último passo, depois de um elemento';
      if (part.startsWith('@') && !name.test(part.slice(1))) return `nome de atributo inválido "${part}"`;
      continue;
    }

    if (part !== '*' && !name.test(part)) return `passo inválido "${part}": use o nome local do elemento (sem prefixo) ou *`;
    steps++;
  }

  return steps >= 1 && steps <= 8 ? null : 'de 1 a 8 elementos no caminho';
}

/** Problemas das versões de layout antes de publicar (o serviço confere de novo). */
export function validateLayouts(layouts) {
  if (!layouts) return [];
  const problems = [];
  const labels = new Set();
  if (layouts.variants.length > MAX_LAYOUTS) problems.push(`No máximo ${MAX_LAYOUTS} versões de layout por template.`);
  for (const v of layouts.variants) {
    const name = v.label || '(sem rótulo)';
    if (!LABEL.test(v.label)) problems.push(`Versão de layout "${name}": rótulo de 1 a 32 caracteres entre letras, dígitos e . _ -`);
    else if (labels.has(v.label)) problems.push(`Versão de layout "${v.label}" repetida.`);
    labels.add(v.label);
    if (v.target && !LABEL.test(v.target)) problems.push(`Versão de layout "${name}": versão de destino de 1 a 32 caracteres entre letras, dígitos e . _ -`);
    const conditions = v.conditions ?? [];
    const paths = new Set();
    for (const c of conditions) {
      const problem = pathProblem(c.path);
      const where = `Versão de layout "${name}", tag ${pathLabel(c.path) || '(vazia)'}`;
      if (problem) problems.push(`${where}: ${problem}.`);
      if (matchOf(c) === MATCH_PRESENT) {
        if (/\/#namespace$/.test(c.path.trim())) problems.push(`${where}: namespace sempre existe; compare o valor dele.`);
      } else if (splitValues(c.values).length === 0) {
        problems.push(`${where}: informe ao menos um valor aceito (ou use "existe").`);
      }
      if (paths.has(c.path.trim())) problems.push(`Versão de layout "${name}": o caminho "${c.path}" aparece duas vezes (junte os valores numa condição).`);
      paths.add(c.path.trim());
    }

    // Duas versões podem aceitar o mesmo XML (ex.: notas técnicas com o mesmo versao): a ordem decide.
    if (conditions.length === 0 && layouts.variants.length > 1) {
      problems.push(`Versão de layout "${name}": informe como identificá-la no XML (com várias versões, toda versão precisa de condição).`);
    }
  }

  if (layouts.require && (layouts.variants[0]?.conditions ?? []).length === 0) {
    problems.push('"Exigir identificação" precisa de condições de identificação.');
  }
  return problems;
}

/** Identidade da versão na forma da API (LayoutDefinition). */
export function layoutForApi(v) {
  return {
    sourceLayout: v.label,
    targetLayout: v.target || null,
    conditions: (v.conditions ?? []).map((c) => (matchOf(c) === MATCH_PRESENT
      ? { path: c.path.trim(), values: [], match: 'present' }
      : { path: c.path.trim(), values: splitValues(c.values) })),
  };
}

/** Versões de layout de uma versão aberta da API (editores carregados à parte). */
export function layoutsFromVersion(version) {
  if (!version?.layout) return null;
  const meta = (layout) => ({
    label: layout.sourceLayout,
    target: layout.targetLayout ?? '',
    conditions: (layout.conditions ?? []).map((c) => ({ path: c.path, values: (c.values ?? []).join(', '), match: matchOf(c) })),
    editor: null,
  });
  return {
    require: Boolean(version.requireLayoutIdentification),
    active: 0,
    variants: [meta(version.layout), ...(version.alternateLayouts ?? []).map((a) => meta(a.layout))],
  };
}

/** Cenários de uma versão de layout (cenário sem rótulo = a principal). */
export function scenariosOf(scenarios, label, principalLabel) {
  return (scenarios ?? []).filter((s) => (s.layout ?? principalLabel) === label);
}

/**
 * Corpo de PUT /v1/templates/{nome} com as versões de layout: o corpo da principal (buildPublication)
 * mais `layout`, `alternateLayouts`, `requireLayoutIdentification`, e os cenários de todas as versões
 * marcados com a versão de cada um. `bodies[i]` é o corpo de buildPublication da versão i.
 */
export function layoutPublicationBody(layouts, bodies) {
  const [principal, ...others] = bodies;
  const labelled = (body, v) => body.scenarios.map((s) => ({ ...s, name: `${s.name} (${v.label})`, layout: v.label }));
  return {
    ...principal,
    layout: layoutForApi(layouts.variants[0]),
    alternateLayouts: others.map((body, i) => ({
      schema: body.schema,
      sourceSchema: body.sourceSchema,
      mapping: body.mapping,
      lookupTables: body.lookupTables,
      layout: layoutForApi(layouts.variants[i + 1]),
    })),
    requireLayoutIdentification: Boolean(layouts.require),
    scenarios: bodies.flatMap((body, i) => labelled(body, layouts.variants[i])),
  };
}

/** Campos de uma versão guardada que não vão para o navegador: desfazer e resultados (refeitos ao testar). */
const NOT_STORED = new Set(['history', 'testResult', 'testError', 'qualityResult', 'qualityError', 'qualityStale', 'pickers']);

/** Forma guardada no navegador: sem histórico de desfazer nem resultados de teste (só valem na sessão). */
export function storedLayouts(layouts) {
  if (!layouts) return null;
  return {
    ...layouts,
    variants: layouts.variants.map((v) => ({ ...v, editor: v.editor ? Object.fromEntries(Object.entries(v.editor).filter(([k]) => !NOT_STORED.has(k))) : null })),
  };
}

/** Forma guardada válida (para restaurar o rascunho)? */
export function validStoredLayouts(layouts) {
  const isObject = (x) => x !== null && typeof x === 'object' && !Array.isArray(x);
  return isObject(layouts) && Array.isArray(layouts.variants) && layouts.variants.length >= 1
    && Number.isInteger(layouts.active) && layouts.active >= 0 && layouts.active < layouts.variants.length
    && layouts.variants.every((v) => isObject(v) && typeof v.label === 'string' && Array.isArray(v.conditions)
      && v.conditions.every((c) => isObject(c) && typeof c.path === 'string' && typeof c.values === 'string')
      && (v.editor === null || isObject(v.editor)));
}
