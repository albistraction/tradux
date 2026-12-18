<!-- Contrato: mudou rota, variável de configuração, projeto da solução ou limite do núcleo? Atualize este README e docs/ no mesmo commit. -->

<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/tradux-wordmark-reverse.svg" />
  <img src="docs/assets/tradux-wordmark.svg" alt="Tradux" width="280" />
</picture>

# Tradux

Tradutor de XML por DE-PARA. O autor desenha o mapeamento de um XSD de origem para um XSD de destino num editor visual, o serviço versiona, e qualquer sistema converte o seu XML com uma única chamada HTTP.

**Microsserviço multiempresa** · Núcleo em [C# / .NET 10](https://dotnet.microsoft.com) · API em [ASP.NET Core](https://learn.microsoft.com/aspnet/core) · Snapshots em [MongoDB](https://www.mongodb.com)

[![.NET](https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET_Core-10-512bd4?logo=dotnet&logoColor=white)](https://learn.microsoft.com/aspnet/core)
[![MongoDB](https://img.shields.io/badge/MongoDB-replica_set-47a248?logo=mongodb&logoColor=white)](docs/operations/MONGODB_E_CACHE.md)
[![Docker](https://img.shields.io/badge/Docker-compose-2496ed?logo=docker&logoColor=white)](deploy/docker-compose.yml)

[![XSD](https://img.shields.io/badge/Contrato-XSD_→_XSD-5a6b4d)](docs/architecture/adrs/ADR-0015-contrato-origem-xsd-entrada-xml.md)
[![OpenTelemetry](https://img.shields.io/badge/Observabilidade-OpenTelemetry-425cc7?logo=opentelemetry&logoColor=white)](docs/operations/README.md)
[![Testes](https://img.shields.io/badge/dotnet_test-713%2F713-2ea043)](docs/PROJECT_STATE.md#último-resultado-de-testes)

**[Arquitetura](docs/architecture/CONTAINERS.md)** · **[API](docs/api/README.md)** · **[Decisões](docs/DECISIONS.md)** · **[Roadmap](docs/ROADMAP.md)** · **[Runbooks](docs/runbooks/README.md)**

</div>

---

## Visão geral

Integrar com um layout XML de terceiros quase sempre vira código de conversão escrito à mão, espalhado por cada sistema que precisa falar aquele formato. O Tradux tira essa conversão do código: o DE-PARA vira um artefato versionado, testado antes de publicar e executado por um serviço sem estado.

O fluxo é sempre o mesmo:

1. O autor escolhe o **XSD de origem** (o XML que o seu sistema já produz) e o **XSD de destino** (o layout exigido).
2. No editor, liga campo a campo, com regras tipadas, coleções e tabelas de referência.
3. Os testes estruturais e os cenários funcionais rodam; só publica o que passa.
4. O integrador chama `POST /v1/templates/{nome}/convert` com o XML de origem e recebe o XML de destino, validado contra o XSD.

O que o torna diferente:

- **O XSD é a fonte da verdade.** A geração parte do modelo compilado do schema, nunca de template de string. Cardinalidade, `nillable`, `choice`, `all`, atributos e namespaces vêm do XSD, e o XML gerado é validado antes de sair.
- **Nada é publicado com teste falhando.** Cada template ganha uma suíte estrutural determinística (obrigatórios, opcionais, limites, enumerações, cada ramo de `choice`) e ao menos um cenário funcional com XML esperado. A comparação é semântica, não de texto.
- **Versões imutáveis e rollback na hora.** Cada publicação é um snapshot. Publicar ou voltar uma versão vale imediatamente na instância que atendeu e nas demais pelo Change Stream do MongoDB.
- **Várias versões de layout no mesmo template.** Um template aceita, por exemplo, as versões 1.01 e 1.04 de um layout, cada uma com XSDs e DE-PARA próprios. A versão é identificada no próprio XML por condições de caminho, sem XPath arbitrário, e uma versão declarada desconhecida nunca cai em fallback ([ADR-0030](docs/architecture/adrs/ADR-0030-versoes-de-layout.md)).
- **Mudou o XSD de destino? Nada some em silêncio.** A nova versão gera um relatório de mudanças e um remapeamento guiado: remapear, mapear, revisar ou só informar ([ADR-0017](docs/architecture/adrs/ADR-0017-mudancas-xsd-destino-remapeamento.md)).
- **Regras sem código arbitrário.** Os operadores (comparação, texto, números, datas, coleções, `ifElse`, `lookup`…) vêm de um catálogo tipado e extensível. Conversões são sempre em cultura invariante.
- **Template como artefato de deploy.** O pacote `.traduxpkg` vai para o repositório de deploy e é carregado no startup pelos mesmos gates da publicação. Em produção o serviço roda em modo `Runtime`, que só converte ([ADR-0031](docs/architecture/adrs/ADR-0031-template-como-artefato.md)).
- **Caminho quente sem banco.** Com o cache aquecido, a conversão não consulta o MongoDB. O runtime não guarda estado e escala horizontalmente.

## Começando

### Com Docker

```bash
cp deploy/.env.example deploy/.env      # preencha TRADUX_ADMIN_SECRET_SHA256
docker compose -f deploy/docker-compose.yml --env-file deploy/.env up --build
```

Sobe um MongoDB em replica set, a API em `http://localhost:8080` e o editor em `http://localhost:8081`.

Para produção em modo `Runtime`, com os pacotes de `deploy/templates/` carregados pelo manifesto:

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.runtime.yml --env-file deploy/.env up --build
```

### Sem Docker

Requer o .NET SDK fixado em [`global.json`](global.json) (10.0.400), um MongoDB em replica set e, para os testes do editor, Node.js 20+.

```bash
dotnet run --project src/Tradux.Api --launch-profile http   # API em http://localhost:5220
dotnet run --project src/Tradux.Web --launch-profile http   # editor em http://localhost:5230
```

Toda rota `/v1` exige credencial (`Authorization: ApiKey …`). Em `Development`, a credencial de exemplo é `tradux_dev-admin-org-a`.

### Converter um XML

```http
POST /v1/templates/dps-municipio/convert
Authorization: ApiKey tradux_…
Content-Type: application/xml

<?xml version="1.0" encoding="UTF-8"?><NotaErp …>…</NotaErp>
```

| Resposta | Significado |
| -------- | ----------- |
| `200`    | XML de destino (`application/xml`), com `X-Template-Version`, `X-Correlation-Id` e, havendo versões de layout, `X-Source-Layout` / `X-Target-Layout` |
| `422`    | XML fora do XSD de origem ou regra que falhou; JSON com `diagnostics` |
| `404`    | template sem versão ativa |
| `413`    | corpo acima de `Tradux:Generation:MaxRequestBytes` (padrão 1 MiB) |

Parâmetros de query: `version`, `versions` (fallback, ex. `3,2`), `layout`, `correlationId`, `format=json` e `param.<nome>=<valor>`. A referência completa está em [`docs/api/README.md`](docs/api/README.md).

### Validar

```bash
dotnet build                                   # 0 avisos
dotnet test                                    # todas as suítes, inclusive integração com mongod real
node tests/Tradux.Web.Tests/e2e/golden-path.mjs   # gate do editor no navegador (Chrome/Edge headless)
```

> A primeira execução dos testes de integração baixa o MongoDB pelo `EphemeralMongo` e precisa de internet uma vez. Uma falha em `Tradux.ArchitectureTests` é bloqueio, não aviso.

## Componentes

| Projeto                              | Responsabilidade                                                                 |
| ------------------------------------ | -------------------------------------------------------------------------------- |
| `Tradux.Domain`                      | modelo de domínio: mapeamento, camadas, versões de layout, tabelas de referência |
| `Tradux.Xsd`                         | importação segura e compilação do XSD na árvore interna tipada                   |
| `Tradux.Engine`                      | compilação do template, motor de regras, geração e validação determinística      |
| `Tradux.Application`                 | casos de uso: conversão, publicação, gates de qualidade, pacotes, seed           |
| `Tradux.Contracts`                   | contratos HTTP de entrada e saída                                                |
| `Tradux.Api`                         | ASP.NET Core minimal API: só transporte ⇄ contrato, delega a `Application`       |
| `Tradux.Web`                         | editor visual de DE-PARA                                                         |
| `Tradux.Infrastructure.MongoDb`      | snapshots, cache, Change Stream e auditoria                                      |
| `Tradux.Infrastructure.Anthropic`    | assistente opcional do editor, com a chave do próprio usuário ([ADR-0028](docs/architecture/adrs/ADR-0028-assistente-claude.md)) |
| `Tradux.Knowledge`                   | base documental indexável (RAG) com fonte e versão                               |

## Princípios

- **O núcleo gera e valida XML, e só isso.** Domínio e motor não fazem chamada a prefeitura ou fornecedor, não autenticam em terceiros, não orquestram emissão nem consultam lote, não assinam, não criptografam e não guardam certificado. Quem chama o serviço pós-processa o XML ([ADR-0025](docs/architecture/adrs/ADR-0025-produto-so-microsservico.md)).
- **Contratos explícitos, nunca convenção implícita.** Escopo raiz, objeto como item de coleção e afins são declarados no contrato ([ADR-0020](docs/architecture/adrs/ADR-0020-contratos-explicitos.md)).
- **Clean Architecture verificada por teste.** `Tradux.Domain` e `Tradux.Engine` não dependem de ASP.NET Core, MongoDB, rede ou UI; os testes de arquitetura falham se isso mudar.
- **Isolamento por organização em toda leitura.** A organização vem da credencial e filtra cada query; a autorização é por ação (`template.read`, `template.use`, `template.publish`…), sem atalho de administrador. Credencial de runtime tem no máximo `template.use`.
- **Importação de XSD e pacote sempre blindada.** Bloqueia referência a schema fora do pacote, path traversal, XXE e excesso de quantidade ou tamanho.
- **Logs sem payload.** Logs e métricas normais nunca levam o XML de entrada ou de saída. A captura diagnóstica é opt-in, mascarada, criptografada, de retenção curta e auditada.

## Arquitetura

```mermaid
flowchart LR
  ERP[Sistema integrador] -- "XML de origem<br/>POST /v1/templates/{nome}/convert" --> API[Tradux.Api]
  API -- XML de destino --> ERP
  ED[Editor Tradux.Web] -- desenho, teste e publicação --> API
  API --> APP[Application]
  APP --> ENG[Engine + Xsd]
  APP --> CACHE[(Cache em memória)]
  APP -. snapshots, auditoria .-> MDB[(MongoDB)]
  MDB -. Change Stream .-> CACHE
  PKG[Pacotes .traduxpkg] -. seed no startup .-> APP
```

### Conversão

O XML de entrada é validado contra o XSD de origem do template, a versão de layout é identificada, e o template compilado gera o documento de destino a partir do modelo do XSD. O resultado é validado contra o XSD de destino antes de sair. Com o cache aquecido, nada disso toca o banco.

### Publicação

Um rascunho só vira versão depois de compilar sem erro e passar pela suíte estrutural e pelos cenários funcionais. A versão é um snapshot imutável; publicar e fazer rollback atualizam o cache da instância na hora e das outras pelo Change Stream.

### Modos de execução

`Tradux:Mode=Authoring` (padrão) expõe editor, publicação e conversão. `Tradux:Mode=Runtime` só converte. `Tradux:Seed:Manifest` carrega os pacotes no startup; um template carregado por seed tem dono único e recusa publicação ou rollback pela API com `TEMPLATE_MANAGED_BY_SEED`.

Os diagramas C4 estão em [`docs/architecture/`](docs/architecture/SYSTEM_CONTEXT.md).

## Deploy

| Serviço | Imagem                   | Porta | Papel                                   |
| ------- | ------------------------ | ----- | --------------------------------------- |
| mongo   | MongoDB (replica set)    | —     | snapshots, auditoria, Change Stream     |
| api     | `deploy/Dockerfile.api`  | 8080  | conversão, publicação, administração    |
| editor  | `deploy/Dockerfile.web`  | 8081  | editor visual (só em `Authoring`)       |

| Variável | Para quê |
| --- | --- |
| `TRADUX_ADMIN_SECRET_SHA256` | hash SHA-256 do segredo da credencial administrativa inicial (o segredo começa com `tradux_`) |
| `TRADUX_ORGANIZATION` | organização da credencial inicial |
| `API_PUBLIC_URL`, `EDITOR_ORIGIN` | endereços vistos pelo navegador (CORS e configuração do editor) |
| `Tradux:Mode` | `Authoring` ou `Runtime` |
| `Tradux:Seed:Manifest` | manifesto dos pacotes carregados no startup |
| `Tradux:Generation:MaxRequestBytes`, `Tradux:Design:MaxRequestBytes` | limites de corpo da conversão e do desenho |

Instalação, credenciais, promoção por pacote, rollback e incidentes estão em [`docs/runbooks/`](docs/runbooks/README.md). Os números de carga (200 e 2.000 conversões por minuto) estão em [`docs/operations/PERFORMANCE.md`](docs/operations/PERFORMANCE.md).

## Estrutura do projeto

| Pasta       | Conteúdo                                                                         |
| ----------- | -------------------------------------------------------------------------------- |
| `src/`      | projetos da solução `Tradux.slnx`                                                |
| `tests/`    | testes por projeto, integração com `mongod` real, arquitetura e `node --test` do editor |
| `deploy/`   | Dockerfiles, compose de desenvolvimento e de runtime, pacotes de template        |
| `docs/`     | estado do projeto, roadmap, ADRs, API, operação, runbooks e base do RAG          |
| `handoffs/` | passagem de contexto entre sessões de trabalho                                   |

## Limites

- **Sem integração com prefeitura ou fornecedor.** O Tradux entrega o XML; envio, assinatura, consulta de lote e certificados ficam com quem chama.
- **O fallback é local.** Ele escolhe uma versão do template que gera e valida aqui; não descobre o que um endpoint remoto aceita.
- **Sem SDK.** A única forma de integrar é a API HTTP. Não há DLL, conversor C# gerado nem alvo `netstandard2.0`.
- **MongoDB em replica set.** O Change Stream, usado para propagar publicações entre instâncias, exige replica set mesmo com um nó só.

## Contribuindo

Comece pelo [`CLAUDE.md`](CLAUDE.md), que reúne as regras permanentes e os comandos, e pelo [`docs/PROJECT_STATE.md`](docs/PROJECT_STATE.md), a fonte de verdade operacional. Decisão estável vira [ADR](docs/architecture/adrs/) e entrada em [`docs/DECISIONS.md`](docs/DECISIONS.md); uma fase só fecha quando cumpre o gate escrito no [`docs/ROADMAP.md`](docs/ROADMAP.md). Rode `dotnet build` e `dotnet test` antes de abrir uma mudança.

## Licença

Todos os direitos reservados.
