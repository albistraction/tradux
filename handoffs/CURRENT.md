# Handoff atual

## Estado

Fase 24 continua. Depois das versões de layout (ADR-0030, handoff em
`handoffs/archive/2026-12-03-fase24-layouts.md`), três pedidos do usuário em 2026-12-03.
Fases 23 e 24 **commitadas** em 2026-12-25, a pedido do usuário.

### 1. Template como artefato — ADR-0031 (feito e testado)

- `Tradux:Mode`:
  - `Authoring` (padrão): todas as rotas;
  - `Runtime`: só listar, converter e ler versões (`Program.cs`,
    `MapTraduxServiceEndpoints(authoring:)`).
- `Tradux:Seed:Manifest`:
  - `templates.json` com pacote → organização;
  - carregado por `TemplateSeedHostedService` (`src/Tradux.Api/TemplateSeeding.cs`) e
    `TemplateSeedService` (`src/Tradux.Application/Seeding/`), pelos gates;
  - idempotente por hash: inalterado, reativa ou publica;
  - `/health/ready` só fica pronto depois da carga.
- Dono único:
  - coleção `templateOwners` (`MongoTemplateOwnershipStore`);
  - template `seed` recusa publicar, rollback e import com 409 `TEMPLATE_MANAGED_BY_SEED`;
  - `"assumir": true` toma um template da API;
  - `PUT /v1/templates/{t}/owner`.
- `GET /v1/templates/{t}/versions/{v}/package` exporta o pacote. No editor, o botão "Exportar"
  fica nas Versões, com aviso e sem "Reativar" quando o dono é `seed`.
- Deploy: `deploy/docker-compose.runtime.yml` + `deploy/templates/templates.json`.
- Testes:
  - `TemplateSeedTests` (7);
  - `TemplateArtifactGateTests` (integração, 3);
  - `SourceValidationOptOutTests` (2).

### 2. Validação do XSD de origem como parâmetro (feito e testado)

`?validateSource=false` em `/convert` e `…/transform`. O padrão valida. O XML gerado é sempre
validado pelo destino. Os gates sempre validam a origem. Registrado em `DECISIONS.md`.

### 3. Parâmetros no corpo + códigos de erro (EM ANDAMENTO)

Pedido:

- "tira os parametros da url e coloca no corpo do rest, uma array chamada parametros que tem obj
  chave valor";
- obrigatório recusa com mensagem explícita;
- código de erro em todo erro de tela.

Feito:

- `RequestParameterUsage.Required` + `CompiledTemplate.RequiredParameters`;
- recusa `REQUIRED_PARAMETER_MISSING` na geração e no teste do editor;
- `RequestParameters.FromList` e `Contracts.RequestParameter(Chave, Valor)`;
- códigos `PARAMETER_*` (`CodedArgumentException`);
- no editor, o select "Se não vier" do param.

Falta:

- convert com corpo JSON `{ xml, parametros }`, mantendo o XML puro sem parâmetros; `/xml` e
  `/transform`; remover `?param.` (`TemplateRequests.QueryParameters`, `DesignEndpoints`);
- checkbox "Obrigatório" no editor;
- `code` no ProblemDetails;
- códigos em todas as mensagens do editor;
- catálogo `docs/api/ERROR_CODES.md` com teste que confere os códigos usados.

## Observações

- A API local do usuário (:5220) trava `bin/`: build e teste com `--artifacts-path artifacts/build`
  (dentro do repo; uma pasta fora quebra `RepositoryPaths`).
- O e2e completo passa de 10 min na máquina. Rode por partes (`E2E_ONLY=C`).
- Itaborai, na aba do Chrome: ajustes feitos (ChaveSeguranca, infSde removido, IE vazia), ainda
  não publicados.
