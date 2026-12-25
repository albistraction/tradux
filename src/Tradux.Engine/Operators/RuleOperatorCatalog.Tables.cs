using System.Linq.Expressions;
using System.Reflection;
using Tradux.Domain.Mapping;

namespace Tradux.Engine.Operators;

/// <summary>
/// Operadores sobre tabelas (ADR-0027). O nome da tabela (e da coluna) é sempre literal, resolvido
/// na compilação: primeiro as tabelas DE-PARA do próprio template, depois as tabelas de referência
/// da organização fixadas no snapshot. Tabela ou coluna inexistente é erro de compilação, nunca
/// valor vazio em silêncio.
/// </summary>
public sealed partial class RuleOperatorCatalog
{
    private static void RegisterTableOperators(RuleOperatorCatalog catalog)
    {
        // lookup(chave, tabela[, padrão]): valor da 2ª coluna (tabela de referência) ou do DE-PARA do template.
        catalog.Register(new RuleOperatorDefinition("lookup", 2, 3, (rawArgs, args, context) =>
        {
            var tableName = LiteralText(rawArgs[1], "lookup", "nome de tabela");
            var defaultValue = args.Count == 3 ? args[2] : null;
            if (context.LookupTables.TryGetValue(tableName, out var inline))
            {
                var table = Expression.Constant(inline, typeof(IReadOnlyDictionary<string, string>));
                return defaultValue is null
                    ? Expression.Call(Method(nameof(RuleOperatorMethods.Lookup)), args[0], table)
                    : Expression.Call(Method(nameof(RuleOperatorMethods.LookupOrDefault)), args[0], table, defaultValue);
            }

            var index = context.ReferenceIndex(tableName);
            if (index.Table.Columns.Count < 2)
            {
                throw new InvalidOperationException(
                    $"'lookup': a tabela '{tableName}' só tem a coluna-chave. Use 'inTable' para testar se o código existe.");
            }

            return ColumnCall(index, 1, args[0], defaultValue);
        }));

        // lookupColumn(chave, tabela, coluna[, padrão]): atributo de uma tabela de referência com várias colunas.
        catalog.Register(new RuleOperatorDefinition("lookupColumn", 3, 4, (rawArgs, args, context) =>
        {
            var tableName = LiteralText(rawArgs[1], "lookupColumn", "nome de tabela");
            var column = LiteralText(rawArgs[2], "lookupColumn", "nome de coluna");
            var index = context.ReferenceIndex(tableName);
            var columnIndex = index.Table.ColumnIndex(column);
            if (columnIndex < 0)
            {
                throw new InvalidOperationException(
                    $"'lookupColumn': a tabela '{tableName}' não tem a coluna '{column}' (colunas: {string.Join(", ", index.Table.Columns)}).");
            }

            return ColumnCall(index, columnIndex, args[0], args.Count == 4 ? args[3] : null);
        }));

        // inTable(chave, tabela): a chave existe na tabela (lista de códigos válidos, exceções etc.).
        catalog.Register(new RuleOperatorDefinition("inTable", 2, 2, (rawArgs, args, context) =>
        {
            var tableName = LiteralText(rawArgs[1], "inTable", "nome de tabela");
            if (context.LookupTables.TryGetValue(tableName, out var inline))
            {
                return Expression.Call(
                    TableMethod(nameof(TableOperatorMethods.InInlineTable)), args[0], Expression.Constant(inline, typeof(IReadOnlyDictionary<string, string>)));
            }

            return Expression.Call(
                TableMethod(nameof(TableOperatorMethods.InReferenceTable)), args[0], Expression.Constant(context.ReferenceIndex(tableName)));
        }));
    }

    private static Expression ColumnCall(ReferenceTableIndex index, int column, Expression key, Expression? defaultValue) =>
        Expression.Call(
            TableMethod(nameof(TableOperatorMethods.ReferenceColumn)),
            key,
            Expression.Constant(index),
            Expression.Constant(column),
            Expression.Constant(defaultValue is not null),
            defaultValue ?? Expression.Constant(null, typeof(object)));

    private static MethodInfo TableMethod(string name) =>
        typeof(TableOperatorMethods).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Método '{name}' não encontrado em {nameof(TableOperatorMethods)}.");

    /// <exception cref="NotSupportedException">Argumento que não é texto literal.</exception>
    internal static string LiteralText(RuleNode node, string operatorName, string what) =>
        node is LiteralNode { Value: string text } && text.Length > 0
            ? text
            : throw new NotSupportedException(
                $"O argumento '{what}' de '{operatorName}' precisa ser um texto literal (não uma expressão calculada).");
}

/// <summary>Execução dos operadores de tabela (ver <see cref="RuleOperatorCatalog"/>).</summary>
public static class TableOperatorMethods
{
    public static object? ReferenceColumn(object? key, ReferenceTableIndex index, int column, bool hasDefault, object? defaultValue)
    {
        if (key is null)
        {
            return hasDefault ? defaultValue : null;
        }

        var keyText = KeyText(key);
        if (index.TryGetRow(keyText, out var row))
        {
            return row[column];
        }

        return hasDefault
            ? defaultValue
            : throw new RuleOperatorException(
                "LOOKUP_KEY_NOT_FOUND", $"Chave '{keyText}' não encontrada na tabela de referência '{index.Table.Name}'.");
    }

    public static object? InReferenceTable(object? key, ReferenceTableIndex index) =>
        key is not null && index.ContainsKey(KeyText(key));

    public static object? InInlineTable(object? key, IReadOnlyDictionary<string, string> table) =>
        key is not null && table.ContainsKey(KeyText(key));

    private static string KeyText(object key) =>
        ScalarValues.TryToText(key, out var text)
            ? text
            : throw new RuleOperatorException(
                "EXPECTED_SCALAR", $"A chave da tabela precisa ser um valor escalar, recebeu '{ScalarValues.DescribeKind(key)}'.");
}
