# ADR-0030: Versões de layout de um template, identificadas pelo XML

- **Status**: aceito
- **Data**: 2026-12-03
- **Fase**: 24 (pedido do usuário; desenho pelo conselho de 5 conselheiros)

## Contexto

Layouts evoluem por versão. Exemplo (só ilustrativo, a regra é genérica): a DPS nacional
saiu como 1.01 numa nota técnica e mudou para 1.04 em outra. O integrador manda o XML de
origem numa dessas versões, e o mesmo template precisa convertê-lo com o DE-PARA certo.
Cada versão tem XSD de origem, DE-PARA e XSD de destino próprios.

Até aqui só havia o fallback por requisição `?versions=3,2,1`. Ele usa números de snapshot
e nunca identificava a versão do layout no XML.

O usuário pediu:

- identificar a versão do layout de origem e informar a de destino;
- configurar o fallback de layouts no template;
- regra de identificação customizável por uma tag ou por várias.

Decisões do usuário:

1. A ordem de fallback fica no template; `?versions=` continua como override.
2. Se o XML declara a versão, tenta só aquela versão.
3. XML sem versão declarada tenta as versões na ordem, com aviso (`inferred`). Um
   interruptor por template, "exigir identificação", reprova esse XML.
4. Cada versão tem origem, DE-PARA e destino próprios.
5. Uma versão nova pode nascer como cópia de outra, mostrando só o que mudou.

## Decisão

1. **Um snapshot leva todas as versões de layout (opção A do conselho, 5 a 0).**
   - `SnapshotContent` é a versão principal, a preferida. Ganha três campos:
     - `Layout`: rótulo de origem, rótulo de destino e condições;
     - `AlternateLayouts`: conteúdos completos, na ordem de fallback;
     - `RequireLayoutIdentification`.
   - Publicar, fazer rollback, invalidar o cache e exportar/importar continuam por
     template, de uma vez. Uma versão do template é sempre uma combinação que passou
     junta pelos gates.
   - Conteúdo sem `Layout` tem o hash e o JSON de antes. Snapshots antigos não migram.
   - Alternativas entram no hash pelo hash de cada uma, na ordem.
2. **Identificação por sondas, sem XPath (`LayoutPath`, Domain).**
   - O caminho começa na raiz. Cada passo é o nome local de um elemento ou `*`, com até
     8 passos.
   - O último passo diz o que ler:
     - `@nome`: atributo;
     - `#namespace`: namespace do elemento;
     - nada: texto simples do elemento.
   - Nomes casam por nome local, nunca por prefixo. Vale a primeira ocorrência com valor.
   - Cada versão tem condições `caminho → valores aceitos`. Valores de uma condição
     combinam em OU; as condições de uma versão combinam em E.
   - O `LayoutIdentifier` (Engine) lê o documento em fluxo, sem DTD e sem resolver, só
     até a profundidade das sondas.
   - Valor vazio conta como não declarado.
3. **Escolha numa conversão** (`XmlGenerationService`):
   - `?layout=` → só aquela versão (`requested`). Rótulo inexistente → `LAYOUT_NOT_FOUND`.
   - JSON, ou template sem condições → a principal (`default`).
   - XML identificado → só as versões cujas condições ele atende, na ordem do template.
     - Uma versão só: `identified`. A declaração não é corrigida: XML que diz 1.04 com
       estrutura de 1.01 é reprovado pelo XSD da 1.04.
     - Várias versões (ex.: NT007 e NT009 declaram o mesmo `versao="1.01"`): vence a primeira
       cuja origem e destino validam (`inferred`). A sequência do autor decide; não há empate
       (§9).
   - XML com valor declarado que nenhuma versão aceita → `LAYOUT_UNKNOWN`. O erro ecoa
     o valor e lista as versões aceitas, e nunca cai para outra versão.
   - XML sem valor declarado:
     - tenta as versões na ordem, e a primeira que valida origem e destino vence
       (`inferred`);
     - com "exigir identificação", dá `LAYOUT_NOT_IDENTIFIED`.
   - O fallback de snapshots (`?versions=`) continua sendo outro eixo, e cada snapshot
     escolhe as próprias versões de layout. `LAYOUT_UNKNOWN` numa versão do template
     deixa a próxima tentar.
4. **Resposta**:
   - `GenerationResult` ganha `sourceLayout`, `targetLayout` e `layoutIdentification`.
   - `VersionAttempt` ganha `sourceLayout` e `targetLayout`.
   - Esses campos são omitidos quando o template não tem versões de layout, e a resposta
     dos integradores atuais não muda.
   - `…/convert` devolve os cabeçalhos `X-Source-Layout`, `X-Target-Layout` e
     `X-Layout-Identification`.
   - O log só leva códigos, nunca o valor lido.
5. **Gates de publicação**:
   - Regras de forma (`LAYOUT_CONFIGURATION_INVALID`):
     - rótulos válidos e únicos;
     - até 8 versões;
     - com mais de uma versão, toda versão tem condição;
     - alternativa não aninha;
     - "exigir identificação" pede condições.
   - Cada versão passa pelos gates de sempre (compilação, estrutural, funcional) com os
     próprios cenários. `FunctionalScenario.Layout` diz a versão do cenário; sem rótulo,
     é a principal.
   - A versão de cada cenário precisa estar entre as que aceitam o XML dele
     (`LAYOUT_SCENARIO_MISMATCH`).
6. **Persistência**: `layoutJson`, `alternateLayoutsJson` (JSON canônico, XSDs em
   Base64) e `requireLayoutIdentification`. `referenceTablePins` une as tabelas fixadas
   de todas as versões, e a republicação de dependentes (ADR-0027) fixa por versão.
7. **Editor**: painel "Layouts".
   - Ativar versões, rótulos, condições (caminho + valores, com exemplos), ordem, exigir
     identificação e remover.
   - "Nova versão a partir da atual": copia o DE-PARA, os XSDs e o cenário. Trocar o XSD
     de destino da cópia mostra o relatório de mudanças (ADR-0017).
   - Seletor "Layout X" no cabeçalho para editar cada versão.
   - Publicar envia todas as versões numa versão do template.
8. **Camadas (ADR-0006/0010)**: a publicação por camadas produz um layout só. Sobre uma
   versão ativa com versões de layout, ela é recusada (`LAYOUT_LAYERS_UNSUPPORTED`) em
   vez de apagá-las.

## Alternativas consideradas

- **Versão de layout como dimensão da chave, com ciclo de vida próprio e um "perfil de
  layout" à parte (opção B)**: rejeitada. Cria uma segunda fonte de verdade (perfil e
  versões versionados separadamente). Em instâncias sem estado, dá estados quebrados: perfil
  novo com versão antiga, rollback de uma versão que o perfil ainda roteia. Também exige
  mudar o `TemplateKey` em todo lugar.
- **XPath livre ou regex na identificação**: rejeitada. Abre custo e superfície de ataque
  (ReDoS, expressões caras) para um problema que caminhos fixos resolvem.
- **Versão declarada desconhecida cai para as outras versões**: rejeitada. Um 1.05 seria
  convertido em silêncio como 1.04.
- **Tentar todas as versões e reprovar quando mais de uma valida**: rejeitada pelo usuário.
  Custa N conversões por pedido. Fica o aviso `inferred` mais o interruptor "exigir
  identificação".
- **Herança de DE-PARA entre versões**: adiada. O usuário escolheu cópia + relatório de
  mudanças.

## Consequências

- Um XML que não declara a versão pode validar em mais de uma versão. Uma 1.01 costuma
  caber no XSD da 1.04, porque a 1.04 quase só acrescenta opcionais. Nesse caso vence a
  primeira da ordem. O risco fica visível em `layoutIdentification: inferred`, e o
  interruptor "exigir identificação" o elimina.
- Mudar uma versão republica todas (uma versão do template). Os gates rodam para todas;
  tempo de publicação cresce com o número de versões (teto de 8).
- Correção que vale para várias versões precisa ser feita em cada uma (cópia, não herança).
- Débito aceito: camadas não mantêm versões de layout. Para isso seria preciso uma cadeia de
  camadas por versão.
- Não há OU entre caminhos diferentes numa mesma versão: "@versao = 1.04 OU verAplic = X" não se
  expressa. A saída é uma segunda versão de layout com o mesmo DE-PARA, ou uma extensão futura
  com grupos de condições.
- "Exigir identificação" vem desligado, como o usuário escolheu. O risco de `inferred` fica
  visível na resposta e nos cabeçalhos, mas ainda não em métricas.

## Verificação final pelo conselho (2026-12-03)

Cinco conselheiros avaliaram a entrega:

- concluída: Expansionista e Outsider;
- concluída com condição: Primeiros Princípios e Executor;
- concluída com ressalvas: Contrarian.

Condições verificadas:

- XML sem declaração cai na versão cujo XSD de origem valida
  (`Undeclared_version_tries_layouts_in_order_and_reports_inferred`).
- Versão identificada e inválida falha sem tentar outra
  (`Declared_version_whose_structure_is_another_layout_is_rejected_not_corrected`).
- Três versões com o valor comparado como texto exato, 1.010 ≠ 1.01
  (`Three_versions_compare_the_declared_value_as_exact_text_not_as_a_number`).
- O erro `LAYOUT_UNKNOWN` lista as versões aceitas.

Pendências registradas para uma próxima fase:

- versões de layout em camadas;
- "propagar mudança para as outras versões";
- no editor:
  - botão "testar identificação com este XML";
  - avisar sobre camadas ao ativar versões;
  - mostrar os pins das alternativas;
- métrica (sem payload) de conversões `inferred` por template;
- OU entre caminhos.

## §9. Versões que aceitam o mesmo valor declarado (revisão de 2026-12-03)

O teste real com as NTs da DPS nacional mostrou um caso que a regra original bloqueava. Nos XSDs
da NT007 e da NT009, as duas declaram `versao="1.01"` (padrão `1\.00|1\.01`). Nenhuma tag
separa uma da outra. Mudam só padrões de valor: CNPJ alfanumérico, formato do `Id` e alguns
códigos. O "1.04" da NT009 é a versão do documento Anexo VI, não o atributo do XML.

Decisão do usuário: "a gente deveria escolher a sequência, não ser empatado nem nada".

- **Condições iguais deixam de ser bloqueadas.** `LAYOUT_CONFIGURATION_INVALID` não acusa mais
  "mesmas condições".
- **`LayoutMatch.Candidates`** traz todas as versões cujas condições valeram, na ordem do
  template.
- **A conversão tenta só essas versões, nessa ordem.** Com uma, a resposta é `identified`. Com
  várias, vence a primeira cuja origem e destino validam, e a resposta é `inferred`.
- **Versão declarada que nenhuma aceita** continua `LAYOUT_UNKNOWN`, sem fallback.
- **Gate:** a versão do cenário precisa estar entre as candidatas do XML dele.

Verificado com os XSDs reais (NT007 e NT009 do SDE, destino Itaboraí `webserviceNFSe.xsd`), na
ordem NT007 → NT009:

- XML com CNPJ numérico → NT007;
- XML com CNPJ alfanumérico → NT009 (o XSD da NT007 reprova `Id` e `CNPJ`);
- `versao="1.02"` → `LAYOUT_UNKNOWN`.

## §10. Condição "a tag existe" e escolha da tag no editor (revisão de 2026-12-03)

Pedido do usuário: "`/*/@versao` isso aqui tá estranho, eu quero poder usar uma tag ou valor da
tag para fazer o versionamento".

- **`LayoutCondition.Match`**: `Value` (padrão) compara o valor lido com os valores aceitos;
  `Present` só exige que a tag ou o atributo exista no XML, com qualquer conteúdo (grupo,
  elemento vazio, atributo vazio). Sem valores; `#namespace` não aceita `Present` (sempre existe).
- **JSON**: `"match": "present"`. Omitido quando é `Value`, então o JSON gravado e o hash dos
  snapshots que só comparam valor não mudam.
- **Tag presente não declara versão.** Se nenhuma versão casa, a decisão entre `Unknown` e
  `Undeclared` continua olhando só os valores lidos. Um XML que não tem a tag esperada não vira
  "versão desconhecida"; ele cai na regra de XML sem versão declarada.
- **Identificação em fluxo**: a sonda de um caminho usado só em `Present` termina quando a tag
  aparece. Uma sonda usada também por valor espera o valor.
- **Editor**: a condição escolhe a tag na árvore do XSD de origem daquela versão (elementos e
  atributos, com busca), com o modo "tem o valor" ou "existe". O caminho restrito é gerado
  (`/DPS/infDPS/@versao`) e fica em "caminho", editável, para os casos que a árvore não cobre
  (`*`, `#namespace`). Com o XSD de origem carregado, a primeira condição de uma versão nova é o
  `@versao` da raiz dele.
