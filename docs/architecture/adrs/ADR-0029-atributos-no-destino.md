# ADR-0029: Atributos mapeáveis no XSD de destino

- **Status**: aceito
- **Data**: 2026-11-27
- **Fase**: 23 (extensão pedida pelo usuário)

## Contexto

O motor só emitia atributo no elemento raiz e só com valor fixo no XSD
(`SchemaAttribute.FixedValue`). Atributo comum não aparecia na árvore de destino e não
recebia regra. O layout nacional da DPS exige `versao` em `<DPS>`, aceito só como "1.01"
na revisão de dez/2025, sem `fixed`. Exige também `Id` em `<infDPS>`, calculado. Por isso
nenhum template com destino DPS nacional validava. O caso que revelou isso foi o template
para o provedor Simpliss, cuja publicação falhava com "required attribute 'versao' is
missing".

## Decisão

1. **Atributo é um campo do elemento dono.** O importador põe cada atributo do tipo
   complexo (sem namespace, não proibido) como item escalar `@nome` no início do conteúdo
   do elemento.
   - Obrigatório quando `use="required"` ou quando há valor `fixed`.
   - Valor `fixed`/`default` vira o valor padrão do campo, que sai sem regra (comportamento
     antigo do raiz).
   - Tipo e facetas vêm do tipo simples do atributo.
   - Elemento só com atributos (conteúdo vazio) deixa de ser opaco.

   Com isso, compilação, regras, obrigatórios (`MAPPING_MISSING_REQUIRED` com XPath
   `/…/@nome`), validação XSD, testes estruturais, árvore do editor (`/DPS/@versao`) e
   camadas funcionam sem caminho paralelo.
2. **Mapeamento.** `FieldMapping` com `DestinationElementName = "@nome"` no conteúdo do
   elemento dono. A origem já usava `@nome` (ADR-0015), então "mesmo caminho" casa de ponta
   a ponta.
3. **Montagem.** O `XmlDocumentBuilder` escreve o item `@nome` como atributo sem namespace
   (`attributeFormDefault="unqualified"`, o padrão). Valor nulo omite o atributo, que não
   tem `xsi:nil`.
4. **Semântica.**
   - Atributo não dá existência a um bloco opcional que tem elementos. Um `@tipo` constante
     não faz `<extra>` aparecer sem dados.
   - Atributo nunca é ramo de `xs:choice`; executa sempre, fora da escolha.
   - Num elemento só de atributos, o atributo com valor é o conteúdo.
5. `DestinationSchema.Attributes` e `SchemaAttribute` foram removidos (o raiz usa o mesmo
   mecanismo). O hash de conteúdo dos templates não muda: vem dos bytes do XSD e do
   mapeamento.

## Fora desta decisão

- Campo simples repetível no destino (`xItemPed`, `refNFSe`: até 99 ocorrências de um
  elemento simples). O motor continua emitindo uma ocorrência por campo simples. Isso pede
  um bloco "para cada item" sobre um elemento simples, com suporte no editor. Fica para
  depois; nenhum dos templates atuais precisa.
- Atributos qualificados (`form="qualified"`) e atributos de outro namespace (ex.:
  `xml:lang`): ficam de fora da árvore. Um obrigatório desses aparece como erro de
  validação XSD, nunca em silêncio.

## Consequências

- XSDs com atributo opcional no destino passam a mostrar esse atributo como campo opcional
  no editor. Nada muda na saída enquanto ele não recebe regra.
- Testes: `DestinationAttributeTests` (motor, 6 casos) e testes do importador atualizados.
