# ADR-0027: Regras e dados que dispensam conversor C# escrito à mão

- **Status**: aceito
- **Data**: 2026-11-26
- **Fase**: 23 — lacunas para substituir conversores manuais + redesign do editor

## Contexto

O Tradux existe para que um integrador troque conversores XML→XML escritos à mão em C#
por um DE-PARA declarativo, versionado e testado (ADR-0025). Uma varredura de ~300
conversores reais de um ERP de referência (NFS-e de dezenas de provedores, CT-e, GNRE,
eSocial, CF-e, DC-e) mostrou que o catálogo de 26 operadores cobria preenchimento,
truncamento, formatação, `coalesce` e emissão condicional, mas **não** cobria o que mais
aparece depois disso:

| Padrão (arquivos com ocorrência, aprox.) | Exemplo típico |
|---|---|
| Aritmética e arredondamento (~150) | alíquota × 100 arredondada; líquido = serviços − descontos |
| Tabela de decisão com vários ramos e guardas (~107) | `switch (natureza)` com `if` dentro do `case` |
| Pertinência a lista de códigos (~85) | `tipo in (1,3,4,5,9)`; UF na lista do FCP |
| Agregação sobre itens (~110 contagem, ~60 any, somas, mín/máx) | quantidade de RPS; soma do valor das receitas |
| Primeiro/último/mais recente de uma lista (~119) | cabeçalho do lote lido do 1º RPS; evento mais recente |
| Máscaras e saneamento (~160) | só dígitos do CNPJ; tirar acentos; maiúsculas |
| Parâmetros de fora do XML (~92) | ambiente, parâmetros por município/filial |
| Tabelas de banco com vários atributos (~25) + tabelas fixas no código | IBGE → nome/UF/SIAFI; país → código BACEN (switch de 242 casos) |
| Datas em formato livre, "agora", fuso (~67 / ~28) | `dd/MM/yyyy HH:mm`; data de processamento |
| Junção/divisão/quebra de texto (~170) | e-mails unidos por `;`; item/subitem por `split` |
| Validação que interrompe a conversão (~39) | "emitente tipo 2 exige CNPJ" |
| Coleção com reserva (~12–20) | sem itens de detalhe, um item sintetizado do cabeçalho |

Tudo isso precisa ser expresso **sem** abrir execução de código do autor (seção 12/28 do
requisito) e **sem** quebrar o snapshot autocontido e o caminho quente sem MongoDB
(ADR-0004/0005).

## Decisão

### 1. Catálogo estendido de operadores (motor)

Novos operadores registrados no `RuleOperatorCatalog` por arquivos parciais
(`RuleOperatorCatalog.Extended.cs`, `.Context.cs`, `.Tables.cs`), cada um com metadados
para o editor (`RuleOperatorMetadata.BuiltIn`):

- **Aritmética** (decimal, nunca `double`): `add`, `subtract`, `multiply`, `divide`
  (divisão por zero é erro), `round(valor, casas[, modo])` com modo explícito
  (`halfUp` padrão, `halfEven`, `truncate`, `ceiling`, `floor`), `abs`, `min`, `max`.
  Operando nulo → resultado nulo: tratar nulo como zero é explícito (`coalesce(x, 0)`).
- **Comparação**: `greaterOrEqual`, `lessOrEqual`, `between`, `in`, `notIn`.
- **Escolha**: `switch(valor, caso, resultado, …[, padrão])` e `cond(condição, valor, …[, padrão])`;
  só o ramo escolhido é calculado; sem correspondência e sem padrão é erro
  (`SWITCH_NO_MATCH`/`COND_NO_MATCH`) — código novo nunca vira vazio em silêncio.
  `fail(mensagem)` interrompe a conversão (validação do autor).
- **Texto**: `upper`, `lower`, `digitsOnly`, `removeAccents`, `blankToNull`, `length`,
  `contains`, `startsWith`, `endsWith`, `right`, `split`, `wrap`, `truncateBytes`,
  `base64`, `matches` e `regexReplace`. Regex é sempre literal, compilada uma vez na
  compilação do template, com `RegexOptions.NonBacktracking` e timeout — padrão do autor
  nunca trava a geração.
- **Datas**: `addDays`, `addMonths`, `daysBetween`, `toTimeZone`, `parseDate(texto, formato)`
  (formato livre → ISO-8601), `datePart`.
- **Listas** (sub-regra avaliada por item, mesma árvore do bloco "for each": campos do item
  no escopo atual, raiz no escopo raiz, `$index`): `sum`, `count`, `any`, `all`, `minOf`,
  `maxOf`, `firstOf`, `lastOf`, `itemAt`, `topOf(lista, valor, chave, asc|desc[, filtro])`,
  `joinItems`. A origem precisa ser lista (`AGGREGATE_SOURCE_NOT_LIST`); objeto nunca vira
  1 item em silêncio (ADR-0020).
- **Documentos**: `mod11`, `isCpf`, `isCnpj` (inclui o CNPJ alfanumérico).
- **Formatação**: `formatNumber` ganha o 3º argumento opcional de separador decimal
  (`,` para layouts que exigem), sem trocar a cultura invariante.

Infraestrutura no motor: `OperatorBuildContext` passa a carregar a árvore do escopo e a
compilação de sub-regras (`CompileRule`), usada pelos operadores de lista;
`TemplateCompiler.CompileRule` compila uma regra isolada (testes e pré-visualização).

### 2. Contexto da requisição

`param(nome[, padrão])` e `now([fuso])` leem chaves reservadas da raiz da entrada:
`$params` (parâmetros enviados por quem chama, `?param.<nome>=valor`) e `$now` (instante
da geração, fixado pelo serviço por um `TimeProvider`). Cenários de teste fixam os seus
parâmetros e o seu `now`, então o XML esperado continua determinístico. Chaves de entrada
começando com `$` não sobrescrevem as reservadas. Segredos (senha, token de webservice) **não**
são parâmetros de conversão — autenticação em fornecedor continua fora do núcleo.

### 3. Tabelas de referência da organização

Tabelas de dados estáticos (listas de códigos, DE-PARA com várias colunas, cadastros como
municípios IBGE) viram recurso da organização: `ReferenceTable(nome, colunas, linhas)`,
1ª coluna = chave única, versionada de forma imutável (dedupe por hash), alimentável por
sistemas externos via API (`/v1/reference-tables`: cadastro, importação CSV/JSON,
histórico). Operadores: `lookup` (tabela do template primeiro, depois a de referência,
2ª coluna), `lookupColumn(chave, tabela, coluna[, padrão])` e `inTable(chave, tabela)`.
Nome de tabela e de coluna são literais; tabela ou coluna inexistente é erro de
compilação.

**A versão é fixada no snapshot na publicação** (e no teste do rascunho): o snapshot
continua autocontido, o cache-miss recompila sem ler outra coleção e o caminho quente não
consulta o MongoDB. Atualizar uma tabela não muda nenhum template publicado; a ação
"republicar dependentes" (com prévia de impacto) republica, **pelos gates normais**, cada
template cuja versão ativa fixa uma versão anterior — se um gate falha, a versão ativa
fica. Autorização reaproveita as permissões existentes (`template.read`/`template.edit`/
`template.publish`), sem atalho de administrador.

Detalhes de implementação aceitos: versões append-only na coleção `referenceTables`
(índice único organização+nome+versão, `contentHash` = SHA-256 do JSON canônico
`[colunas, linhas]`, conteúdo igual à última versão não cria versão); limites configuráveis
em `Tradux:ReferenceTables` (4 MiB, 50.000 linhas, 50 colunas, 4.000 caracteres por célula —
pequenos porque o snapshot embute as tabelas); CSV UTF-8 com cabeçalho, `;` ou `,`
(detectado), aspas RFC 4180 e erros que citam a linha, nunca o conteúdo; "excluir" arquiva
(recusado com 409 enquanto um snapshot ativo fixa a tabela); o hash do snapshot só ganha o
trecho das tabelas quando há tabela fixada (hashes antigos não mudam) e o hash fixado é
conferido contra as linhas na compilação; a importação de pacote mantém as tabelas fixadas
na origem; auditoria `reference-table.write`/`.archive`/`.republish`.

### 4. Coleção com reserva

`CollectionMapping.WhenEmpty`: conteúdo de um item único emitido quando a coleção, depois
do filtro, fica vazia, avaliado no escopo em volta do bloco. Nulo (padrão) mantém o
comportamento anterior, e o JSON/hash de templates existentes não muda.

## Alternativas consideradas

- **Expressões em texto (fórmula/JavaScript/C# script)**: expressivo, mas reabre execução
  de código do autor e exige parser no editor — rejeitado (seção 12/28; conselho de design).
- **Tabela de referência sempre na versão atual em runtime**: dispensa republicar, mas fura
  os gates (o XML muda sem teste) e tira a reprodutibilidade de um documento fiscal já
  emitido; exigiria leitura de banco ou outro cache no caminho quente — rejeitado.
- **Escolha de versão por regra/template**: multiplica estados que ninguém audita, sem caso
  real que a exija — rejeitado (conselho de design, 3 de 5 contra).
- **Operadores nomeados por domínio (ex.: `aliquotaPercentual`)**: legível para NFS-e, mas
  o produto é genérico (ADR-0026) — preferidos operadores genéricos compostos.

## Consequências

- Os padrões mais frequentes encontrados nos conversores manuais (tabela acima) passam a ter expressão
  declarativa; o editor ganha categorias (Aritmética, Listas, Datas, Tabelas, Documentos,
  Contexto) e precisa de controles para sub-regra por item e pares caso/resultado
  (`RepeatGroupSize`).
- Ficam de fora, conscientemente: segundo documento de entrada (ex.: ler a NF-e original ao
  gerar a GNRE), saída em texto de largura fixa (não é XML), identificadores aleatórios
  (`random`/`uuid`, não determinísticos) e sobreposição por município — esta última já é
  coberta pelas camadas base/produto/cliente (ADR-0006).
- O teste de metadados do catálogo passa a comparar com `BuiltIn.Count` em vez de um número fixo.
