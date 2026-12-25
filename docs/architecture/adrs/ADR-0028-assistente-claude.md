# ADR-0028: Assistente de mapeamento com o Claude (chave do usuário, propostas validadas)

- **Status**: aceito
- **Data**: 2026-11-27
- **Fase**: 23 (extensão pedida pelo usuário)

## Contexto

O usuário pediu "uma integração com o Claude em que eu só entre com minhas credenciais e
ele me ajude a montar o DE-PARA, já com o contexto do projeto e do XSD que estou editando".
Num XSD de destino grande (ex.: DPS com centenas de campos), o gargalo do autor é descobrir
a origem e a regra de cada obrigatório pendente.

Restrição: aplicações de terceiros não podem usar o login ou a assinatura do claude.ai. A
credencial possível é uma **chave da API da Anthropic** (cobrança por uso, na conta de quem
a cria). É também a primeira chamada de rede de saída do produto.

O conselho de design (5 conselheiros, 2026-11-27) concordou em quase tudo; as divergências
estão anotadas abaixo.

## Decisão

1. **Proxy no servidor, chave do usuário por pedido.** O editor manda a chave no cabeçalho
   `X-Anthropic-Api-Key` a cada `POST /v1/design/assistant`. O serviço usa a chave só naquela
   chamada, não a grava nem a loga, e nunca a devolve em mensagem de erro. No navegador ela
   fica em `sessionStorage` (só a aba), nunca na edição guardada. Rejeitado: o navegador
   chamar a Anthropic direto (abriria a CSP e não teria as ferramentas de servidor). Fica
   para depois, com novo ADR: chave da organização como segredo de deploy, com cota (o
   Contrarian preferia começar por ela).
2. **Fronteira.** Porta `IAssistantModel` em `Application/Assistant`. Adaptador
   `Tradux.Infrastructure.Anthropic` com o SDK oficial `Anthropic` (NuGet), modelo
   `claude-opus-5-5`, pensamento adaptativo, esforço `high`, cache de prompt nos blocos de
   sistema e nas ferramentas, e reserva automática do servidor para recusas
   (`server-side-fallback`). Domain, Engine e Application continuam sem rede (testes de
   arquitetura). O servidor pode desligar com `Assistant:Enabled=false` (devolve 503).
3. **Só propostas, validadas no servidor.** Ferramentas do modelo:
   - `propose_mapping` (campo simples);
   - `propose_repetition` (bloco repetível ligado a uma lista);
   - `withdraw_proposal`;
   - `test_draft`.

   Antes de aceitar uma proposta, o servidor confere que:
   - o destino existe e é mapeável (assinatura de quem chama nunca);
   - cada campo de origem existe no escopo (raiz, ou item da lista ligada ao bloco
     repetível; `scope: root` para a raiz);
   - os operadores estão no catálogo, com a aridade certa;
   - a regra compila, com as tabelas de referência vigentes.

   Proposta recusada volta ao modelo como erro de ferramenta, com o motivo, e aparece para
   o autor na lista de recusas (nada é filtrado em silêncio). Nenhuma ferramenta grava,
   publica ou lê dados de outra organização. O autor revisa a lista no painel e aplica as
   que marcar; a aplicação entra no desfazer.
4. **Dados enviados à Anthropic.**
   - Sempre vão: a estrutura dos dois XSDs (caminho, tipo e cardinalidade), o mapeamento
     atual, o catálogo de operadores e nome e colunas das tabelas de referência.
   - Nunca vão: as linhas das tabelas.
   - XML de exemplo e esperado só com **opt-in por pedido**, num checkbox que diz que
     eles contêm CPF/CNPJ, nomes e valores. Sem esse XML, as propostas são validadas e
     compiladas, mas não testadas com dados.

   Conteúdo do autor (XSD, XML, pedido livre) entra delimitado em `<dados_*>`, e o prompt
   de sistema manda ignorar instruções dentro desses blocos.
5. **Limites.**
   - até 10 chamadas ao modelo por pedido (marca `truncated` quando estoura);
   - até 60 pendentes por pedido;
   - pedido livre de até 4.000 caracteres;
   - regra de até 300 nós;
   - árvores no contexto com até 3.000 linhas cada;
   - saída de ferramenta com até 12.000 caracteres;
   - timeout de 5 min no cliente HTTP.

   O resultado mostra os tokens usados, porque a chave é do usuário.
6. **Autorização e auditoria.**
   - Nova permissão `assistant.use`. O papel `editor` e o `admin` a têm; o `runtime` não.
   - Toda execução gera o evento `assistant.run`, que registra o modo, a quantidade de
     propostas e recusas, a quantidade de chamadas e se o XML foi enviado. Nunca registra
     o conteúdo.
   - O `test_draft` audita como os outros testes de rascunho.
7. **Interface** (Q4). Divergência: dois conselheiros queriam só ações contextuais. A
   decisão segue a maioria: o foco é a ação "Mapear obrigatórios pendentes", e um chat
   persistente ficou para depois. O que existe:
   - "Sugerir com o Claude" no campo selecionado, no painel Regra;
   - pedido livre opcional no painel lateral "Assistente";
   - na resposta, o resumo do modelo, a lista de propostas com caixas de seleção, as
     recusas e uma linha de teste quando houve XML.

## Consequências

- Dependência externa nova (SDK `Anthropic` 13.x). Como o repositório é público, não há
  chave nem segredo versionado.
- O custo é do usuário e sai da conta dele na Anthropic. Isso aparece na tela de chave e
  no uso mostrado em cada resposta.
- Não há como garantir que o modelo acerte. Mesmo assim, ele não consegue introduzir
  caminho inexistente nem regra que não compila. A decisão final continua humana, e a
  publicação continua passando pelos gates.
- Próximos passos possíveis:
  - chave da organização com cota;
  - "explicar por que o teste falhou";
  - assistente no relatório de mudança de XSD (ADR-0017);
  - histórico de conversa.
