# Handoff atual

## Estado

**Fase 24 — versões de layout de um template, identificadas pelo XML (ADR-0030).** Pedida pelo
usuário em 2026-12-03, implementada na mesma data. **Não commitada**, assim como a Fase 23. O
handoff anterior (Fase 23) está em `handoffs/archive/2026-12-02-fase23.md`.

Pedido: o mesmo template aceita várias versões do layout. Exemplo: DPS 1.01 (NT007) e 1.04
(NT009). Cada versão tem XSD de origem, DE-PARA e XSD de destino próprios. O serviço identifica
a versão no XML por regra configurável, com uma ou várias tags, e tem fallback configurado no
template. Desenho pelo conselho, opção A, por 5 a 0.

Feito:

- **Domínio** (`src/Tradux.Domain/Layouts`):
  - `LayoutDefinition`: rótulo de origem, rótulo de destino e condições.
  - `LayoutCondition`: caminho e valores.
  - `LayoutPath`: sintaxe restrita `/passo/…[/@atributo|/#namespace]`, sem XPath.
- **Motor**: `src/Tradux.Engine/Layouts/LayoutIdentifier.cs` lê o XML em fluxo (sem DTD, sem
  resolver, com limite de nós). Devolve `Identified`, `Unknown` ou `Undeclared`.
- **Aplicação**:
  - `SnapshotContent.Layout`, `AlternateLayouts` e `RequireLayoutIdentification`;
  - `LayoutRules`;
  - compilação de todas as versões (`CompiledSnapshot.Layouts`);
  - escolha da versão em `XmlGenerationService`, com os códigos `LAYOUT_UNKNOWN`,
    `LAYOUT_NOT_IDENTIFIED` e `LAYOUT_NOT_FOUND`;
  - gates por versão, mais `LAYOUT_SCENARIO_MISMATCH`;
  - pins de tabela por versão;
  - camadas recusadas com `LAYOUT_LAYERS_UNSUPPORTED`.
- **Contratos/API**:
  - `sourceLayout`, `targetLayout` e `layoutIdentification` no resultado;
  - `?layout=`;
  - cabeçalhos `X-Source-Layout`, `X-Target-Layout` e `X-Layout-Identification`;
  - corpo do `PUT` com `layout`, `alternateLayouts` e `requireLayoutIdentification`.
- **MongoDB**: `layoutJson`, `alternateLayoutsJson` e `requireLayoutIdentification` no
  snapshot.
- **Editor**:
  - `js/model/layouts.js` (puro) e `js/ui/layoutsPanel.js`: painel "Layouts" e seletor
    "Layout X" no cabeçalho;
  - `app.js`: troca da versão em edição, nova versão a partir da atual, publicação de todas
    as versões e reabertura;
  - rascunho local em `localDraft.js`.
- **Testes**:
  - `LayoutIdentifierTests`: 16;
  - `LayoutVersionTests`: 22;
  - `Phase24GateTests` (MongoDB real): 3;
  - `layouts.test.mjs`: 8;
  - e2e `golden-path.mjs`, parte C: C1–C7. `E2E_ONLY=C` roda só a parte C.
- **Docs**: ADR-0030, `DECISIONS.md`, `ROADMAP.md` (Fase 24 e gate), `docs/api/README.md` e
  `CLAUDE.md`.

## Limitações conhecidas (no ADR-0030)

- Publicação por camadas não mantém versões de layout. Ela é recusada, para não apagá-las.
- XML sem versão declarada pode validar em mais de uma versão. Vence a primeira da ordem, com
  aviso `inferred`. "Exigir identificação" elimina esse risco.
- Correção comum a várias versões é feita em cada uma: as versões são cópias, sem herança.

## Próximo passo exato

Gate cumprido: revisão independente com os achados corrigidos, `dotnet test` 691/691 (mais 1 no
Engine), `node --test` 60/60, e2e GATE OK e conselho (ver o fim do ADR-0030).

1. O usuário decide o commit das Fases 23 e 24.
2. Reiniciar a API de dev para carregar as versões de layout.
3. Escolher a próxima fase entre as pendências do conselho (fim do ADR-0030). A primeira
   candidata são as versões de layout em camadas.
