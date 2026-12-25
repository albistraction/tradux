# ADR-0031: Template como artefato — modos Runtime/Authoring, carga pelo manifesto e dono único

- **Status**: aceito
- **Data**: 2026-12-03
- **Fase**: 24 (pedido do usuário; desenho pelo conselho de 5 conselheiros, com revisão cruzada)
- **Complementa**: ADR-0025 (produto só microssserviço) e ADR-0013 (pacote portátil)

## Contexto

O produto existe para facilitar o DE-PARA de XML e versioná-lo. Quem cuida da infraestrutura
perguntou:

- por que o editor fica acoplado ao back-end;
- como fazer o *preload* de templates num deploy, sem uma interface só para isso e sem copiar
  arquivo à mão no servidor.

Até aqui o template era um dado mutável dentro do MongoDB do serviço, publicado em runtime
pela API. Por isso não aparecia em nenhum lugar versionado e não havia como subir um ambiente
já com os templates.

O conselho concluiu:

- O editor já é outro processo. O acoplamento real é a fonte da verdade do template, não onde o
  editor roda.
- Duplicar o motor no editor (WASM ou CLI própria) criaria duas verdades: o template seria
  testado num motor e rodaria em outro.
- Os gates só são confiáveis se rodarem no mesmo binário. Uma "prova" carregada no pacote é
  falsificável sem assinatura, e assinatura está fora do escopo.

## Decisão

1. **O pacote portátil (`.traduxpkg`, ADR-0013) é o artefato de deploy de um template.** O autor
   cria e testa no editor, publica no ambiente de autoria e exporta o pacote da versão (botão
   "Exportar" nas versões, ou `GET /v1/templates/{nome}/versions/{v}/package`). O pacote leva:
   - os XSDs;
   - o mapeamento;
   - as versões de layout;
   - as tabelas de referência fixadas;
   - os cenários.

   Nunca leva segredos (regra de segurança existente).

2. **Uma imagem, dois modos** (`Tradux:Mode`):
   - **`Authoring`** (padrão, comportamento anterior): editor, rotas de desenho, publicação,
     rollback, pacotes, camadas, tabelas de referência e conversão.
   - **`Runtime`**: só listar, converter (`/convert`, `…/xml`, `…/transform`) e consultar
     versões. Nenhuma rota muda template. Modo desconhecido faz o serviço falhar ao subir.

3. **Carga declarativa no startup.** Com `Tradux:Seed:Manifest` apontando para um `templates.json`
   (volume, ConfigMap, ou pasta baixada de um bucket por um initContainer):

   ```json
   { "templates": [ { "pacote": "itaborai.traduxpkg", "organizacao": "org-a" } ] }
   ```

   - **Campos opcionais:**
     - `template` (outro nome neste ambiente);
     - `operacao`;
     - `assumir` (ver item 4).
   - **Onde ficam os pacotes:** na pasta do manifesto ou abaixo dela. Caminho para fora dela,
     arquivo ausente ou acima do limite de pacote fazem a carga falhar com
     `SEED_PACKAGE_NOT_FOUND`.
   - **Para cada pacote:**
     - se o conteúdo (hash) já é a versão ativa, nada muda;
     - se é uma versão antiga, ela volta a ser a ativa (rollback por GitOps = reverter o manifesto);
     - senão, o pacote é importado pelos **mesmos gates** da publicação.
   - **Idempotência:** reiniciar não cria versão. Duas réplicas subindo juntas publicam uma vez,
     porque a gravação é condicionada à versão ativa: a segunda perde a corrida e encontra o hash
     já publicado.
   - **Prontidão:** `/health/ready` (verificação `templates`) só fica pronto depois da carga.
     Pacote reprovado deixa a instância *não pronta* para sempre, com o motivo no log. Ela nunca
     serve um conjunto de templates pela metade. MongoDB fora do ar faz a carga tentar de novo.
   - **Auditoria:** quem carrega é o ator de sistema `system:seed`, que aparece na auditoria
     como qualquer ator (`template.import`, `template.owner`, `template.rollback`).

4. **Dono único por template** (coleção `templateOwners`), que resolve as duas fontes da verdade:
   - **`seed`:** a verdade é o repositório de deploy. Publicar, importar ou reativar versão
     desse template por qualquer outro ator é recusado com `TEMPLATE_MANAGED_BY_SEED` (HTTP
     409). Sem isso, o próximo restart desfaria a mudança em silêncio.
   - **`api`:** padrão, e vale para todo template sem registro. A verdade é o serviço, e a carga
     nunca mexe nele. Se o manifesto traz um template que já existe publicado pela API, a carga
     falha com `SEED_TEMPLATE_OWNED_BY_API`, a menos que o item diga `"assumir": true`. Essa é
     uma ação explícita e auditada.
   - **Trocar o dono:** `PUT /v1/templates/{nome}/owner` com `{ "owner": "api" | "seed" }`, que
     exige `template.publish` e é auditado.
   - **No editor:** o dono aparece na versão aberta. Com dono `seed`, ele mostra o aviso e não
     oferece "Reativar".

5. **A organização vem do manifesto, mantido pela infra.** O pacote não decide em que
   organização entra: continua portátil. A regra de pacote com camadas só na mesma organização
   (ADR-0013 §5) continua valendo.

6. **O MongoDB continua obrigatório nos dois modos.** É onde ficam credenciais, permissões,
   auditoria, snapshots e a invalidação do cache entre réplicas por change stream (ADR-0005).
   Um runtime sem banco seria outro ADR.

## Fluxo

1. O autor cria e testa no editor (ambiente `Authoring`, que pode ser local com
   `docker compose`), publica lá e clica em "Exportar".
2. O pacote vai para o repositório de deploy, ao lado do manifesto. Um PR roda o serviço em
   `Runtime` com esse manifesto, o que reexecuta os gates.
3. A produção (`Runtime`) sobe já com os templates. O integrador chama `/convert`.
4. Para alterar, a pessoa edita, exporta de novo e troca o arquivo. Para voltar uma versão,
   basta reverter o commit.

Quem não quer Git continua publicando pela API (dono `api`), como antes.

## Alternativas rejeitadas

- **Editor com motor próprio (WASM ou CLI) gerando arquivo:** cria duas verdades e deriva de
  motor, e os gates ficariam fora do serviço.
- **Runtime sem MongoDB que só lê arquivos:** perde credenciais, auditoria, permissões e
  invalidação do cache. Os gates virariam "confiar em quem copiou o arquivo".
- **Pacote assinado com a prova dos testes:** exige gestão de chaves, que está fora do escopo.
  Reexecutar os gates na carga dá a mesma garantia.
- **Registro ou marketplace de pacotes e CLI como produto:** é visão comercial e não resolve a
  dor de agora.

## Consequências

- **Positivas:**
  - deploy reprodutível, sem passo manual e sem interface em produção;
  - versionamento do template no Git com revisão por PR;
  - rollback por GitOps;
  - a mesma imagem serve aos dois papéis.
- **Custos:**
  - criar por GitOps tem dois passos a mais (exportar e abrir PR);
  - o startup reexecuta os gates dos pacotes novos (o pacote já publicado só é reapontado);
  - mais uma coleção (`templateOwners`).
- **Limitações conhecidas:**
  - a carga não detecta XML fiscal real nos cenários do pacote: quem exporta usa cenários
    fictícios ou anonimizados;
  - a versão do motor não é carimbada no pacote. Os gates reexecutados na carga cobrem a
    deriva: se o motor novo gerar diferente, o cenário reprova e a instância não fica pronta.
