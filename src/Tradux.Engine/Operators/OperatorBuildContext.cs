using System.Linq.Expressions;
using Tradux.Domain.Mapping;
using Tradux.Domain.ReferenceData;
using Tradux.Domain.SourceData;

namespace Tradux.Engine.Operators;

/// <summary>
/// Contexto disponível para um operador durante a compilação (não durante a
/// execução — isto roda uma única vez, quando <c>TemplateCompiler</c>
/// constrói a expressão): as tabelas DE-PARA do template, as tabelas de
/// referência fixadas no snapshot (ADR-0027), a árvore de dados do escopo em
/// que a regra está e a compilação de sub-regras avaliadas por item de uma
/// coleção (operadores de agregação).
/// </summary>
public sealed class OperatorBuildContext
{
    private readonly Func<RuleNode, Func<SourceDataTree, object?>>? _compileRule;
    private readonly Dictionary<string, ReferenceTableIndex> _indexes;

    public OperatorBuildContext(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> lookupTables,
        IReadOnlyDictionary<string, ReferenceTable>? referenceTables = null)
        : this(lookupTables, referenceTables ?? new Dictionary<string, ReferenceTable>(StringComparer.Ordinal), null, null,
            new Dictionary<string, ReferenceTableIndex>(StringComparer.Ordinal))
    {
    }

    private OperatorBuildContext(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> lookupTables,
        IReadOnlyDictionary<string, ReferenceTable> referenceTables,
        Expression? tree,
        Func<RuleNode, Func<SourceDataTree, object?>>? compileRule,
        Dictionary<string, ReferenceTableIndex> indexes)
    {
        _indexes = indexes;
        LookupTables = lookupTables;
        ReferenceTables = referenceTables;
        Tree = tree;
        _compileRule = compileRule;
    }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LookupTables { get; }

    /// <summary>Tabelas de referência da organização, na versão fixada no snapshot (ADR-0027).</summary>
    public IReadOnlyDictionary<string, ReferenceTable> ReferenceTables { get; }

    /// <summary>Expressão da <see cref="SourceDataTree"/> do escopo atual (nulo fora de uma compilação).</summary>
    public Expression? Tree { get; }

    /// <summary>Compila uma sub-regra para ser avaliada sobre outra árvore (ex.: cada item de uma coleção).</summary>
    /// <exception cref="InvalidOperationException">Contexto criado fora do <c>TemplateCompiler</c>.</exception>
    public Func<SourceDataTree, object?> CompileRule(RuleNode node) =>
        _compileRule?.Invoke(node)
        ?? throw new InvalidOperationException("Sub-regras só podem ser compiladas durante a compilação do template.");

    internal OperatorBuildContext ForTree(Expression tree, Func<RuleNode, Func<SourceDataTree, object?>> compileRule) =>
        new(LookupTables, ReferenceTables, tree, compileRule, _indexes);

    /// <summary>Índice por chave da tabela de referência, montado uma vez por compilação.</summary>
    /// <exception cref="InvalidOperationException">Tabela não registrada.</exception>
    internal ReferenceTableIndex ReferenceIndex(string tableName)
    {
        lock (_indexes)
        {
            if (_indexes.TryGetValue(tableName, out var index))
            {
                return index;
            }

            if (!ReferenceTables.TryGetValue(tableName, out var table))
            {
                throw new InvalidOperationException(
                    $"Tabela '{tableName}' não existe: nem tabela DE-PARA do template, nem tabela de referência da organização.");
            }

            index = new ReferenceTableIndex(table);
            _indexes[tableName] = index;
            return index;
        }
    }
}
