namespace Tradux.Engine.Operators;

/// <summary>Tipo esperado de um argumento — orienta o editor visual (qual controle mostrar), não o motor.</summary>
public enum RuleArgumentKind
{
    Any,
    Text,
    Number,
    Integer,
    Date,
    Boolean,
    Character,

    /// <summary>Nome de uma tabela de lookup — sempre literal (ver <c>lookup</c>).</summary>
    LookupTable,

    /// <summary>Nome de uma coluna da tabela do argumento anterior — sempre literal (ver <c>lookupColumn</c>).</summary>
    TableColumn,

    /// <summary>Caminho de uma lista na origem (operadores de agregação).</summary>
    Collection,

    /// <summary>Sub-regra avaliada para cada item da lista do argumento anterior (campos do item no escopo atual).</summary>
    ItemRule,
}

/// <summary>O que um operador produz: um valor, um booleano (usado em condições/filtros) ou um marcador de omissão/nulo.</summary>
public enum RuleOperatorResultKind
{
    Value,
    Boolean,
    Omission,
}

public sealed record RuleOperatorParameter(string Name, string Description, RuleArgumentKind Kind);

/// <summary>
/// Descrição de um operador para quem monta regras (editor visual, seção 12
/// do requisito de origem): categoria da seção 13, texto legível e
/// parâmetros. Puramente informativo — a compilação continua usando só
/// <see cref="RuleOperatorDefinition"/>. Quando <see cref="RepeatsLastParameter"/>
/// é verdadeiro, o último parâmetro pode se repetir até
/// <see cref="RuleOperatorDefinition.MaxArguments"/>; com <see cref="RepeatGroupSize"/> maior que 1,
/// repetem-se os últimos N parâmetros juntos (ex.: os pares caso/resultado do <c>switch</c>).
/// </summary>
public sealed record RuleOperatorMetadata(
    string Category,
    string Description,
    IReadOnlyList<RuleOperatorParameter> Parameters,
    RuleOperatorResultKind Result,
    bool RepeatsLastParameter = false,
    int RepeatGroupSize = 1)
{
    /// <summary>Metadados dos operadores iniciais (seção 13, mais ifElse e truncate da Fase 21).</summary>
    public static IReadOnlyDictionary<string, RuleOperatorMetadata> BuiltIn { get; } = BuildBuiltIn();

    /// <summary>Descrição genérica para operador customizado registrado sem metadados.</summary>
    public static RuleOperatorMetadata Generic(RuleOperatorDefinition definition) => new(
        "Customizado",
        $"Operador customizado '{definition.Name}'.",
        Enumerable.Range(1, Math.Max(definition.MinArguments, Math.Min(definition.MaxArguments, 1)))
            .Select(i => new RuleOperatorParameter($"arg{i}", $"Argumento {i}", RuleArgumentKind.Any))
            .ToList(),
        RuleOperatorResultKind.Value,
        RepeatsLastParameter: definition.MaxArguments > definition.MinArguments && definition.MaxArguments == int.MaxValue);

    private static Dictionary<string, RuleOperatorMetadata> BuildBuiltIn()
    {
        static RuleOperatorParameter P(string name, string description, RuleArgumentKind kind = RuleArgumentKind.Any) =>
            new(name, description, kind);

        var value = P("valor", "Valor a avaliar");
        var left = P("esquerda", "Primeiro valor");
        var right = P("direita", "Segundo valor");
        var text = P("texto", "Texto de entrada", RuleArgumentKind.Text);
        var date = P("data", "Data", RuleArgumentKind.Date);
        var list = P("lista", "Lista da origem", RuleArgumentKind.Collection);
        RuleOperatorParameter num(string name) => P(name, "Número", RuleArgumentKind.Number);
        RuleOperatorParameter itemRule(string name) => P(name, "Calculado em cada item (campos do item no escopo atual)", RuleArgumentKind.ItemRule);
        RuleOperatorParameter itemCond(string name) => P(name, "Condição avaliada em cada item (campos do item no escopo atual)", RuleArgumentKind.ItemRule);

        return new Dictionary<string, RuleOperatorMetadata>(StringComparer.Ordinal)
        {
            ["equals"] = new("Comparação", "Igual a (datas e números comparados pelo valor).", [left, right], RuleOperatorResultKind.Boolean),
            ["notEquals"] = new("Comparação", "Diferente de.", [left, right], RuleOperatorResultKind.Boolean),
            ["greaterThan"] = new("Comparação", "Maior que.", [left, right], RuleOperatorResultKind.Boolean),
            ["lessThan"] = new("Comparação", "Menor que.", [left, right], RuleOperatorResultKind.Boolean),

            ["isEmpty"] = new("Existência e nulidade", "Está vazio (nulo ou texto vazio).", [value], RuleOperatorResultKind.Boolean),
            ["notEmpty"] = new("Existência e nulidade", "Está preenchido.", [value], RuleOperatorResultKind.Boolean),

            ["and"] = new("Lógica booleana", "Todas as condições (E).", [P("condição", "Condição", RuleArgumentKind.Boolean)], RuleOperatorResultKind.Boolean, RepeatsLastParameter: true),
            ["or"] = new("Lógica booleana", "Qualquer condição (OU).", [P("condição", "Condição", RuleArgumentKind.Boolean)], RuleOperatorResultKind.Boolean, RepeatsLastParameter: true),
            ["not"] = new("Lógica booleana", "Negação (NÃO).", [P("condição", "Condição", RuleArgumentKind.Boolean)], RuleOperatorResultKind.Boolean),

            ["ifElse"] = new("Lógica booleana", "Se a condição for verdadeira, o 1º valor; senão, o 2º (só o escolhido é calculado).", [P("condição", "Condição", RuleArgumentKind.Boolean), P("então", "Valor se verdadeira"), P("senão", "Valor se falsa")], RuleOperatorResultKind.Value),

            ["copy"] = new("Constantes e defaults", "Copia o valor sem alteração.", [value], RuleOperatorResultKind.Value),
            ["constant"] = new("Constantes e defaults", "Valor fixo.", [P("valor", "Valor fixo")], RuleOperatorResultKind.Value),
            ["coalesce"] = new("Constantes e defaults", "Primeiro valor não nulo.", [value], RuleOperatorResultKind.Value, RepeatsLastParameter: true),
            ["setDefault"] = new("Constantes e defaults", "Usa o padrão quando o valor é nulo.", [value, P("padrão", "Valor padrão")], RuleOperatorResultKind.Value),

            ["concat"] = new("Texto", "Junta os valores como texto.", [P("parte", "Parte do texto")], RuleOperatorResultKind.Value, RepeatsLastParameter: true),
            ["substring"] = new("Texto", "Trecho do texto.", [text, P("início", "Posição inicial (0 = primeiro caractere)", RuleArgumentKind.Integer), P("tamanho", "Quantidade de caracteres", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["replace"] = new("Texto", "Substitui um trecho por outro.", [text, P("procurar", "Texto a procurar", RuleArgumentKind.Text), P("substituir", "Texto novo", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),
            ["trim"] = new("Texto", "Remove espaços nas pontas.", [text], RuleOperatorResultKind.Value),
            ["padLeft"] = new("Texto", "Completa à esquerda até o tamanho.", [text, P("tamanho", "Tamanho final", RuleArgumentKind.Integer), P("caractere", "Caractere de preenchimento (padrão: espaço)", RuleArgumentKind.Character)], RuleOperatorResultKind.Value),
            ["truncate"] = new("Texto", "Limita o texto a um tamanho máximo (corta o excesso).", [text, P("tamanho", "Tamanho máximo", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["padRight"] = new("Texto", "Completa à direita até o tamanho.", [text, P("tamanho", "Tamanho final", RuleArgumentKind.Integer), P("caractere", "Caractere de preenchimento (padrão: espaço)", RuleArgumentKind.Character)], RuleOperatorResultKind.Value),

            ["formatDate"] = new("Formatação", "Formata uma data (ex.: dd/MM/yyyy).", [P("data", "Data", RuleArgumentKind.Date), P("formato", "Formato .NET, ex.: dd/MM/yyyy", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),
            ["formatNumber"] = new("Formatação", "Formata um número (ex.: 0.00), com separador decimal opcional (vírgula para layouts que exigem).", [P("número", "Número", RuleArgumentKind.Number), P("formato", "Formato .NET, ex.: 0.00", RuleArgumentKind.Text), P("separador", "Separador decimal: . (padrão) ou ,", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),

            ["lookup"] = new("Tabelas", "Traduz o valor por uma tabela DE-PARA do template ou de referência (2ª coluna), com padrão opcional quando a chave não está na tabela.", [P("chave", "Valor a traduzir"), P("tabela", "Nome da tabela", RuleArgumentKind.LookupTable), P("padrão", "Valor quando a chave é nula ou não está na tabela (opcional; sem ele, é erro)")], RuleOperatorResultKind.Value),
            ["lookupColumn"] = new("Tabelas", "Lê uma coluna de uma tabela de referência pela chave (tabelas com vários atributos).", [P("chave", "Valor a procurar na coluna-chave"), P("tabela", "Nome da tabela de referência", RuleArgumentKind.LookupTable), P("coluna", "Coluna a ler", RuleArgumentKind.TableColumn), P("padrão", "Valor quando a chave é nula ou não está na tabela (opcional; sem ele, é erro)")], RuleOperatorResultKind.Value),
            ["inTable"] = new("Tabelas", "A chave existe na tabela (ex.: código está na lista de códigos válidos).", [P("chave", "Valor a procurar"), P("tabela", "Nome da tabela", RuleArgumentKind.LookupTable)], RuleOperatorResultKind.Boolean),

            ["add"] = new("Aritmética", "Soma os números (algum nulo = resultado nulo; use coalesce para tratar como zero).", [num("parcela"), num("parcela")], RuleOperatorResultKind.Value, RepeatsLastParameter: true),
            ["subtract"] = new("Aritmética", "Subtrai o 2º número do 1º.", [num("de"), num("menos")], RuleOperatorResultKind.Value),
            ["multiply"] = new("Aritmética", "Multiplica os números (ex.: base × alíquota).", [num("fator"), num("fator")], RuleOperatorResultKind.Value, RepeatsLastParameter: true),
            ["divide"] = new("Aritmética", "Divide o 1º número pelo 2º (divisão por zero é erro).", [num("dividendo"), num("divisor")], RuleOperatorResultKind.Value),
            ["round"] = new("Aritmética", "Arredonda para N casas (modo: halfUp padrão, halfEven, truncate, ceiling, floor).", [num("número"), P("casas", "Casas decimais", RuleArgumentKind.Integer), P("modo", "halfUp (padrão), halfEven, truncate, ceiling ou floor", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),
            ["abs"] = new("Aritmética", "Valor absoluto.", [num("número")], RuleOperatorResultKind.Value),
            ["min"] = new("Aritmética", "Menor dos valores não nulos (números ou datas).", [value, value], RuleOperatorResultKind.Value, RepeatsLastParameter: true),
            ["max"] = new("Aritmética", "Maior dos valores não nulos (números ou datas).", [value, value], RuleOperatorResultKind.Value, RepeatsLastParameter: true),

            ["greaterOrEqual"] = new("Comparação", "Maior ou igual a.", [left, right], RuleOperatorResultKind.Boolean),
            ["lessOrEqual"] = new("Comparação", "Menor ou igual a.", [left, right], RuleOperatorResultKind.Boolean),
            ["between"] = new("Comparação", "Entre o mínimo e o máximo (inclusive).", [value, P("mínimo", "Limite inferior"), P("máximo", "Limite superior")], RuleOperatorResultKind.Boolean),
            ["in"] = new("Comparação", "É um dos valores da lista.", [value, P("opção", "Valor aceito")], RuleOperatorResultKind.Boolean, RepeatsLastParameter: true),
            ["notIn"] = new("Comparação", "Não é nenhum dos valores da lista.", [value, P("opção", "Valor recusado")], RuleOperatorResultKind.Boolean, RepeatsLastParameter: true),

            ["switch"] = new("Lógica booleana", "Escolhe o resultado do primeiro caso igual ao valor; o último argumento sozinho é o padrão (sem caso igual e sem padrão, é erro).", [value, P("caso", "Valor do caso"), P("resultado", "Resultado do caso")], RuleOperatorResultKind.Value, RepeatsLastParameter: true, RepeatGroupSize: 2),

            ["upper"] = new("Texto", "Converte para maiúsculas.", [text], RuleOperatorResultKind.Value),
            ["lower"] = new("Texto", "Converte para minúsculas.", [text], RuleOperatorResultKind.Value),
            ["digitsOnly"] = new("Texto", "Mantém só os dígitos (tira máscara de CNPJ, CPF, CEP, telefone).", [text], RuleOperatorResultKind.Value),
            ["removeAccents"] = new("Texto", "Remove acentos e cedilha.", [text], RuleOperatorResultKind.Value),
            ["blankToNull"] = new("Texto", "Texto vazio ou só com espaços vira nulo.", [text], RuleOperatorResultKind.Value),
            ["length"] = new("Texto", "Quantidade de caracteres (nulo = 0).", [text], RuleOperatorResultKind.Value),
            ["contains"] = new("Texto", "O texto contém o trecho.", [text, P("trecho", "Trecho a procurar", RuleArgumentKind.Text)], RuleOperatorResultKind.Boolean),
            ["startsWith"] = new("Texto", "O texto começa com o trecho.", [text, P("trecho", "Início esperado", RuleArgumentKind.Text)], RuleOperatorResultKind.Boolean),
            ["endsWith"] = new("Texto", "O texto termina com o trecho.", [text, P("trecho", "Final esperado", RuleArgumentKind.Text)], RuleOperatorResultKind.Boolean),
            ["right"] = new("Texto", "Os últimos N caracteres.", [text, P("tamanho", "Quantidade de caracteres", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["split"] = new("Texto", "Parte do texto dividido por um separador (0 = primeira parte; nula se não existir).", [text, P("separador", "Separador", RuleArgumentKind.Text), P("parte", "Número da parte (0 = primeira)", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["matches"] = new("Texto", "O texto corresponde à expressão regular.", [text, P("regex", "Expressão regular (.NET, sem retrocesso)", RuleArgumentKind.Text)], RuleOperatorResultKind.Boolean),
            ["regexReplace"] = new("Texto", "Substitui os trechos que correspondem à expressão regular.", [text, P("regex", "Expressão regular (.NET, sem retrocesso)", RuleArgumentKind.Text), P("substituir", "Texto novo (grupo 1 = $1)", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),

            ["addDays"] = new("Datas", "Soma dias a uma data (negativo subtrai).", [date, P("dias", "Quantidade de dias", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["addMonths"] = new("Datas", "Soma meses a uma data (negativo subtrai).", [date, P("meses", "Quantidade de meses", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["daysBetween"] = new("Datas", "Dias entre duas datas (2ª − 1ª).", [P("de", "Data inicial", RuleArgumentKind.Date), P("até", "Data final", RuleArgumentKind.Date)], RuleOperatorResultKind.Value),
            ["toTimeZone"] = new("Datas", "O mesmo instante em outro fuso (ex.: -03:00).", [date, P("fuso", "Fuso ±hh:mm", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),

            ["sum"] = new("Listas", "Soma a sub-regra em cada item da lista (nulos ignorados; lista vazia = 0).", [list, itemRule("valor do item")], RuleOperatorResultKind.Value),
            ["count"] = new("Listas", "Quantidade de itens da lista (com filtro opcional).", [list, itemCond("filtro (opcional)")], RuleOperatorResultKind.Value),
            ["any"] = new("Listas", "Algum item da lista atende à condição.", [list, itemCond("condição")], RuleOperatorResultKind.Boolean),
            ["all"] = new("Listas", "Todos os itens da lista atendem à condição (lista vazia = verdadeiro).", [list, itemCond("condição")], RuleOperatorResultKind.Boolean),
            ["minOf"] = new("Listas", "Menor valor da sub-regra entre os itens.", [list, itemRule("valor do item")], RuleOperatorResultKind.Value),
            ["maxOf"] = new("Listas", "Maior valor da sub-regra entre os itens.", [list, itemRule("valor do item")], RuleOperatorResultKind.Value),
            ["firstOf"] = new("Listas", "Primeiro valor não nulo da sub-regra entre os itens que passam no filtro (opcional).", [list, itemRule("valor do item"), itemCond("filtro (opcional)")], RuleOperatorResultKind.Value),
            ["joinItems"] = new("Listas", "Junta a sub-regra de cada item em um texto, com separador.", [list, itemRule("valor do item"), P("separador", "Separador (opcional)", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),

            ["cond"] = new("Lógica booleana", "O valor da primeira condição verdadeira; o último argumento sozinho é o padrão (sem condição verdadeira e sem padrão, é erro).", [P("condição", "Condição", RuleArgumentKind.Boolean), P("valor", "Valor se a condição for verdadeira")], RuleOperatorResultKind.Value, RepeatsLastParameter: true, RepeatGroupSize: 2),
            ["fail"] = new("Lógica booleana", "Interrompe a conversão com a mensagem (use dentro de ifElse/cond para validar a entrada).", [P("mensagem", "Mensagem de erro", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),

            ["param"] = new("Contexto", "Parâmetro enviado na requisição (?param.nome=valor), com padrão opcional.", [P("nome", "Nome do parâmetro", RuleArgumentKind.Text), P("padrão", "Valor quando o parâmetro não é enviado (opcional; sem ele, é erro)")], RuleOperatorResultKind.Value),
            ["now"] = new("Contexto", "Instante da conversão (fixado pelo serviço; cenários de teste fixam o seu), no fuso informado.", [P("fuso", "Fuso ±hh:mm (padrão +00:00)", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),

            ["parseDate"] = new("Datas", "Lê data em formato livre (ex.: dd/MM/yyyy, yyyyMMdd) e devolve ISO-8601.", [text, P("formato", "Formato .NET da entrada", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),
            ["datePart"] = new("Datas", "Parte da data como número (year, month, day, hour, minute, second, offsetHours).", [date, P("parte", "year, month, day, hour, minute, second ou offsetHours", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),

            ["itemAt"] = new("Listas", "Sub-regra no item da posição (0 = primeiro, -1 = último; nulo se não existir).", [list, P("posição", "Posição do item", RuleArgumentKind.Integer), itemRule("valor do item")], RuleOperatorResultKind.Value),
            ["lastOf"] = new("Listas", "Último valor não nulo da sub-regra entre os itens que passam no filtro (opcional).", [list, itemRule("valor do item"), itemCond("filtro (opcional)")], RuleOperatorResultKind.Value),
            ["topOf"] = new("Listas", "Sub-regra no item com a maior (desc) ou menor (asc) chave, entre os que passam no filtro (ex.: evento mais recente).", [list, itemRule("valor do item"), itemRule("chave de ordenação"), P("direção", "asc ou desc", RuleArgumentKind.Text), itemCond("filtro (opcional)")], RuleOperatorResultKind.Value),

            ["wrap"] = new("Texto", "Quebra o texto em linhas de N caracteres unidas por um separador, com máximo de linhas opcional.", [text, P("largura", "Caracteres por linha", RuleArgumentKind.Integer), P("separador", "Separador entre linhas", RuleArgumentKind.Text), P("máximo", "Máximo de linhas (opcional)", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["truncateBytes"] = new("Texto", "Limita o texto a N bytes em UTF-8 sem cortar caractere.", [text, P("bytes", "Tamanho máximo em bytes", RuleArgumentKind.Integer)], RuleOperatorResultKind.Value),
            ["base64"] = new("Texto", "Codifica o texto (UTF-8) em Base64.", [text], RuleOperatorResultKind.Value),

            ["mod11"] = new("Documentos", "Dígito verificador módulo 11 (pesos 2 a 9).", [P("dígitos", "Número base", RuleArgumentKind.Text)], RuleOperatorResultKind.Value),
            ["isCpf"] = new("Documentos", "É um CPF válido (com ou sem máscara).", [text], RuleOperatorResultKind.Boolean),
            ["isCnpj"] = new("Documentos", "É um CNPJ válido, numérico ou alfanumérico (com ou sem máscara).", [text], RuleOperatorResultKind.Boolean),

            ["omit"] = new("Omissão de nós", "Não emite o elemento.", [], RuleOperatorResultKind.Omission),
            ["setNull"] = new("Omissão de nós", "Valor nulo (xsi:nil quando o elemento permite).", [], RuleOperatorResultKind.Omission),
        };
    }
}
