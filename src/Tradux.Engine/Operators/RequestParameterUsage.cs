using Tradux.Domain.Mapping;

namespace Tradux.Engine.Operators;

/// <summary>
/// Parâmetros da requisição que um mapeamento exige: todo <c>param(nome)</c> sem padrão
/// (o autor marcou "obrigatório" no editor). Quem converte confere a lista antes de gerar e
/// recusa a requisição que não traz um deles, com uma mensagem por parâmetro — em vez de
/// descobrir no meio da geração, campo a campo.
/// </summary>
public static class RequestParameterUsage
{
    public const string ParamOperator = "param";

    /// <summary>Nomes exigidos, em ordem alfabética (ordinal); vazio se nenhum.</summary>
    public static IReadOnlyList<string> Required(MappingTemplate mapping)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        Visit(mapping, names);
        return names.ToList();
    }

    private static void Visit(MappingTemplate? mapping, SortedSet<string> names)
    {
        if (mapping is null)
        {
            return;
        }

        foreach (var field in mapping.Fields)
        {
            Visit(field.Value, names);
            Visit(field.Condition, names);
        }

        foreach (var complex in mapping.Complex)
        {
            Visit(complex.Content, names);
        }

        foreach (var collection in mapping.Collections)
        {
            Visit(collection.Filter, names);
            Visit(collection.OrderByKey, names);
            Visit(collection.ItemContent, names);
            Visit(collection.WhenEmpty, names);
        }
    }

    private static void Visit(RuleNode? node, SortedSet<string> names)
    {
        if (node is not OperatorNode op)
        {
            return;
        }

        if (op.OperatorName == ParamOperator && op.Arguments is [LiteralNode { Value: string name }])
        {
            names.Add(name);
        }

        foreach (var argument in op.Arguments)
        {
            Visit(argument, names);
        }
    }
}
